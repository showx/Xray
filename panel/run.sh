#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
if [[ ! -d .venv ]]; then
  python3 -m venv .venv
  .venv/bin/pip install -U pip
  .venv/bin/pip install -r requirements.txt
fi
HOST="${PANEL_HOST:-0.0.0.0}"
PORT="${PANEL_PORT:-8080}"
exec .venv/bin/uvicorn app.main:app --host "$HOST" --port "$PORT"
