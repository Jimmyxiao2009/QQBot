#!/usr/bin/env bash
# User-space process supervision for Altare and other systemd-less Linux hosts.
set -euo pipefail

root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
home="${QQBOT_HOME:-$root/data}"
config="${QQBOT_CONFIG:-$root/qqbot.json}"
binary="${QQBOT_BINARY:-$root/qqbot}"
pidfile="$home/qqbot.pid"
supervisor_pidfile="$home/supervisor.pid"
lockfile="$home/supervisor.lock"
control_lockfile="$home/supervisor.control.lock"
output_log="$home/supervisor.log"
max_log_bytes="${QQBOT_MAX_SUPERVISOR_LOG_BYTES:-5242880}"
supervisor_script="$root/scripts/qqbot-supervise.sh"

die() { printf 'qqbotctl: %s\n' "$*" >&2; exit 1; }
pid_is_expected() {
  local pid="$1" expected="$2" arg
  [[ "$pid" =~ ^[1-9][0-9]*$ && -r "/proc/$pid/cmdline" ]] || return 1
  kill -0 "$pid" 2>/dev/null || return 1
  # A numeric PID alone is not proof of ownership: stale files can be reused.
  while IFS= read -r -d '' arg; do
    [[ "$arg" == "$expected" ]] && return 0
  done 2>/dev/null < "/proc/$pid/cmdline"
  return 1
}
owned_pid() {
  local file="$1" kind="$2" pid expected
  [[ -f "$file" ]] || return 1
  pid="$(<"$file")"
  case "$kind" in
    supervisor) expected="$supervisor_script" ;;
    host) expected="$binary" ;;
    *) return 1 ;;
  esac
  pid_is_expected "$pid" "$expected" || return 1
  printf '%s\n' "$pid"
}
running() {
  local kind=host
  [[ "$1" == "$supervisor_pidfile" ]] && kind=supervisor
  owned_pid "$1" "$kind" >/dev/null
}
wait_for_exit() {
  local pid="$1" kind="$2" attempts="$3" i expected
  if [[ "$kind" == supervisor ]]; then expected="$supervisor_script"; else expected="$binary"; fi
  for ((i = 0; i < attempts; i++)); do
    if ! pid_is_expected "$pid" "$expected"; then
      return 0
    fi
    sleep 0.1
  done
  ! pid_is_expected "$pid" "$expected"
}
remove_pidfile_if_value() {
  local file="$1" expected="$2" current
  [[ -f "$file" ]] || return 0
  current="$(<"$file")"
  [[ "$current" != "$expected" ]] || rm -f -- "$file"
}
acquire_control_lock() {
  mkdir -p "$home"
  chmod 700 "$home"
  touch "$control_lockfile"
  chmod 600 "$control_lockfile"
  exec 8>"$control_lockfile"
  flock 8 || die "could not acquire control lock: $control_lockfile"
}

prepare() {
  [[ -x "$binary" ]] || die "executable not found: $binary (set QQBOT_BINARY)"
  [[ -f "$config" ]] || die "config not found: $config (set QQBOT_CONFIG)"
  mkdir -p "$home"
  chmod 700 "$home"
  touch "$lockfile" "$control_lockfile" "$output_log"
  chmod 600 "$lockfile" "$control_lockfile" "$output_log"
}

start() {
  prepare
  if running "$supervisor_pidfile"; then die "already running (pid $(<"$supervisor_pidfile"))"; fi
  if running "$pidfile"; then
    die "host is still running without its supervisor (pid $(<"$pidfile")); stop it first"
  fi
  rm -f -- "$supervisor_pidfile" "$pidfile"
  # QQBOT_DATA_DIR and the explicit CLI option both select the same persistent directory.
  QQBOT_HOME="$home" QQBOT_CONFIG="$config" QQBOT_BINARY="$binary" QQBOT_DATA_DIR="$home" \
    nohup "$root/scripts/qqbot-supervise.sh" \
    >>"$output_log" 2>&1 </dev/null 8>&- &
  local pid=$!
  printf '%s\n' "$pid" > "$supervisor_pidfile.tmp.$$"
  mv "$supervisor_pidfile.tmp.$$" "$supervisor_pidfile"
  chmod 600 "$supervisor_pidfile"
  local i
  for i in {1..50}; do
    if running "$pidfile"; then
      printf 'started supervisor=%s host=%s data=%s\n' "$pid" "$(<"$pidfile")" "$home"
      return 0
    fi
    # The just-forked process may not have exec'd yet, so /proc/cmdline can
    # still name qqbotctl. Its PID is known here and is only polled, never signalled.
    if ! kill -0 "$pid" 2>/dev/null; then
      tail -n 20 "$output_log" >&2 || true
      die "supervisor exited during startup"
    fi
    sleep 0.1
  done
  tail -n 20 "$output_log" >&2 || true
  die "host did not start within 5 seconds"
}

stop() {
  local supervisor="" child="" i
  supervisor="$(owned_pid "$supervisor_pidfile" supervisor || true)"
  child="$(owned_pid "$pidfile" host || true)"
  [[ -n "$supervisor$child" ]] || { printf 'not running\n'; return 0; }
  # Stop the watchdog first so it cannot restart the child while we wait for
  # the child's own graceful SQLite/native shutdown.
  [[ -z "$supervisor" ]] || kill -TERM "$supervisor" 2>/dev/null || true
  if [[ -n "$supervisor" && -z "$child" ]]; then
    for i in {1..50}; do
      child="$(owned_pid "$pidfile" host || true)"
      [[ -n "$child" ]] || ! pid_is_expected "$supervisor" "$supervisor_script" || break
      sleep 0.1
    done
  fi
  [[ -z "$child" ]] || kill -TERM "$child" 2>/dev/null || true
  if [[ -n "$child" ]] && ! wait_for_exit "$child" host 100; then
    if pid_is_expected "$child" "$binary"; then
      kill -KILL "$child" 2>/dev/null || true
    fi
    wait_for_exit "$child" host 20 || true
    die "host did not stop after SIGTERM; SIGKILL was required"
  fi
  if [[ -n "$supervisor" ]] && ! wait_for_exit "$supervisor" supervisor 50; then
    if pid_is_expected "$supervisor" "$supervisor_script"; then
      kill -KILL "$supervisor" 2>/dev/null || true
    fi
    wait_for_exit "$supervisor" supervisor 20 || true
    die "supervisor did not stop after SIGTERM"
  fi
  [[ -z "$child" ]] || remove_pidfile_if_value "$pidfile" "$child"
  [[ -z "$supervisor" ]] || remove_pidfile_if_value "$supervisor_pidfile" "$supervisor"
  printf 'stopped\n'
}

status() {
  local supervisor=stopped child=stopped
  running "$supervisor_pidfile" && supervisor="running pid=$(<"$supervisor_pidfile")"
  running "$pidfile" && child="running pid=$(<"$pidfile")"
  printf 'supervisor: %s\nhost: %s\ndata: %s\nconfig: %s\n' "$supervisor" "$child" "$home" "$config"
  running "$supervisor_pidfile" || running "$pidfile"
}

case "${1:-}" in
  start) acquire_control_lock; start ;;
  stop) acquire_control_lock; stop ;;
  restart) acquire_control_lock; stop; start ;;
  status) status ;;
  logs) prepare; tail -n "${2:-100}" "$home"/logs/*.jsonl 2>/dev/null || tail -n "${2:-100}" "$output_log" ;;
  *) printf 'Usage: %s {start|stop|restart|status|logs [lines]}\n' "$0" >&2; exit 2 ;;
esac
