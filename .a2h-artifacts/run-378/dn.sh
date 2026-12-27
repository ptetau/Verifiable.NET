#!/bin/bash
# dn <command...>: at most two heavy builds or tests at a time across agents, each started only with 5 GB of memory free.
main() {
  local free=0 slot=
  for _ in $(seq 1080); do
    for s in "" 2; do
      exec 9>"/tmp/verifiable-dn.lock$s"
      flock -n 9 && { slot=x; break; }
    done
    [ -n "$slot" ] && break
    sleep 5
  done
  [ -n "$slot" ] || { echo "dn: no slot after 90 minutes" >&2; exit 75; }
  for _ in $(seq 360); do
    free=$(awk '/MemAvailable/{print int($2/1024)}' /proc/meminfo)
    [ "$free" -ge 5000 ] && break
    sleep 10
  done
  [ "$free" -ge 5000 ] || { echo "dn: only ${free} MB free after an hour" >&2; exit 75; }
  "$@" 9>&-
  exit $?
}
main "$@"
