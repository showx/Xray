#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
umask 077
if [[ ! -x bin/xray-panel ]]; then
  mkdir -p bin
  CGO_ENABLED=0 go build -trimpath -o bin/xray-panel .
fi
exec ./bin/xray-panel "$@"
