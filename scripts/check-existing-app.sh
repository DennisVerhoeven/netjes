#!/usr/bin/env bash
# Exercise an existing app outside the repository's SDK and test settings.
set -euo pipefail
stage=failures
from=0.0.7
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
[[ $stage == before || $stage == add || $stage == page || $stage == failures ]] || exit 2

root=$(cd "$(dirname "$0")/.." && pwd)
helpers=$root/scripts/existing-app
work=$(mktemp -d)
base=http://127.0.0.1:${CHECK_EXISTING_APP_PORT:-5390}
pid=
stop() {
  [[ -n $pid ]] || return 0
  kill "$pid" 2>/dev/null || true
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
cat >nuget.config <<XML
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
node "$helpers/follow-guide.mjs" add "$version" "$feed"
cp "$overlay/testing/DepotHosting.cs" tests/Depot.Tests/
check_app "$version"
Depot__DataFile=$data ASPNETCORE_URLS=$dev setsid bash ../dev.sh >"$work/server.log" 2>&1 &
pid=$!
ready "$dev"
curl -fs "$dev/" | grep -q 'Hello from Netjes'
kill -- "-$pid"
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
  npx netjes generate --check >"$work/stale" 2>&1 || rc=$?
  [[ $rc == 1 ]]
  grep -i 'instructions' "$work/stale"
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
