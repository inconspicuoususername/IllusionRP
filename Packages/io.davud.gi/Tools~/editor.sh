#!/bin/bash
# editor.sh pids | start <project> | kill   -- bounded, never loops on launch
UNITY=/home/davud/Unity/Hub/Editor/6000.7.0f1/Editor/Unity
pids() { for p in /proc/[0-9]*; do e=$(readlink "$p/exe" 2>/dev/null); [ "$e" = "$UNITY" ] && echo "${p#/proc/}"; done; }
case "$1" in
  pids) pids ;;
  start)
    n=$(pids | wc -l); if [ "$n" -ne 0 ]; then echo "refusing: $n Unity processes exist"; exit 1; fi
    setsid nohup "$UNITY" -projectPath "$2" >/dev/null 2>&1 < /dev/null &
    echo "started $!" ;;
  kill)
    n=$(pids | wc -l); if [ "$n" -gt 12 ]; then echo "abort: $n processes (chain?)"; exit 2; fi
    for p in $(pids); do kill -STOP "$p" 2>/dev/null; done
    for p in $(pids); do kill -KILL "$p" 2>/dev/null; done
    for i in 1 2 3 4 5 6 7 8 9 10; do [ -z "$(pids)" ] && { echo gone; exit 0; }; sleep 0.5; done
    echo "still alive: $(pids)"; exit 3 ;;
esac
