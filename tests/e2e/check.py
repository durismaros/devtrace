"""Asserts that DevTrace's summary.json for the synthetic dataset (gen.py) finds what was planted in it."""
import json
import sys

ids = dict(zip(*[iter(sys.argv[2].split())] * 2)) if len(sys.argv) > 2 else {}
s = json.load(open(sys.argv[1]))
errors = []


def expect(name, actual, wanted):
    if actual != wanted:
        errors.append(f"{name}: expected {wanted!r}, got {actual!r}")


def near(name, actual, wanted, tol=0.01):
    if actual is None or abs(actual - wanted) > tol:
        errors.append(f"{name}: expected ~{wanted}, got {actual!r}")


expect("launches.total", s["launches"]["total"], 24)
expect("launches.analysed", s["launches"]["analysed"], 24)
expect("launches.completeWindows", s["launches"]["completeWindows"], 24)
expect("history.complete", s["history"]["complete"], True)
expect("bundlers", len(s["cluster"]["bundlers"]), 2)
expect("support", len(s["cluster"]["support"]), 2)
expect("operators", len(s["cluster"]["operators"]), 0)
expect("recurringBots", s["cluster"]["recurringBots"], 4)
expect("coSignedPairs", s["cluster"]["coSignedPairs"], 1)
near("economics.totalSol", s["economics"]["totalSol"], 21.158)
near("economics.creatorFeesSol", s["economics"]["creatorFeesSol"], 1.2)
near("economics.routedOutsideTradesSol", s["economics"]["routedOutsideTradesSol"], 24)
expect("launcher.isPrivate", s["launcher"]["isPrivate"], True)
expect("launcher.feesReturnToDev", len(s["launcher"]["feesReturnToDev"]), 1)
expect("funding.realSourceLabel", s["funding"]["realSourceLabel"], "Bybit Hot Wallet 10")
expect("funding.relays", len(s["funding"]["relays"]), 1)
if ids:
    expect("bundler addresses", sorted(s["cluster"]["bundlers"]), sorted([ids["B1"], ids["B2"]]))
    expect("support addresses", sorted(s["cluster"]["support"]), sorted([ids["S1"], ids["S2"]]))
    expect("launcher.feeWallets", s["launcher"]["feeWallets"], [ids["FEE"]])
    expect("funding.funder", s["funding"]["funder"], ids["FUNDER"])

if errors:
    print(f"FAIL {sys.argv[1]}")
    for e in errors:
        print("  " + e)
    sys.exit(1)
print(f"OK   {sys.argv[1]}")
