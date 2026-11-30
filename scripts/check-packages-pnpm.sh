#!/usr/bin/env bash
# Exercises the packed packages in a pnpm workspace, with linked source packages and the generated workspace image.
set -euo pipefail

feed=""
version=""
while [[ $# -gt 0 ]]; do
  case "$1" in
    --feed|--version)
      if [[ -z "${2:-}" || "$2" == --* ]]; then
        echo "$1 requires a value" >&2
        exit 2
      fi
      if [[ "$1" == --feed ]]; then feed="$2"; else version="$2"; fi
      shift 2
      ;;
    *) echo "Usage: $0 [--feed <directory> --version <version>]" >&2; exit 2 ;;
  esac
done
if [[ -n "$feed" && -z "$version" || -z "$feed" && -n "$version" ]]; then
  echo "--feed and --version must be given together" >&2
  exit 2
fi
if [[ -n "$feed" ]]; then feed="$(cd "$feed" && pwd)"; fi

if ! command -v pnpm >/dev/null; then
  echo "The workspace package check needs pnpm (CI uses 10.28.2)." >&2
  exit 1
fi

root="$(cd "$(dirname "$0")/.." && pwd)"
work="$(mktemp -d)"
image="netjes-check-pnpm-$$"
app_pid=""
app_log=""
container=""
remove_image=false

stop_app() {
  [[ -n "$app_pid" ]] || return 0
  kill "$app_pid" 2>/dev/null || true
  for _ in {1..20}; do
    if ! kill -0 "$app_pid" 2>/dev/null; then
      wait "$app_pid" 2>/dev/null || true
      app_pid=""
      return
    fi
    sleep 0.5
  done
  kill -KILL "$app_pid" 2>/dev/null || true
  wait "$app_pid" 2>/dev/null || true
  app_pid=""
}

cleanup() {
  local status=$?
  if [[ "$status" != 0 && -n "$app_log" ]]; then cat "$app_log" >&2; fi
  stop_app
  if [[ -n "$container" ]]; then
    if [[ "$status" != 0 ]]; then docker logs "$container" >&2 || true; fi
    docker rm -f "$container" >/dev/null || true
  fi
  if "$remove_image"; then docker rmi "$image" >/dev/null || true; fi
  rm -rf "$work"
}
trap cleanup EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

# Keep the restored packages outside both the workspace and its Docker build context.
export NUGET_PACKAGES="$work/nuget-packages"
export MSBUILDDISABLENODEREUSE=1 UseSharedCompilation=false
mkdir -p "$work/workspace/.netjes-feed"
cd "$work/workspace"
if [[ -n "$feed" ]]; then
  cp "$feed/netjes-$version.tgz" "$feed/Netjes.$version.nupkg" "$feed/Netjes.Images.SkiaSharp.$version.nupkg" .netjes-feed/
else
  version="$(node -p 'require(process.argv[1]).version' "$root/packages/netjes/package.json")"
  echo "== pack $version for pnpm"
  dotnet pack "$root/src/Netjes/Netjes.csproj" -c Release -p:UseSharedCompilation=false -o "$PWD/.netjes-feed" --nologo -v quiet
  dotnet pack "$root/src/Netjes.Images.SkiaSharp/Netjes.Images.SkiaSharp.csproj" -c Release -p:UseSharedCompilation=false -o "$PWD/.netjes-feed" --nologo -v quiet
  (cd "$root/packages/netjes" && npm pack --silent --pack-destination "$work/workspace/.netjes-feed" >/dev/null)
fi

cat > pnpm-workspace.yaml <<YAML
packages:
  - 'apps/*'
  - 'packages/*'
overrides:
  netjes: file:.netjes-feed/netjes-$version.tgz
YAML
cat > .npmrc <<'RC'
hoist=false
auto-install-peers=false
# The scaffold creates the lockfile, then adding the source packages updates it, even in CI.
frozen-lockfile=false
RC
cat > .dockerignore <<'IGNORE'
packages/**/bin
packages/**/obj
IGNORE
cat > nuget.config <<'XML'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value=".netjes-feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Netjes" /><package pattern="Netjes.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML

echo "== scaffold and install with the packed CLI"
# dlx installs in its cache directory before running the command back in the workspace.
pnpm --package="file:$PWD/.netjes-feed/netjes-$version.tgz" dlx netjes new apps/web --packages
grep -q '^  apps/web:$' pnpm-lock.yaml || { echo "netjes new did not install apps/web in the pnpm workspace" >&2; exit 1; }
npm_lock="$(find . -name package-lock.json -print -quit)"
[[ -z "$npm_lock" ]] || { echo "netjes new left an npm lockfile at $npm_lock" >&2; exit 1; }
grep -Fxq 'ARG APP_DIR="apps/web"' apps/web/Dockerfile || { echo "netjes new did not write the workspace Dockerfile" >&2; exit 1; }

