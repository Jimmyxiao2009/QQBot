#!/usr/bin/env bash
# Starts the real packaged Host with no accounts: no QQ network or login is attempted.
set -euo pipefail
binary="${1:?packaged qqbot executable required}"
root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
tmp="$(mktemp -d)"
cleanup() {
  if [[ -x "$tmp/app/scripts/qqbotctl.sh" ]]; then
    QQBOT_HOME="$tmp/data" QQBOT_CONFIG="$tmp/app/qqbot.json" QQBOT_BINARY="$binary" \
      "$tmp/app/scripts/qqbotctl.sh" stop >/dev/null 2>&1 || true
  fi
  rm -rf -- "$tmp"
}
trap cleanup EXIT
mkdir -p "$tmp/app/scripts"
cp "$root/scripts/qqbotctl.sh" "$root/scripts/qqbot-supervise.sh" "$tmp/app/scripts/"
cp "$root/config.altare.example.json" "$tmp/app/qqbot.json"
python3 - "$tmp/app/qqbot.json" <<'PY'
import json, sys
p=sys.argv[1]
with open(p) as f:
    c=json.load(f)
c["accounts"]=[]
c["connections"]=[]
c["management"]["listen"]="pipe:qqbot-smoke"
c["management"]["tokenFile"]="./management.token"
c["logging"]["directory"]="./logs"
with open(p,"w") as f:
    json.dump(c,f,indent=2)
PY
export QQBOT_HOME="$tmp/data" QQBOT_CONFIG="$tmp/app/qqbot.json" QQBOT_BINARY="$binary"
# Smoke the native library shipped beside the executable, not a CI build-tree override.
unset QQWP_NATIVE_LIBRARY
"$tmp/app/scripts/qqbotctl.sh" start
"$tmp/app/scripts/qqbotctl.sh" status
for _ in {1..100}; do
  [[ -f "$tmp/data/management.token" && -d "$tmp/data/storage" ]] && break
  if ! "$tmp/app/scripts/qqbotctl.sh" status >/dev/null 2>&1; then
    cat "$tmp/data/supervisor.log" >&2 || true
    exit 1
  fi
  sleep 0.1
done
test -f "$tmp/data/management.token"
test -d "$tmp/data/storage"
"$tmp/app/scripts/qqbotctl.sh" stop
if "$tmp/app/scripts/qqbotctl.sh" status; then exit 1; fi
printf 'PASS: real packaged Headless user-space start/status/stop with persistent data and no QQ account\n'
