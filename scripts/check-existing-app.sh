#!/usr/bin/env bash
# Exercise an existing app outside the repository's SDK and test settings.
set -euo pipefail
stage=upgrade
from=
to=tree
browser=true
while (($#)); do
  case $1 in
    --no-browser) browser=false; shift; continue ;;
    --until|--from|--to) (($# >= 2)) || exit 2 ;;
    *) exit 2 ;;
  esac
  case $1 in
    --until) stage=$2 ;;
    --from) from=$2 ;;
    --to) to=$2 ;;
  esac
  shift 2
done
[[ $stage == before || $stage == add || $stage == page || $stage == failures || $stage == upgrade ]] || exit 2

root=$(cd "$(dirname "$0")/.." && pwd)
helpers=$root/scripts/existing-app
work=$(mktemp -d)
base=http://127.0.0.1:${CHECK_EXISTING_APP_PORT:-5390}
pid=
dev_group=false
stop() {
  [[ -n $pid ]] || return 0
  if $dev_group; then
    # Stop watch and its descendants together so watch cannot restart Depot.
    kill -KILL -- "-$pid" 2>/dev/null || true
    dev_group=false
  else
    kill "$pid" 2>/dev/null || true
  fi
  wait "$pid" || true
  pid=
}
trap 'stop; rm -rf "$work"' EXIT
export NUGET_PACKAGES=$work/cache Depot__Keys=$work/keys
cp -r "$root/tests/fixtures/existing-app" "$work/app"
cd "$work/app"
data=$PWD/destination.txt

test_app() {
  local hosting=
  [[ ! -f tests/Depot.Tests/DepotHosting.cs ]] || hosting=Depot.Tests
  ASPNETCORE_HOSTINGSTARTUPASSEMBLIES=$hosting Depot__DataFile=$data dotnet run --project tests/Depot.Tests -c Release >"$work/tests.log" 2>&1 ||
    { tail -40 "$work/tests.log"; exit 1; }
  grep -E 'Total: +[1-9]' "$work/tests.log" || { tail -5 "$work/tests.log"; exit 1; }
}
publish() {
  dotnet publish -c Release -o "$work/$1" --nologo -v quiet
}
ready() {
  local deadline=$((SECONDS + 90))
  until curl -fs --max-time 2 "$1/health" >/dev/null; do
    if ! kill -0 "$pid" 2>/dev/null || ((SECONDS >= deadline)); then
      tail -30 "$work/server.log"
      exit 1
    fi
    sleep .1
  done
}
start() {
  (cd "$work/$1" && Depot__DataFile=$data ASPNETCORE_ENVIRONMENT=Production exec dotnet Depot.dll --urls "$base") >"$work/server.log" 2>&1 &
  pid=$!
  ready "$base"
}
test_app
publish before
start before
node "$helpers/answers.mjs" "$base" >"$work/before.json"
stop
[[ $stage != before ]] || exit 0

overlay=$root/tests/fixtures/existing-app-netjes
export Netjes__ViteDevPort=${CHECK_EXISTING_APP_VITE_PORT:-5392}
dev=http://127.0.0.1:${CHECK_EXISTING_APP_DEV_PORT:-5391}
version=$(node -p "require('$root/packages/netjes/package.json').version")
feed=$work/feed
dotnet pack "$root/src/Netjes" -c Release -o "$feed" -v quiet
(cd "$root/packages/netjes" && npm pack --silent --pack-destination "$feed")
cat >"$work/nuget.config" <<XML
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Netjes" /><package pattern="Netjes.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
XML
rc=0
node "$root/packages/netjes/bin/netjes.mjs" info >"$work/info" 2>&1 || rc=$?
[[ $rc == 1 ]]
awk '/^✗/ { n++; if (getline <= 0 || !/^  [^ ]/) exit 1 } END { if (!n) exit 1 }' "$work/info"

check_app() {
  npx netjes info | tee "$work/info"
  grep -F "references Netjes $1, the version of the npm package" "$work/info"
  grep -F "npm packages: netjes $1," "$work/info"
  npx netjes generate --check
  npm run typecheck
  test_app
}
compare() {
  node "$helpers/answers.mjs" "$base" "$work/before.json"
}
node "$helpers/follow-guide.mjs" add --version "$version" --feed "$feed"
cp "$overlay/testing/DepotHosting.cs" tests/Depot.Tests/
check_app "$version"
Depot__DataFile=$data ASPNETCORE_URLS=$dev setsid bash ../dev.sh >"$work/server.log" 2>&1 &
pid=$!
dev_group=true
ready "$dev"
curl -fsS "$dev/" | grep "Hello from Netjes" >/dev/null || { tail -20 "$work/server.log"; exit 1; }
stop
publish add
start add
compare
stop
[[ $stage != add ]] || exit 0

add_page() {
  node "$helpers/follow-guide.mjs" page
  node "$helpers/follow-guide.mjs" health
  sed -i '/<DefaultItemExcludes>/a\    <DefaultItemExcludes>$(DefaultItemExcludes);e2e/**</DefaultItemExcludes>' Depot.csproj
  cp -r "$overlay/files/." .
  npm install -D @playwright/test
  npx netjes generate
}
visitor() {
  node "$helpers/visitor.mjs" "$base" "$work/visitor" "$1"
}
add_page
check_app "$version"
publish page
start page
compare
visitor login
visitor posts
if $browser; then
  npx playwright install chromium
  DEPOT_URL=$base npx playwright test existing.spec.ts
