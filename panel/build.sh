#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
output=${1:-bin/xray-panel}
snapshot=${2:-}
lock=bin/.build-lock
mkdir -p bin
if ! mkdir "$lock" 2>/dev/null; then
  echo "该工作目录已有构建任务（$(cat "$lock/owner" 2>/dev/null || echo '正在加锁')）。" >&2
  echo "若上次构建异常中止，确认其 npm、Vite 和 Go 子进程均已退出后，从 panel/ 执行 rm -f $lock/owner && rmdir $lock" >&2
  exit 1
fi
trap 'rm -f -- "$lock/owner"; rmdir -- "$lock"' EXIT
trap 'exit 1' HUP INT TERM
printf '%s PID %s\n' "$(hostname)" "$$" > "$lock/owner"
npm --prefix web ci
npm --prefix web run build
mkdir -p "$(dirname "$output")"
CGO_ENABLED=0 go build -trimpath -o "$output" .
if [[ -n $snapshot ]]; then
  cp -- "$output" "$snapshot"
  chmod a-w -- "$snapshot"
fi
