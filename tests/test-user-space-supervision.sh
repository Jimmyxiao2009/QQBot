#!/usr/bin/env bash
# Executes the shipped supervisor against a synthetic host, never a real QQ account.
set -euo pipefail
root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
tmp="$(mktemp -d)"
ctl="$tmp/app/scripts/qqbotctl.sh"
sleeper=""
cleanup() {
  local code=$?
  if [[ "$code" -ne 0 && -f "$tmp/data/supervisor.log" ]]; then
    printf '%s\n' '--- supervisor.log ---' >&2
    tail -n 30 "$tmp/data/supervisor.log" >&2 || true
  fi
  if [[ -x "$ctl" ]]; then "$ctl" stop >/dev/null 2>&1 || true; fi
  if [[ -n "$sleeper" ]]; then kill "$sleeper" 2>/dev/null || true; fi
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
trap 'echo term-start >> "$QQBOT_HOME/starts"; sleep 1; echo stopped >> "$QQBOT_HOME/starts"; exit 0' TERM
while :; do sleep 0.1; done
FAKE
chmod +x "$tmp/app/qqbot"
printf '{}\n' > "$tmp/app/qqbot.json"
export QQBOT_BINARY="$tmp/app/qqbot" QQBOT_CONFIG="$tmp/app/qqbot.json" QQBOT_HOME="$tmp/data"
export QQBOT_MAX_SUPERVISOR_LOG_BYTES=256

"$ctl" start
"$ctl" status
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

# Rotation must preserve the inode used by the running supervisor and Host.
printf '%1024s' '' > "$tmp/data/supervisor.log"
kill -KILL "$second"
for _ in {1..100}; do
  [[ "$(wc -l < "$tmp/data/starts")" -ge 3 ]] && break
  sleep 0.1
done
[[ "$(wc -l < "$tmp/data/starts")" -ge 3 ]]
[[ "$(stat -c %s "$tmp/data/supervisor.log.1")" -gt 256 ]]
grep -q 'host starting' "$tmp/data/supervisor.log"

# stop must not return while the Host is still performing delayed shutdown.
stop_started="$(date +%s%N)"
"$ctl" stop
stop_elapsed=$(( $(date +%s%N) - stop_started ))
[[ "$stop_elapsed" -ge 800000000 ]]
if "$ctl" status; then exit 1; fi
grep -q '^stopped$' "$tmp/data/starts"
grep -q '^term-start$' "$tmp/data/starts"

# A second instance must not spawn a duplicate watchdog or host.
"$ctl" start
if "$ctl" start; then exit 1; fi
"$ctl" stop

# Concurrent starts are serialized: exactly one may create a Host.
before="$(wc -l < "$tmp/data/starts")"
"$ctl" start > "$tmp/start-one.out" 2>&1 & first_start=$!
"$ctl" start > "$tmp/start-two.out" 2>&1 & second_start=$!
first_status=0; wait "$first_start" || first_status=$?
second_status=0; wait "$second_start" || second_status=$?
[[ "$first_status" != "$second_status" ]]
[[ $(( $(wc -l < "$tmp/data/starts") - before )) -eq 1 ]]
"$ctl" stop

# A stale PID file belonging to an unrelated process must never be signalled.
sleep 30 & sleeper=$!
printf '%s\n' "$sleeper" > "$tmp/data/supervisor.pid"
printf '%s\n' "$sleeper" > "$tmp/data/qqbot.pid"
"$ctl" stop
kill -0 "$sleeper"
kill "$sleeper"
wait "$sleeper" 2>/dev/null || true
sleeper=""
printf 'PASS: user-space supervision, crash recovery, concurrent start, graceful stop, log rotation, PID ownership\n'
