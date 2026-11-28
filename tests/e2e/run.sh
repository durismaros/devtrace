#!/usr/bin/env bash
# End-to-end test on a synthetic dataset:
#   1. offline: build the report from a generated cache (`report` command, no network)
#   2. online:  download everything from a local Helius mock (`run` command) with getTransactionsForAddress
#   3. online:  the same with the standard-RPC fallback (getSignaturesForAddress + getTransaction)
# Each run's summary.json is checked against what gen.py planted (bundlers, support wallets, relay, fee wallet...).
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
root="$(cd "$here/../.." && pwd)"
work="$(mktemp -d "${TMPDIR:-/tmp}/devtrace-e2e.XXXXXX")"
port="${E2E_PORT:-8765}"
mock_pid=""

cleanup() {
  if [[ -n "$mock_pid" ]]; then kill "$mock_pid" 2>/dev/null || true; fi
  if [[ "${KEEP:-0}" != "1" ]]; then rm -rf "$work"; else echo "kept $work"; fi
}
trap cleanup EXIT

echo "== build"
dotnet build "$root/src/DevTrace" -c Release --nologo -v quiet >/dev/null
app=(dotnet "$root/src/DevTrace/bin/Release/net8.0/DevTrace.dll")

echo "== generate synthetic cache"
python3 -I "$here/gen.py" "$work/synthetic" > "$work/ids.txt"
dev="$(head -1 "$work/ids.txt")"
ids="$(tail -n +2 "$work/ids.txt" | tr '\n' ' ')"

echo "== offline report"
"${app[@]}" report "$dev" --data "$work/synthetic" > "$work/offline.log" 2>&1 || { cat "$work/offline.log"; exit 1; }
python3 -I "$here/check.py" "$work/synthetic/$dev/summary.json" "$ids"

start_mock() {
  python3 -I "$here/mock_helius.py" "$work/synthetic" "$port" "$@" > "$work/mock.log" 2>&1 &
  mock_pid=$!
  for _ in $(seq 1 50); do
    if python3 -I -c "import socket,sys; s=socket.socket(); s.settimeout(0.2); sys.exit(s.connect_ex(('127.0.0.1', $port)))" 2>/dev/null; then return 0; fi
    sleep 0.1
  done
  echo "mock did not start"; cat "$work/mock.log"; exit 1
}

stop_mock() {
  kill "$mock_pid" 2>/dev/null || true
  wait "$mock_pid" 2>/dev/null || true
  mock_pid=""
}

online() {
  local name="$1"; shift
  echo "== online ($name)"
  mkdir -p "$work/$name"
  cp "$work/synthetic/labels.csv" "$work/$name/"
  start_mock "$@"
  HELIUS_RPC_URL="http://127.0.0.1:$port" HELIUS_API_URL="http://127.0.0.1:$port" \
    "${app[@]}" run "$dev" --key test --data "$work/$name" --no-offchain --rps 200 > "$work/$name.log" 2>&1 \
    || { cat "$work/$name.log"; exit 1; }
  stop_mock
  python3 -I "$here/check.py" "$work/$name/$dev/summary.json" "$ids"
}

online gtfa
online fallback nogtfa

echo "== all e2e checks passed"
