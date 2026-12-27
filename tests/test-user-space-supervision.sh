#!/usr/bin/env bash
# Executes the shipped supervisor against a synthetic host, never a real QQ account.
set -euo pipefail
root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
tmp="$(mktemp -d)"
supervisor=""
cleanup() {
  if [[ -n "$supervisor" ]]; then kill -TERM "$supervisor" 2>/dev/null || true; fi
  rm -rf -- "$tmp"
}
trap cleanup EXIT
mkdir -p "$tmp/app/scripts"
cp "$root/scripts/qqbotctl.sh" "$root/scripts/qqbot-supervise.sh" "$tmp/app/scripts/"
cat > "$tmp/app/qqbot" <<'FAKE'
#!/usr/bin/env bash
set -euo pipefail
[[ "${1:-}" == run ]]
echo "started $$" >> "$QQBOT_HOME/starts"
echo "$$" > "$QQBOT_HOME/persistent-marker"
trap 'echo stopped >> "$QQBOT_HOME/starts"; exit 0' TERM
while :; do sleep 0.1; done
FAKE
chmod +x "$tmp/app/qqbot"
printf '{}\n' > "$tmp/app/qqbot.json"
export QQBOT_BINARY="$tmp/app/qqbot" QQBOT_CONFIG="$tmp/app/qqbot.json" QQBOT_HOME="$tmp/data"

"$tmp/app/scripts/qqbotctl.sh" start
"$tmp/app/scripts/qqbotctl.sh" status
first="$(<"$tmp/data/qqbot.pid")"
kill -KILL "$first"
for _ in {1..100}; do
  [[ "$(wc -l < "$tmp/data/starts")" -ge 2 ]] && break
  sleep 0.1
done
[[ "$(wc -l < "$tmp/data/starts")" -ge 2 ]]
second="$(<"$tmp/data/qqbot.pid")"
[[ "$first" != "$second" ]]
[[ -f "$tmp/data/persistent-marker" ]]
[[ "$(stat -c %a "$tmp/data")" == 700 ]]

"$tmp/app/scripts/qqbotctl.sh" stop
if "$tmp/app/scripts/qqbotctl.sh" status; then exit 1; fi
grep -q '^stopped$' "$tmp/data/starts"

# A second instance must not spawn a duplicate watchdog or host.
"$tmp/app/scripts/qqbotctl.sh" start
supervisor="$(<"$tmp/data/supervisor.pid")"
if "$tmp/app/scripts/qqbotctl.sh" start; then exit 1; fi
"$tmp/app/scripts/qqbotctl.sh" stop
supervisor=""
printf 'PASS: user-space start/status/stop, persistence, crash recovery, duplicate-start rejection\n'
