#!/bin/sh
set -eu
cd "$(dirname "$0")"
export OPENBLAS_NUM_THREADS=1 OMP_NUM_THREADS=1
exec ../../.local/ai-venv/bin/python -m uvicorn app:app --host 127.0.0.1 --port 8091 --no-access-log
