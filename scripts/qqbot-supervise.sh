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
  local current
  if [[ -f "$supervisor_pidfile" ]]; then
    current="$(<"$supervisor_pidfile")"
    [[ "$current" != "$$" ]] || rm -f -- "$supervisor_pidfile"
  fi
  if [[ -n "${child:-}" && -f "$pidfile" ]]; then
    current="$(<"$pidfile")"
    [[ "$current" != "$child" ]] || rm -f -- "$pidfile"
  fi
}

exec 9>"$lockfile"
if ! flock -n 9; then
  printf 'another supervisor owns %s\n' "$lockfile" >&2
  exit 1
fi
# A losing supervisor must never remove the winner's PID files.
trap cleanup EXIT
printf '%s\n' "$$" > "$supervisor_pidfile.tmp.$$"
mv "$supervisor_pidfile.tmp.$$" "$supervisor_pidfile"
chmod 600 "$supervisor_pidfile"

rotate_output() {
  [[ -f "$output_log" ]] || return 0
  local size
  size="$(wc -c < "$output_log")"
  if (( size > max_log_bytes )); then
    # stdout/stderr already point at this inode; copy-truncate keeps them valid.
    cp -- "$output_log" "$output_log.1"
    : > "$output_log"
    chmod 600 "$output_log"
  fi
}

remove_pidfile_if_value() {
  local current
  [[ -f "$pidfile" ]] || return 0
  current="$(<"$pidfile")"
  [[ "$current" != "$1" ]] || rm -f -- "$pidfile"
}

while (( stopping == 0 )); do
  rotate_output
  printf '%s host starting; restart backoff=%ss\n' "$(date -u +%FT%TZ)" "$delay"
  QQBOT_DATA_DIR="$home" "$binary" run --config "$config" --data-dir "$home" &
  child=$!
  printf '%s\n' "$child" > "$pidfile.tmp.$$"
  mv "$pidfile.tmp.$$" "$pidfile"
  chmod 600 "$pidfile"
  (( stopping == 0 )) || kill -TERM "$child" 2>/dev/null || true
  # A signal interrupts Bash's wait without reaping the child. Keep waiting
  # until it has actually exited so graceful SQLite/native shutdown completes.
  wait "$child"
  code=$?
  while (( stopping != 0 )) && kill -0 "$child" 2>/dev/null; do
    wait "$child"
    code=$?
  done
  finished_child="$child"
  child=""
  remove_pidfile_if_value "$finished_child"
  (( stopping == 0 )) || break
  printf '%s host exited code=%s; retrying in %ss\n' "$(date -u +%FT%TZ)" "$code" "$delay"
  sleep "$delay" &
  wait $!
  (( stopping == 0 )) || break
  delay=$(( delay < max_delay ? delay * 2 : max_delay ))
  (( delay <= max_delay )) || delay=$max_delay
done
