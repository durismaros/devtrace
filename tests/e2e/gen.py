"""Generates a synthetic Helius cache (raw jsonParsed transactions) for an offline end-to-end test of DevTrace."""
import json, os, random, struct, hashlib, sys

random.seed(7)
ALPH = "123456789ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz"

def b58(b: bytes) -> str:
    n = int.from_bytes(b, "big"); s = ""
    while n > 0:
        n, r = divmod(n, 58); s = ALPH[r] + s
    return "1" * (len(b) - len(b.lstrip(b"\0"))) + s

def addr(tag, suffix=""):
    a = b58(hashlib.sha256(tag.encode()).digest())
    return a[:-4] + suffix if suffix else a

SYS = "11111111111111111111111111111111"; CB = "ComputeBudget111111111111111111111111111111"
T22 = "TokenzQdBNbLqP5VEhdkAS6EPFLC1PHnBqCXEpPxuEb"; PUMP_PROG = "6EF8rrecthR5Dkzon8Nwu78hRvfCKubJ14M5uBEwF6P"
CLMM = "CAMMCzo5YL8w4VFF8KVHrK22GGUsp5VTaW7grrKgrWqK"; WSOL = "So11111111111111111111111111111111111111112"
USDC = "EPjFWdd5AufqSSqeM2qN1xzybapC8G4wEGGkZwyTDt1v"
DEV = addr("dev"); FUNDER = addr("funder"); CEX = addr("cex-hot"); TREASURY = addr("treasury")
B1 = addr("bundler1"); B2 = addr("bundler2"); FEE = addr("feewallet"); TOOLAUTHOR = addr("toolauthor")
PROFIT = addr("profit"); BOTS = [addr(f"bot{i}") for i in range(4)]; QUOTE = addr("pumpquote")
OTHERDEV = addr("otherdev")
RELAY = addr("relay-b2"); RELAY_BOT = addr("relay-bot3"); ROUTER = addr("router"); COLLECTOR = addr("collector")
S1 = addr("support1"); S2 = addr("support2"); ALLOC = addr("alloc"); OUTLIER = addr("outlier")
DUST = [addr(f"dust{i}") for i in range(30)]
CURVE = lambda m: addr("curve" + m)

out = sys.argv[1]
txdir = os.path.join(out, "cache", "tx"); os.makedirs(txdir, exist_ok=True)
os.makedirs(os.path.join(out, "cache", "metadata"), exist_ok=True)
files = {}
def emit(addresses, tx):
    for a in set(addresses):
        files.setdefault(a, []).append(json.dumps(tx))

slot = 400_000_000; t0 = 1761350400  # 2025-10-25
sig_n = 0
def sig():
    global sig_n; sig_n += 1
    return b58(hashlib.sha256(f"sig{sig_n}".encode()).digest() + hashlib.sha256(f"x{sig_n}".encode()).digest())

def tx(signers, slot, t, idx, native, tokens, top, inner=None, fee=10000, logs=None):
    """native: {addr: lamport delta}; tokens: list of (owner, mint, pre_raw, post_raw, decimals)."""
    keys = list(dict.fromkeys(signers + list(native.keys()) + [o for o, *_ in tokens] + [SYS, PUMP_PROG, T22, CB]))
    pre = [10_000_000_000 for _ in keys]; post = list(pre)
    for a, d in native.items():
        post[keys.index(a)] += d
    payer = keys.index(signers[0]); post[payer] -= fee
    pre_t, post_t = [], []
    for i, (owner, mint, a, b, dec) in enumerate(tokens):
        ta = {"accountIndex": 100 + i, "mint": mint, "owner": owner, "programId": T22}
        if a is not None: pre_t.append({**ta, "uiTokenAmount": {"amount": str(a), "decimals": dec, "uiAmount": a / 10**dec, "uiAmountString": str(a / 10**dec)}})
        if b is not None: post_t.append({**ta, "uiTokenAmount": {"amount": str(b), "decimals": dec, "uiAmount": b / 10**dec, "uiAmountString": str(b / 10**dec)}})
    return {"slot": slot, "transactionIndex": idx, "blockTime": t,
            "transaction": {"signatures": [sig()], "message": {
                "accountKeys": [{"pubkey": k, "signer": k in signers, "writable": True, "source": "transaction"} for k in keys],
                "instructions": top, "recentBlockhash": "x"}},
            "meta": {"err": None, "fee": fee, "preBalances": pre, "postBalances": post, "preTokenBalances": pre_t, "postTokenBalances": post_t,
                     "innerInstructions": inner or [], "logMessages": logs or [], "computeUnitsConsumed": 150000}}