echo "== link the workspace source packages"
mkdir -p packages/{help-center,tsconfig,ui/src}
help="$root/examples/HelpCenter"
cp -R "$help"/{app,generated,src,styles,package.json,tsconfig.json,HelpCenter.csproj,README.md} packages/help-center/
cp "$help"/*.cs packages/help-center/
cat > packages/tsconfig/package.json <<'JSON'
{
  "name": "@fixture/tsconfig",
  "private": true,
  "exports": { "./tsconfig.json": "./tsconfig.json" }
}
JSON
cat > packages/tsconfig/tsconfig.json <<'JSON'
{ "compilerOptions": { "strict": true } }
JSON
cat > packages/ui/package.json <<'JSON'
{
  "name": "@fixture/ui",
  "private": true,
  "type": "module",
  "exports": { ".": "./src/index.ts" },
  "devDependencies": { "@fixture/tsconfig": "workspace:*" }
}
JSON
cat > packages/ui/tsconfig.json <<'JSON'
{ "extends": "@fixture/tsconfig/tsconfig.json" }
JSON
cat > packages/ui/src/index.ts <<'TS'
export const workspaceMessage = 'Hello from a workspace package';
TS

node --input-type=module - "$root" "$version" <<'JS'
import { readFileSync, writeFileSync } from 'node:fs';
import { join } from 'node:path';

const [root, version] = process.argv.slice(2);
function edit(file, replacements) {
  let text = readFileSync(file, 'utf8');
  for (const [from, to] of replacements) {
    if (!text.includes(from)) throw new Error(`${file} no longer contains ${from}`);
    text = text.replace(from, () => to);
  }
  writeFileSync(file, text);
}
function addDependencies(file, group, dependencies) {
  const json = JSON.parse(readFileSync(file, 'utf8'));
  Object.assign(json[group], dependencies);
  writeFileSync(file, `${JSON.stringify(json, null, 2)}\n`);
}

const framework = readFileSync(join(root, 'Directory.Build.props'), 'utf8').match(/<TargetFramework>([^<]+)<\/TargetFramework>/)?.[1];
if (!framework) throw new Error('Directory.Build.props has no TargetFramework');
edit('packages/help-center/HelpCenter.csproj', [
  ['<PropertyGroup>', `<PropertyGroup>
    <TargetFramework>${framework}</TargetFramework>
    <Version>${version}</Version>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>`],
  ['<ProjectReference Include="..\\..\\src\\Netjes\\Netjes.csproj" />', `<PackageReference Include="Netjes" Version="[${version}]" />`],
]);
const helpManifest = 'packages/help-center/package.json';
const { peerDependencies } = JSON.parse(readFileSync(helpManifest, 'utf8'));
// With peer auto-install and hoisting disabled, give the source package its own development dependencies.
addDependencies(helpManifest, 'devDependencies', { ...peerDependencies, netjes: version });
addDependencies('apps/web/package.json', 'dependencies', {
  '@netjes-examples/help-center': 'workspace:*',
  '@fixture/ui': 'workspace:*',
});
edit('apps/web/Web.csproj', [
  ['</Project>', '  <ItemGroup>\n    <ProjectReference Include="../../packages/help-center/HelpCenter.csproj" />\n  </ItemGroup>\n</Project>'],
]);
edit('apps/web/Program.cs', [
  ['using Web;', 'using Netjes.Examples.HelpCenter;\nusing Web;'],
  ['builder.Services.AddHealthChecks().AddNetjes();', 'builder.Services.AddHealthChecks().AddNetjes();\nbuilder.Services.AddHelpCenter();'],
  ['app.MapPages();', 'app.MapHelpCenter("/help");\napp.MapPages();'],
]);
edit('apps/web/vite.config.ts', [
  ['plugins: [netjes()],', "plugins: [netjes({ packages: ['@netjes-examples/help-center'] })],"],
]);
edit('apps/web/app/page.tsx', [
  ["import { definePage }", "import { workspaceMessage } from '@fixture/ui';\nimport { definePage }"],
  ['<HelloForm />', '<HelloForm />\n      <p>{workspaceMessage}</p>'],
]);
JS

generate_and_build() {
  pnpm --filter web exec netjes generate -c Release
  pnpm --filter web exec netjes generate --check -c Release
  pnpm --filter web run build
}

echo "== install, generate and build without hoisting"
pnpm install
[[ ! -e node_modules/vite ]] || { echo "Vite was hoisted to the workspace root" >&2; exit 1; }
generate_and_build
(cd apps/web && dotnet publish -c Release -p:UseSharedCompilation=false -p:NetjesBuildCommand="pnpm run build" -o "$work/publish" --nologo -v quiet)

wait_for_health() {
  local url="$1"
  for _ in {1..60}; do
    if curl -fsS --max-time 2 "$url/healthz" >/dev/null 2>&1; then return 0; fi
    if [[ -n "$app_pid" ]] && ! kill -0 "$app_pid" 2>/dev/null; then break; fi
    sleep 1
  done
  echo "$url/healthz never became ready" >&2
  return 1
}

require_response() {
  local url="$1" expected="$2" body
  body="$(curl -fsS --max-time 15 "$url")"
  if [[ "$body" != *"$expected"* ]]; then
    echo "$url did not contain $expected" >&2
    return 1
  fi
}

start_app() {
  local environment="$1" dir="$2" dll="$3" port="$4" vite_port="$5"
  app_log="$work/$environment.log"
  (cd "$dir" && exec env ASPNETCORE_ENVIRONMENT="$environment" DOTNET_ENVIRONMENT="$environment" \
    ASPNETCORE_URLS="http://127.0.0.1:$port" Logging__LogLevel__Microsoft.Hosting.Lifetime=Information \
    Netjes__ViteDevPort="$vite_port" dotnet "$dll") >"$app_log" 2>&1 &
  app_pid=$!
  for _ in {1..60}; do
    app_url="$(sed -n 's/.*Now listening on: \(http:\/\/127\.0\.0\.1:[0-9][0-9]*\).*/\1/p' "$app_log")"
    if [[ -n "$app_url" ]]; then wait_for_health "$app_url"; return; fi
    if ! kill -0 "$app_pid" 2>/dev/null; then break; fi
    sleep 1
  done
  echo "The $environment app did not start" >&2
  return 1
}

