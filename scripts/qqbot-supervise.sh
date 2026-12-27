#!/usr/bin/env bash
# Internal watchdog launched by qqbotctl.sh; not a public entry point.
set -uo pipefail

root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
home="${QQBOT_HOME:-$root/data}"
config="${QQBOT_CONFIG:-$root/qqbot.json}"
binary="${QQBOT_BINARY:-$root/qqbot}"
pidfile="$home/qqbot.pid"
supervisor_pidfile="$home/supervisor.pid"
lockfile="$home/supervisor.lock"
output_log="$home/supervisor.log"
max_log_bytes="${QQBOT_MAX_SUPERVISOR_LOG_BYTES:-5242880}"
delay=1
max_delay="${QQBOT_RESTART_MAX_DELAY:-60}"
stopping=0

trap 'stopping=1; [[ -z "${child:-}" ]] || kill -TERM "$child" 2>/dev/null || true' TERM INT
cleanup() {
  rm -f -- "$pidfile" "$supervisor_pidfile"
}
trap cleanup EXIT

exec 9>"$lockfile"
if ! flock -n 9; then
  printf 'another supervisor owns %s\n' "$lockfile" >&2
  exit 1
fi
printf '%s\n' "$$" > "$supervisor_pidfile"

rotate_output() {
  [[ -f "$output_log" ]] || return 0
  local size
  size="$(wc -c < "$output_log")"
  if (( size > max_log_bytes )); then
    mv -f -- "$output_log" "$output_log.1"
    : > "$output_log"
    chmod 600 "$output_log"
  fi
}

while (( stopping == 0 )); do
  rotate_output
  printf '%s host starting; restart backoff=%ss\n' "$(date -u +%FT%TZ)" "$delay"
  QQBOT_DATA_DIR="$home" "$binary" run --config "$config" --data-dir "$home" &
  child=$!
  printf '%s\n' "$child" > "$pidfile.tmp"
  mv "$pidfile.tmp" "$pidfile"
  chmod 600 "$pidfile"
  wait "$child"
  code=$?
  child=""
  rm -f -- "$pidfile"
  (( stopping == 0 )) || break
  printf '%s host exited code=%s; retrying in %ss\n' "$(date -u +%FT%TZ)" "$code" "$delay"
  sleep "$delay" &
  wait $!
  (( stopping == 0 )) || break
  delay=$(( delay < max_delay ? delay * 2 : max_delay ))
  (( delay <= max_delay )) || delay=$max_delay
done
