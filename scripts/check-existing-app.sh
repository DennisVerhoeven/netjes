#!/usr/bin/env bash
# Exercise an existing app outside the repository's SDK and test settings.
set -euo pipefail
stage=before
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
[[ $stage == before ]] || exit 2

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
  Depot__DataFile=$data dotnet run --project tests/Depot.Tests -c Release >"$work/tests.log" 2>&1 ||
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