echo "== serve the published app"
start_app Production "$work/publish" Web.dll "${CHECK_PACKAGES_PNPM_PORT:-5395}" 0
require_response "$app_url/" '>Hello from a workspace package</p>'
require_response "$app_url/help" '>How can we help?</h1>'
[[ "$(curl -fsS --max-time 15 -o /dev/null -w '%{content_type}' "$app_url/icon.svg")" == image/svg+xml* ]] || { echo "/icon.svg is not served as an SVG" >&2; exit 1; }
stop_app

echo "== serve the linked page package in development"
vite_port="${CHECK_PACKAGES_PNPM_VITE_PORT:-5394}"
if [[ "$vite_port" == 0 ]]; then
  # Vite needs the port in advance to advertise its origin in page responses.
  vite_port="$(node -e 'const server = require("node:net").createServer(); server.listen(0, "localhost", () => { console.log(server.address().port); server.close(); });')"
fi
framework="$(sed -n 's/.*<TargetFramework>\(.*\)<\/TargetFramework>.*/\1/p' apps/web/Web.csproj)"
start_app Development apps/web "bin/Release/$framework/Web.dll" 0 "$vite_port"
require_response "$app_url/help" '>How can we help?</h1>'
require_response "http://localhost:$vite_port/@fs${PWD}/packages/help-center/app/page.tsx" 'How can we help?'
stop_app
app_log=""
pnpm --filter web exec vitest run components/Greeting.test.tsx --maxWorkers=4

if command -v docker >/dev/null; then
  echo "== build and serve the workspace image"
  docker build -f apps/web/Dockerfile -t "$image" .
  remove_image=true
  container="$(docker run -d --rm -p 127.0.0.1::8080 "$image")"
  docker_url="http://$(docker port "$container" 8080/tcp)"
  wait_for_health "$docker_url"
  require_response "$docker_url/healthz" 'Healthy'
  require_response "$docker_url/help" '>How can we help?</h1>'
  docker rm -f "$container" >/dev/null
  container=""
  docker rmi "$image" >/dev/null
  remove_image=false
else
  echo "== skipping the workspace image check because Docker is absent"
fi

echo "== fresh install, generate and build with shameful hoisting"
rm -rf node_modules apps/web/node_modules packages/{help-center,tsconfig,ui}/node_modules
sed 's/^hoist=false$/shamefully-hoist=true/' .npmrc > .npmrc.hoisted
mv .npmrc.hoisted .npmrc
pnpm install
[[ -e node_modules/vite ]] || { echo "Vite was not hoisted to the workspace root" >&2; exit 1; }
generate_and_build

echo "ok: Netjes $version packages build in both pnpm layouts and serve an app with linked source packages"
