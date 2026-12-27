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
output_log="$home/supervisor.log"
max_log_bytes="${QQBOT_MAX_SUPERVISOR_LOG_BYTES:-5242880}"

die() { printf 'qqbotctl: %s\n' "$*" >&2; exit 1; }
running() {
  [[ -f "$1" ]] || return 1
  local pid
  pid="$(<"$1")"
  [[ "$pid" =~ ^[1-9][0-9]*$ ]] && kill -0 "$pid" 2>/dev/null
}

prepare() {
  [[ -x "$binary" ]] || die "executable not found: $binary (set QQBOT_BINARY)"
  [[ -f "$config" ]] || die "config not found: $config (set QQBOT_CONFIG)"
  mkdir -p "$home"
  chmod 700 "$home"
  touch "$lockfile" "$output_log"
  chmod 600 "$lockfile" "$output_log"
}

start() {
  prepare
  if running "$supervisor_pidfile"; then die "already running (pid $(<"$supervisor_pidfile"))"; fi
  rm -f -- "$supervisor_pidfile" "$pidfile"
  # QQBOT_DATA_DIR and the explicit CLI option both select the same persistent directory.
  QQBOT_HOME="$home" QQBOT_CONFIG="$config" QQBOT_BINARY="$binary" QQBOT_DATA_DIR="$home" \
    nohup "$root/scripts/qqbot-supervise.sh" \
    >>"$output_log" 2>&1 </dev/null &
  local pid=$!
  printf '%s\n' "$pid" > "$supervisor_pidfile.tmp"
  mv "$supervisor_pidfile.tmp" "$supervisor_pidfile"
  chmod 600 "$supervisor_pidfile"
  local i
  for i in {1..50}; do
    if running "$pidfile"; then
      printf 'started supervisor=%s host=%s data=%s\n' "$pid" "$(<"$pidfile")" "$home"
      return 0
    fi
    if ! running "$supervisor_pidfile"; then
      tail -n 20 "$output_log" >&2 || true
      die "supervisor exited during startup"
    fi
    sleep 0.1
  done
  tail -n 20 "$output_log" >&2 || true
  die "host did not start within 5 seconds"
}

stop() {
  local supervisor="" child=""
  running "$supervisor_pidfile" && supervisor="$(<"$supervisor_pidfile")"
  running "$pidfile" && child="$(<"$pidfile")"
  [[ -n "$supervisor$child" ]] || { printf 'not running\n'; return 0; }
  # Stop the watchdog first so it cannot restart the child while we wait for
  # the child's own graceful SQLite/native shutdown.
  [[ -z "$supervisor" ]] || kill -TERM "$supervisor" 2>/dev/null || true
  if [[ -n "$supervisor" && -z "$child" ]]; then
    sleep 0.1
    running "$pidfile" && child="$(<"$pidfile")"
  fi
  [[ -z "$child" ]] || kill -TERM "$child" 2>/dev/null || true
  local i
  for i in {1..100}; do
    running "$pidfile" || break
    sleep 0.1
  done
  for i in {1..50}; do
    kill -0 "$supervisor" 2>/dev/null || break
    sleep 0.1
  done
  if kill -0 "$supervisor" 2>/dev/null; then
    kill -KILL "$supervisor" 2>/dev/null || true
  fi
  if running "$pidfile"; then
    kill -KILL "$child" 2>/dev/null || true
    die "host did not stop after SIGTERM; SIGKILL was required"
  fi
  rm -f -- "$pidfile" "$supervisor_pidfile"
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
  start) start ;;
  stop) stop ;;
  restart) stop; start ;;
  status) status ;;
  logs) prepare; tail -n "${2:-100}" "$home"/logs/*.jsonl 2>/dev/null || tail -n "${2:-100}" "$output_log" ;;
  *) printf 'Usage: %s {start|stop|restart|status|logs [lines]}\n' "$0" >&2; exit 2 ;;
esac