def sys_transfer(src, dst, lamports):
    return {"program": "system", "programId": SYS, "parsed": {"type": "transfer", "info": {"source": src, "destination": dst, "lamports": lamports}}, "stackHeight": None}

def cb(limit, price):
    return [{"programId": CB, "accounts": [], "data": b58(bytes([2]) + struct.pack("<I", limit))},
            {"programId": CB, "accounts": [], "data": b58(bytes([3]) + struct.pack("<Q", price))}]

def pump_create(mint, name, sym, uri):
    data = bytes([214, 144, 76, 236, 95, 139, 49, 180])
    for s in (name, sym, uri):
        e = s.encode(); data += struct.pack("<I", len(e)) + e
    data += hashlib.sha256(DEV.encode()).digest() + b"\0"
    return {"programId": PUMP_PROG, "accounts": [mint, addr("mintauth"), CURVE(mint), addr("abc"), addr("global"), DEV], "data": b58(data)}

def pump_ix():
    return {"programId": PUMP_PROG, "accounts": [], "data": b58(b"\x66\x06\x3d\x12\x01\xda\xeb\xea" + b"\0" * 16)}

SOLL = 1_000_000_000
# --- dev funding and early activity
emit([FUNDER], tx([CEX], slot - 300, t0 - 120, 1, {CEX: -20 * SOLL, FUNDER: 20 * SOLL}, [], [sys_transfer(CEX, FUNDER, 20 * SOLL)]))
emit([DEV, FUNDER], tx([FUNDER], slot, t0, 3, {FUNDER: -int(19.92 * SOLL), DEV: int(19.92 * SOLL)}, [], [sys_transfer(FUNDER, DEV, int(19.92 * SOLL))]))
emit([DEV, TREASURY], tx([DEV], slot + 5, t0 + 10, 2, {DEV: -70 * SOLL, TREASURY: 70 * SOLL}, [], [sys_transfer(DEV, TREASURY, 70 * SOLL)]))
for k in range(7):  # a busy wallet, not a relay
    r = addr(f"treasury-out{k}")
    emit([TREASURY], tx([TREASURY], slot + 200 + k, t0 + 900 + k, 1, {TREASURY: -SOLL // 10, r: SOLL // 10}, [], [sys_transfer(TREASURY, r, SOLL // 10)]))
emit([B1, TREASURY], tx([TREASURY], slot + 10, t0 + 30, 2, {TREASURY: -int(29.94 * SOLL), B1: int(29.94 * SOLL)}, [], [sys_transfer(TREASURY, B1, int(29.94 * SOLL))]))
emit([RELAY, TREASURY], tx([TREASURY], slot + 11, t0 + 35, 2, {TREASURY: -30 * SOLL, RELAY: 30 * SOLL}, [], [sys_transfer(TREASURY, RELAY, 30 * SOLL)]))
emit([B2, RELAY], tx([RELAY], slot + 40, t0 + 95, 2, {RELAY: -int(29.94 * SOLL), B2: int(29.94 * SOLL)}, [], [sys_transfer(RELAY, B2, int(29.94 * SOLL))]))
for sw in (S1, S2):
    emit([DEV, sw], tx([DEV], slot + 15, t0 + 40, 3, {DEV: -5 * SOLL, sw: 5 * SOLL}, [], [sys_transfer(DEV, sw, 5 * SOLL)]))
for i, bot in enumerate(BOTS[:3]):
    emit([bot], tx([CEX], slot - 100 + i, t0 - 600, 5, {CEX: -10 * SOLL, bot: 10 * SOLL}, [], [sys_transfer(CEX, bot, 10 * SOLL)]))
emit([RELAY_BOT], tx([CEX], slot - 90, t0 - 500, 5, {CEX: -10 * SOLL, RELAY_BOT: 10 * SOLL}, [], [sys_transfer(CEX, RELAY_BOT, 10 * SOLL)]))
emit([RELAY_BOT, BOTS[3]], tx([RELAY_BOT], slot - 80, t0 - 470, 5, {RELAY_BOT: -int(9.99 * SOLL), BOTS[3]: int(9.99 * SOLL)}, [], [sys_transfer(RELAY_BOT, BOTS[3], int(9.99 * SOLL))]))
for d in DUST:  # spam: 1 lamport "payments" to the fee wallet
    emit([FEE], tx([d], slot + 30, t0 + 60, 9, {d: -1, FEE: 1}, [], [sys_transfer(d, FEE, 1)]))
emit([FEE], tx([TOOLAUTHOR], slot - 20000, t0 - 9 * 86400, 1, {TOOLAUTHOR: -SOLL // 10, FEE: SOLL // 10}, [], [sys_transfer(TOOLAUTHOR, FEE, SOLL // 10)]))
# Quote token price observations in B1's history (SOL -> QUOTE swaps on Raydium)
for k in range(6):
    emit([B1], tx([B1], slot + 20 + k, t0 + 40 + k, 1, {B1: -int(1.72 * SOLL)}, [(B1, QUOTE, 0, int(1.72 / 3.6e-5 * 1e6), 6)], [{"programId": CLMM, "accounts": [], "data": "1"}]))

names = ["Doge Mars", "PEPE CEO", "Trump Cat", "Elon Frog", "Moon Pup", "Based Ape", "Gm Frens", "Doge Mars", "Sol Cat", "Wif Hat", "Bonk Inu", "Pump King"]
handles = ["elonmusk", "cb_doge", "elonmusk", "pumpdotfun", "devlaunches"]
launch_slot = slot + 1000; t = t0 + 3600
dev_balance_tokens = {}
for n in range(24):
    mint = addr(f"mint{n}", "pump")
    name = names[n % len(names)]; sym = name.split()[0].upper()[:6]
    quote_pump = n % 3 == 0
    dev_buy = [5.03, 8.05, 15.08][n % 3]
    dev_tokens = int(dev_buy * 30_000_000 * 1e6)
    uri = f"https://ipfs.io/ipfs/Qm{n:040d}"
    tweet_ms = t * 1000 - 400 if n % 5 == 4 else (t - 8 - (n % 6) * 12) * 1000
    tweet_id = (tweet_ms - 1288834974657) << 22
    meta = {"name": name, "symbol": sym, "description": "the next 100x" if n % 4 else "", "image": f"https://ipfs.io/ipfs/img{n % 9}",
            "twitter": f"https://x.com/{handles[n % 5]}/status/{tweet_id}", "createdOn": "https://pump.fun", "website": "https://example.com" if n % 5 == 0 else ""}
    with open(os.path.join(out, "cache", "metadata", mint + ".json"), "w") as f:
        json.dump({"uri": uri, "body": meta}, f)
    involved = [DEV, mint]
    native = {DEV: -int((dev_buy + 0.025 + 0.0213) * SOLL), FEE: int(0.025 * SOLL), CURVE(mint): int(0.0213 * SOLL)}
    toks = [(DEV, mint, None, dev_tokens, 6)]
    top = cb(250000, 1500000) + [pump_create(mint, name, sym, uri), sys_transfer(DEV, FEE, int(0.025 * SOLL))]
    inner = [{"index": 2, "instructions": [
        {"program": "spl-token", "programId": T22, "parsed": {"type": "initializeMint2", "info": {"mint": mint, "decimals": 6, "mintAuthority": addr("mintauth")}}},
        {"program": "system", "programId": SYS, "parsed": {"type": "createAccount", "info": {"source": DEV, "newAccount": CURVE(mint), "lamports": int(0.0213 * SOLL)}}}]}]
    if quote_pump:
        toks.append((DEV, QUOTE, None, int(50 * 1e6), 6))  # leftover quote
        top.append({"programId": CLMM, "accounts": [], "data": "1"})
    if n % 2 == 1:
        emit([DEV, ROUTER], tx([DEV], launch_slot - 3, t - 2, 4, {DEV: -2 * SOLL, ROUTER: 2 * SOLL}, [], [sys_transfer(DEV, ROUTER, 2 * SOLL)]))
    create = tx([DEV, mint], launch_slot, t, 7, native, toks, top, inner, fee=10000, logs=["Program log: Instruction: CreateV2"])
    emit([DEV, mint, FEE], create)
    price = dev_buy / (dev_tokens / 1e6)  # SOL per token at launch
    seq = []  # (slot_off, sec_off, wallet, side, sol, quote)
    seq += [(1, 0.4, B1, "buy", 1.72), (1, 0.4, B2, "buy", 1.61)]
    seq += [(2, 0.8, BOTS[0], "buy", 0.5), (3, 1.2, BOTS[1], "buy", round(random.uniform(0.2, 0.9), 3))]
    if n % 2 == 0: seq.append((4, 1.6, BOTS[2], "buy", 0.3))
    if n % 3 == 1: seq.append((5, 1.8, BOTS[3], "buy", 0.25))
    organic = [addr(f"org{n}-{k}") for k in range(random.randint(2, 6))]
    for k, o in enumerate(organic): seq.append((5 + k * 3, 2 + k * 1.3, o, "buy", round(random.uniform(0.05, 1.5), 3)))
    seq += [(6, 2.4, DEV, "sell", dev_buy * 0.45), (7, 2.8, DEV, "sell", dev_buy * 0.4), (9, 3.6, DEV, "sell", dev_buy * 0.35)]
    seq += [(7, 2.8, B1, "sell", 1.81), (8, 3.2, B2, "sell", 1.71)]
    seq += [(30, 12, BOTS[0], "sell", 0.31), (40, 16, BOTS[1], "sell", 0.1)]
    if n >= 2: seq += [(10, 4.0, S1, "buy", 1.0), (50, 20, S1, "sell", 0.6)]
    if n % 2 == 0: seq += [(12, 4.8, S2, "buy", 0.8), (55, 22, S2, "sell", 0.5)]
    if n % 4 == 1: seq.append((20, 8, ALLOC, "sell", 0.4))
    if n == 5: seq.append((11, 4.4, OUTLIER, "buy", 0.06))
    holdings = {DEV: dev_tokens, ALLOC: 5_000_000 * 10**6}
    for (so, sec, w, side, sol) in sorted(seq, key=lambda x: x[0]):
        s = launch_slot + so; tt = t + int(sec)
        lam = int(sol * SOLL)
        tk = 1000 * 10**6 if w == OUTLIER else int(sol / price * 1e6)
        signers = [B1, B2] if (n == 3 and w == B2 and side == "buy") else [w]
        native = {}; toks = []; top = [pump_ix()]
        pre = holdings.get(w, 0)
        if side == "buy":
            post = pre + tk
            if quote_pump and w != DEV:
                q = int(sol / 3.6e-5 * 1e6)
                toks.append((w, QUOTE, q * 3, q * 2, 6)); toks.append((CURVE(mint), QUOTE, 0, q, 6))
            else:
                native = {w: -lam, CURVE(mint): lam}
        else:
            tk = min(pre, int(pre * 0.5) if w == DEV and so < 9 else pre)
            post = pre - tk
            if quote_pump and w != DEV:
                q = int(sol / 3.6e-5 * 1e6)
                toks.append((w, QUOTE, 0, q, 6)); toks.append((CURVE(mint), QUOTE, q * 5, q * 4, 6))
            else:
                native = {w: lam, CURVE(mint): -lam}
        if w in (B1, B2):
            top.append(sys_transfer(w, FEE, int(0.025 * SOLL))); native[w] = native.get(w, 0) - int(0.025 * SOLL); native[FEE] = int(0.025 * SOLL)
        holdings[w] = post
        toks.append((w, mint, pre if pre else None, post, 6))
        toks.append((CURVE(mint), mint, 10**15, 10**15 - (post - pre), 6))
        rec = tx(signers, s, tt, random.randint(0, 900), native, toks, top, logs=[f"Program log: Instruction: {'Buy' if side == 'buy' else 'Sell'}"])
        emit([mint] + signers + ([FEE] if w in (B1, B2) else []), rec)
    launch_slot += random.randint(1500, 2400); t += random.randint(600, 1000)

# Creator fees and profit withdrawals
for k in range(3):
    emit([DEV], tx([DEV], launch_slot + k, t + k * 60, 4, {DEV: int(0.4 * SOLL)}, [], [pump_ix()], logs=["Program log: Instruction: CollectCreatorFee"]))
for k in range(4):
    emit([DEV, PROFIT], tx([DEV], launch_slot + 50 + k, t + 300 + k, 2, {DEV: -int(57.09 * SOLL), PROFIT: int(57.09 * SOLL)}, [], [sys_transfer(DEV, PROFIT, int(57.09 * SOLL))]))
for k in range(4):
    for sw in (S1, S2):
        emit([DEV, sw], tx([DEV], launch_slot + 60 + k, t + 320 + k * 30, 3, {DEV: -3 * SOLL, sw: 3 * SOLL}, [], [sys_transfer(DEV, sw, 3 * SOLL)]))
emit([B1, B2, PROFIT], tx([B1, B2], launch_slot + 90, t + 450, 1, {B1: -5 * SOLL, B2: -5 * SOLL, PROFIT: 10 * SOLL}, [],
                         [sys_transfer(B1, PROFIT, 5 * SOLL), sys_transfer(B2, PROFIT, 5 * SOLL)]))
emit([FEE, COLLECTOR], tx([FEE], launch_slot + 95, t + 500, 1, {FEE: -SOLL // 2, COLLECTOR: SOLL // 2}, [], [sys_transfer(FEE, COLLECTOR, SOLL // 2)]))
emit([COLLECTOR, DEV], tx([COLLECTOR], launch_slot + 96, t + 520, 1, {COLLECTOR: -int(0.45 * SOLL), DEV: int(0.45 * SOLL)}, [], [sys_transfer(COLLECTOR, DEV, int(0.45 * SOLL))]))
# Bundler sends profit to the dev
emit([B1, DEV], tx([B1], launch_slot + 80, t + 400, 1, {B1: -3 * SOLL, DEV: 3 * SOLL}, [], [sys_transfer(B1, DEV, 3 * SOLL)]))
# Another wallet using the same launcher
for k in range(3):
    m = addr(f"othermint{k}", "pump")
    inner = [{"index": 0, "instructions": [{"program": "spl-token", "programId": T22, "parsed": {"type": "initializeMint2", "info": {"mint": m, "decimals": 6}}}]}]
    emit([FEE], tx([OTHERDEV, m], slot - 9000 + k, t0 - 5 * 86400 + k * 600, 1, {OTHERDEV: -int(1.05 * SOLL), FEE: int(0.025 * SOLL)}, [(OTHERDEV, m, None, 10**12, 6)],
                   [pump_create(m, "Old Coin", "OLD", "https://ipfs.io/ipfs/old"), sys_transfer(OTHERDEV, FEE, int(0.025 * SOLL))], inner))

for a, lines in files.items():
    with open(os.path.join(txdir, a + ".jsonl"), "w") as f:
        f.write("\n".join(lines) + "\n")
    complete = a in (DEV, FEE, B1, B2)
    state = {"Complete": complete, "Capped": False, "BackfillToken": None, "NewestSlot": 0, "HeadToken": None, "HeadExhausted": True, "HeadCount": len(lines)}
    with open(os.path.join(txdir, a + ".state.json"), "w") as f:
        json.dump(state, f)

def asset(id_, name=None, sym=None, uri=None, price=None, supply=1_000_000_000 * 10**6):
    return {"id": id_, "content": {"json_uri": uri, "metadata": {"name": name, "symbol": sym}, "links": {}}, "token_info": {"supply": supply, "decimals": 6, **({"price_info": {"price_per_token": price, "currency": "USDC"}} if price else {})}}
with open(os.path.join(out, "cache", "assets.jsonl"), "w") as f:
    f.write(json.dumps(asset(WSOL, "Wrapped SOL", "SOL", None, 70.5, 10**18)) + "\n")
    f.write(json.dumps(asset(USDC, "USD Coin", "USDC", None, 1.0)) + "\n")
    f.write(json.dumps(asset(QUOTE, "Pump", "PUMP", None, 0.00254)) + "\n")
with open(os.path.join(out, "labels.csv"), "w") as f:
    f.write(f"{CEX},Bybit Hot Wallet 10\n")
print(DEV)
print("B1", B1, "B2", B2, "FEE", FEE, "TREASURY", TREASURY)
print("S1", S1, "S2", S2, "RELAY", RELAY, "ROUTER", ROUTER, "COLLECTOR", COLLECTOR, "ALLOC", ALLOC, "BOT3", BOTS[3], "FUNDER", FUNDER)
