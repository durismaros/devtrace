# Synthetic test

Generates a fake Helius cache (24 launches, bundlers, support wallets, relays, a routing wallet, dust payers, co-signed transactions) and runs DevTrace on it.

```bash
python3 gen.py data                      # prints the synthetic dev address
dotnet run -c Release --project .. -- report <DEV> --data data

# Online path against a local mock (add "nogtfa" to test the standard-RPC fallback)
python3 mock_helius.py data 8765 &
HELIUS_RPC_URL=http://127.0.0.1:8765 HELIUS_API_URL=http://127.0.0.1:8765 \
  dotnet run -c Release --project .. -- run <DEV> --key test --data online
```