fi
stop
[[ $stage != page ]] || exit 0
stale() {
  local rc=0
  npx netjes generate --check >"$work/stale.log" 2>&1 || rc=$?
  [[ $rc == 1 ]]
  grep -i 'instructions' "$work/stale.log"
  npx netjes info | grep 'generated/netjes.ts is older'
}
missing_node() {
  local rc=0
  (cd "$work/page" && Depot__DataFile=$data Netjes__NodeExecutable=depot-missing-node timeout 20 dotnet Depot.dll --urls "$base") >"$work/node" 2>&1 || rc=$?
  [[ $rc == 1 ]]
  [[ $(grep -c 'Node.js' "$work/node") == 1 ]]
  grep -F 'Set Netjes:NodeExecutable' "$work/node"
}

npx netjes routes --json | node "$helpers/routes.mjs"
sed -i 's/string Note);/string Note, string Instructions = "");/' Features/Account/AccountPage.cs
stale
publish stale
npx netjes generate
npx netjes generate --check

missing_node
mkdir "$work/path"
for tool in dotnet sh; do ln -s "$(command -v "$tool")" "$work/path/$tool"; done
if PATH=$work/path dotnet publish -c Release -o "$work/no-npm" >"$work/npm" 2>&1; then exit 1; fi
grep -F 'The command "npm run build" exited with code 127' "$work/npm"

start page
visitor login
child=$(pgrep -P "$pid" -f 'netjes-sidecar\.mjs')
[[ $child =~ ^[0-9]+$ ]]
kill -KILL "$child"
node "$helpers/restart.mjs" "$base" "$work/visitor" "$work/before.json"
ready "$base"
visitor rendered
compare
stop
[[ $stage != failures ]] || exit 0

# Install each build in a clean directory, carrying only application sources forward.
# Until the next release the tree has the last release's version, and maybe its browser code. An open tab can only notice
# an update between two different builds, so start from the newest release of another version.
if [[ -z $from ]]; then
  own=$to
  [[ $own != tree ]] || own=$version
  from=$(npm view netjes versions --json | node -p \
    'JSON.parse(require("node:fs").readFileSync(0, "utf8")).filter(v => /^\d+\.\d+\.\d+$/.test(v) && v !== process.argv[1]).at(-1)' "$own")
fi
echo "update from $from to $to"
[[ $from =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || exit 2
[[ $to == tree || $to =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || exit 2
mv "$work/nuget.config" "$work/tree.config"
release_sources() {
  cat >"$work/nuget.config" <<'XML'
<configuration>
  <packageSources>
    <clear />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
</configuration>
XML
}
state() {
  export NUGET_PACKAGES=$work/cache-$1
  mkdir "$work/source-$1"
  cd "$work/source-$1"
  release_sources
}
snapshot() {
  mkdir "$work/snapshot-$1"
  tar --exclude=node_modules --exclude=dist --exclude=bin --exclude=obj -cf - . |
    tar -xf - -C "$work/snapshot-$1"
}
verify_state() {
  check_app "$2"
  publish "$1"
  start "$1"
  compare
  visitor login
  visitor posts
  stop
  snapshot "$1"
}
state first
cp -r "$root/tests/fixtures/existing-app/." .
data=$PWD/destination.txt
node "$helpers/follow-guide.mjs" add --version "$from"
cp "$overlay/testing/DepotHosting.cs" tests/Depot.Tests/
add_page
verify_state first "$from"

move_to() {
  local previous=$1 next=$2 target=$3 package=netjes@$3
  state "$next"
  cp -r "$work/snapshot-$previous/." .
  if [[ $target == tree ]]; then
    target=$version
    package=$feed/netjes-$version.tgz
    cp "$work/tree.config" "$work/nuget.config"
  fi
  dotnet add package Netjes --version "$target"
  npm install "$package"
  if [[ $next == second && $to == tree ]]; then
    # The guide already asks for a compatible React pair.
    grep -F 'Upgrade React and React DOM together to 19.2' "$root/CHANGELOG.md" >/dev/null
    npm ls 'react@>=19.2 <20' 'react-dom@>=19.2 <20' --depth=0
  fi
  npx netjes generate
  verify_state "$next" "$target"
  diff -r -x Depot.csproj -x package.json -x package-lock.json -x netjes.ts "$work/snapshot-first" "$work/snapshot-$next"
}
move_to first second "$to"
move_to second back "$from"
for file in Depot.csproj package.json generated/netjes.ts; do
  cmp "$work/snapshot-first/$file" "$file"
done

start first
visitor login
for target in second back; do
  stop
  start "$target"
  visitor swap
  visitor posts
  visitor capture
done
stop
if $browser; then
  instant=false
  if [[ $to == tree ]]; then instant=true; fi
  Depot__DataFile=$data DEPOT_FIRST=$work/first DEPOT_SECOND=$work/second DEPOT_INSTANT=$instant \
    DEPOT_TAB_URL=http://127.0.0.1:${CHECK_EXISTING_APP_TAB_PORT:-5393} \
    npx playwright test open-tab.spec.ts --project=scripts
fi
