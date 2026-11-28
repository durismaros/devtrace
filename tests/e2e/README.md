# End-to-end test

`gen.py` generates a fake Helius cache: 24 launches, two bundlers (one funded through a relay, one co-signing with the other), two support wallets, outside sniper bots, a dev-buy routing wallet, a launcher fee wallet with dust payers and a second launcher user, fee money returning to the dev, and a PUMP-quoted curve. `check.py` asserts that DevTrace's `summary.json` finds all of it.

Run everything (needs .NET and python3):

```bash
tests/e2e/run.sh            # KEEP=1 keeps the temporary folder for inspection
```

The script runs three modes:

1. **offline**: `report` on the generated cache, with no network.
2. **online**: `run` against `mock_helius.py`, which serves the dataset through `getTransactionsForAddress`, `getAssetBatch`, `getBalance` and a Wallet API that answers 403 (free-plan behaviour).
3. **online fallback**: the same, but the mock rejects `getTransactionsForAddress`, so the standard-RPC path (`getSignaturesForAddress` + `getTransaction`) is used.

Manual use:

```bash
python3 tests/e2e/gen.py /tmp/da                     # prints the synthetic dev address first
dotnet run -c Release --project src/DevTrace -- report <DEV> --data /tmp/da

python3 tests/e2e/mock_helius.py /tmp/da 8765 &      # add "nogtfa" to test the standard-RPC fallback
HELIUS_RPC_URL=http://127.0.0.1:8765 HELIUS_API_URL=http://127.0.0.1:8765 \
  dotnet run -c Release --project src/DevTrace -- run <DEV> --key test --data /tmp/da-online --no-offchain
```
