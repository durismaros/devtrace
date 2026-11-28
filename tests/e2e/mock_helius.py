"""Minimal Helius mock serving the synthetic dataset: getTransactionsForAddress, getSignaturesForAddress,
getTransaction, getAssetBatch, getBalance and a 403 Wallet API (free plan behaviour)."""
import json, os, sys
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

src = sys.argv[1]; port = int(sys.argv[2]); no_gtfa = len(sys.argv) > 3
by_addr, by_sig = {}, {}
txdir = os.path.join(src, "cache", "tx")
for f in os.listdir(txdir):
    if not f.endswith(".jsonl"): continue
    a = f[:-6]
    for line in open(os.path.join(txdir, f)):
        if not line.strip(): continue
        t = json.loads(line); s = t["transaction"]["signatures"][0]
        by_sig[s] = t; by_addr.setdefault(a, {})[s] = t
assets = {json.loads(l)["id"]: json.loads(l) for l in open(os.path.join(src, "cache", "assets.jsonl"))}
calls = {}

class H(BaseHTTPRequestHandler):
    def log_message(self, *a): pass
    def send(self, code, obj):
        b = json.dumps(obj).encode(); self.send_response(code); self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(b))); self.end_headers(); self.wfile.write(b)
    def do_POST(self):
        body = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
        if self.path.startswith("/v1/wallet/batch-identity"):
            return self.send(403, {"error": "Wallet API requires a paid plan", "code": 403})
        m = body["method"]; p = body["params"]; calls[m] = calls.get(m, 0) + 1
        if m == "getTransactionsForAddress":
            if no_gtfa: return self.send(200, {"jsonrpc": "2.0", "id": 1, "error": {"code": -32601, "message": "Method not found"}})
            addr, o = p
            assert o["transactionDetails"] == "full" and o["encoding"] == "jsonParsed", o
            txs = sorted(by_addr.get(addr, {}).values(), key=lambda t: (t["slot"], t["transactionIndex"]), reverse=o.get("sortOrder") == "desc")
            gt = o.get("filters", {}).get("slot", {}).get("gt")
            if gt is not None: txs = [t for t in txs if t["slot"] > gt]
            off = int(o.get("paginationToken") or 0); lim = o.get("limit", 1000)
            page = txs[off:off + lim]; nxt = str(off + lim) if off + lim < len(txs) else None
            return self.send(200, {"jsonrpc": "2.0", "id": 1, "result": {"data": page, "paginationToken": nxt}})
        if m == "getSignaturesForAddress":
            addr, o = p
            txs = sorted(by_addr.get(addr, {}).values(), key=lambda t: (t["slot"], t["transactionIndex"]), reverse=True)
            sigs = [t["transaction"]["signatures"][0] for t in txs]
            if o.get("before"): sigs = sigs[sigs.index(o["before"]) + 1:]
            res = [{"signature": s, "slot": by_sig[s]["slot"], "blockTime": by_sig[s]["blockTime"], "err": None} for s in sigs[:o.get("limit", 1000)]]
            return self.send(200, {"jsonrpc": "2.0", "id": 1, "result": res})
        if m == "getTransaction":
            t = dict(by_sig.get(p[0])); t.pop("transactionIndex", None)
            return self.send(200, {"jsonrpc": "2.0", "id": 1, "result": t})
        if m == "getAssetBatch":
            return self.send(200, {"jsonrpc": "2.0", "id": 1, "result": [assets.get(i) for i in p["ids"]]})
        if m == "getBalance":
            return self.send(200, {"jsonrpc": "2.0", "id": 1, "result": {"value": 1_000_000_000}})
        self.send(200, {"jsonrpc": "2.0", "id": 1, "error": {"code": -32601, "message": f"unknown {m}"}})

srv = ThreadingHTTPServer(("127.0.0.1", port), H)
import atexit; atexit.register(lambda: print("calls", calls, flush=True))
try: srv.serve_forever()
except KeyboardInterrupt: pass
