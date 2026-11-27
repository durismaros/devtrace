<div align="center">

<br/>

# DevTrace

*On-chain forensics for Solana token launchers.*

<br/>

![GitHub license](https://img.shields.io/badge/license-MIT-blue.svg)
![.NET](https://img.shields.io/badge/.NET-8.0-512BD4)
![C#](https://img.shields.io/badge/C%23-12.0-239120?logo=csharp&logoColor=white)
![Solana](https://img.shields.io/badge/Solana-9945FF?logo=solana&logoColor=white)
![Helius](https://img.shields.io/badge/data-Helius-E84125)

<br/>

[**Overview**](#overview) · [**Features**](#features) · [**Quick Start**](#quick-start) · [**Usage**](#usage) · [**Output**](#output) · [**How It Works**](#how-it-works) · [**Testing**](#testing) · [**License**](#license)

<br/>

</div>

---

## Overview

Give **DevTrace** a wallet that creates tokens (a "dev"). It downloads the dev's history, every token it launched, the first trades of each token and the funding of every wallet involved. Then it writes a report that shows how the operation works, who is behind it, and who loses money to it.

| Question | Answered by |
|---|---|
| How did it start? | Funding chain, first launch, weekly ramp-up |
| How does it launch? | Cadence, hours, dev-buy tiers, programs, fees |
| How are tokens chosen? | Names, X posts, post-to-launch delay, re-used images |
| Who buys? | Bundlers, support wallets, operators, outside bots |
| How are the wallets linked? | Co-signatures, funding through relays, transfers |
| Whose launcher is it? | Fee-wallet trace, other users, fees returning to the dev |
| Who profits? | Dev result, balance check, losses per group |

> **Every claim comes with its evidence.** Each wallet's role lists the on-chain links behind it, so the report can be checked transaction by transaction.

---

## Features

- **Cluster detection.** Co-signed transactions, relay-aware funding sources and direct transfers link wallets. Their behaviour then sorts them into bundlers, support wallets and operators.
- **Launcher tracing.** Finds the tool's fee wallet, every wallet that uses it, whether it is private, and whether its fees flow back to the dev.
- **Full economics.** The dev's result over its whole history, checked against its current balance, plus each group's result inside the trading windows.
- **Robust pricing.** Works with any router and with non-SOL quote tokens. A median filter stops a single mispriced trade from setting a token's peak.
- **Cached and resumable.** Every download is stored locally and shared between investigations. Interrupted runs resume, and reports can be rebuilt with no API calls.

---

## Quick Start

**Requirements:** [.NET 8 SDK](https://dotnet.microsoft.com/download) or newer, and a free [Helius API key](https://dashboard.helius.dev).

```bash
git clone https://github.com/durismaros/devtrace.git
cd devtrace

export HELIUS_API_KEY=your_key
dotnet run -c Release -- <DEV_WALLET>
```

The report is written to `data/<DEV_WALLET>/report.md`.

---

## Usage

```
dotnet run -c Release -- [run|report] <DEV_WALLET> [options]
```

| Command | What it does |
|---|---|
| `run` *(default)* | Downloads what is missing, then writes the report |
| `report` | Rebuilds the report from the cache: no API calls, no key needed |

**Common recipes**

```bash
# First look at a big wallet: only the 200 most recent launches
dotnet run -c Release -- <DEV_WALLET> --max-tokens 200

# Rebuild after adding labels, for free
dotnet run -c Release -- report <DEV_WALLET>
```

<details>
<summary><b>All options</b></summary>

<br/>

| Option | Default | Description |
|---|---|---|
| `--key <KEY>` | `$HELIUS_API_KEY` | Helius API key |
| `--max-tokens <N>` | all | Analyse only the N most recent launches |
| `--token-tx <N>` | 300 | Transactions per token, from its creation |
| `--deep <N>` | 3 | Full histories of the N biggest cluster wallets |
| `--max-funding <N>` | 80 | Wallets whose first funder is looked up |
| `--funding-depth <N>` | 2 | Funder-of-funder levels traced |
| `--max-tx <N>` | 150,000 | Cap for a single wallet's history |
| `--tool-max-tx <N>` | 30,000 | Cap for the launcher fee wallet's history |
| `--no-tool-trace` | | Skip the launcher fee wallet trace |
| `--no-offchain` | | Skip off-chain token metadata (socials, descriptions) |
| `--no-identity` | | Skip Helius exchange/entity labels (paid plans) |
| `--labels <FILE>` | `data/labels.csv` | Your own `address,label` lines |
| `--quote-price MINT=X` | | Fallback SOL price for a quote token |
| `--sol-usd <PRICE>` | | Fallback SOL/USD |
| `--rps <N>` | 8 | Max requests per second |
| `--concurrency <N>` | 4 | Parallel downloads |
| `--data <DIR>` | `./data` | Data and cache folder |

</details>

**Cost.** DevTrace uses Helius `getTransactionsForAddress` at 10 credits per 100 transactions. A dev with a few thousand launches typically costs **40,000–120,000 credits**, well within the free plan's 1M a month. The estimate is printed before the expensive part starts. Without that method on your plan, DevTrace falls back to standard RPC (about 1 credit per transaction).

**Labels.** Common exchange hot wallets (Binance, KuCoin, Bybit, Gate, Kraken) and Axiom Rewards are built in. Add more to `data/labels.csv`, one `address,label` per line. Wallets funded by an exchange are not linked to each other.

---

## Output

Everything is written to `data/<DEV_WALLET>/`:

| File | Contents |
|---|---|
| `report.md` | The full report, with tables and a link graph |
| `wallets.csv` | Every buyer: role, score, evidence, timing, PnL, funder and real source |
| `launches.csv` | Every token: metadata, socials, dev buy, dev PnL, peak market cap |
| `trades.csv` | Every buy and sell in the trading windows |
| `graph.dot` | Link graph, rendered with `dot -Tsvg graph.dot -o graph.svg` |

<details>
<summary><b>More CSV tables</b></summary>

<br/>

| File | Contents |
|---|---|
| `funding.csv` | First funder of every examined wallet, its real source and relays skipped |
| `common_control.csv` | Wallet pairs that signed the same transactions |
| `payment_recipients.csv` | Wallets the dev pays around launches: launcher fee or dev-buy routing |
| `transfers.csv` | SOL/USDC transfers of the dev and the deep-scanned cluster wallets |
| `token_moves.csv` | Launch tokens moved between wallets without a sale |
| `launcher_users.csv` | Every wallet that paid the launcher fee wallet, and whether it only sent dust |

</details>

---

## How It Works

Wallets are linked by hard on-chain evidence: **co-signed transactions** (strongest: one party holds both keys), **funding** with one-time relay wallets skipped, **direct transfers**, **buying inside the creation transaction**, or paying a **private launcher's** fee wallet. Linked wallets with a score of at least 3 are then sorted by behaviour:

| Role | Rule |
|---|---|
| **Bundler** | Buys within 1 slot of creation (median) in at least 5% of launches |
| **Support** | In at least 10 tokens; buys after the dev's first sell in at least 60% of them. Absorbs the dev's exit. |
| **Operator** | Any other linked wallet |
| **Likely operator** | Behaviour only, no on-chain link |
| **Recurring bot** | Many launches, no link, usually at a loss |

<details>
<summary><b>Thresholds and safeguards</b></summary>

<br/>

| Rule | Value |
|---|---|
| Hub signer, ignored for co-signatures | Co-signs with more than 20 wallets |
| Relay wallet, skipped in funding | ≤ 6 transactions, passes on ≥ 90% within 15 minutes, up to 3 hops |
| Funding hub, does not link wallets | Funded 8 or more examined wallets, or labelled as an exchange |
| Public platform fee (without a fee-wallet trace) | Paid by more than 15 traders |
| Private launcher | 5 or fewer real launchers, or 95% of launches by the top 5 |
| Dust payer, ignored | Paid less than 0.001 SOL in total |
| Dev-buy routing | Median ≥ 0.5 SOL, inside or within 5 s of the creation tx in ≥ 60% of cases |
| Peak market cap | Trades ≥ 0.05 SOL and ≥ 0.0001% of supply, 5-trade median filter |

</details>

> [!NOTE]
> Each token's trading is analysed for its first `--token-tx` transactions; the dev's own result always comes from its full history. Off-chain coordination is invisible, and a "likely operator" is a lead, not proof. The report is an analysis aid, not legal or financial advice.

---

## Testing

The `test/` folder holds a synthetic dataset with planted bundlers, support wallets, relays, a routing wallet, dust payers and co-signed transactions, plus a local Helius mock. See [`test/README.md`](test/README.md) for how to run it.

<details>
<summary><b>Troubleshooting</b></summary>

<br/>

| Problem | Fix |
|---|---|
| `Missing Helius API key` | Set `HELIUS_API_KEY` or pass `--key`. `report` needs no key. |
| `getTransactionsForAddress is not available` | DevTrace falls back to standard RPC automatically. Lower `--max-tokens` / `--token-tx` to save credits. |
| `Nothing cached for this wallet` | `report` only reads the cache. Run without `report` first. |
| A shared funder looks like an exchange | Add it to `data/labels.csv`, then run `report` again. |
| Anything else | Run with `DEVTRACE_DEBUG=1` for full error details. |

</details>

---

## License

Distributed under the **MIT License**. See [`LICENSE`](LICENSE) for full terms. Release notes are in [`CHANGELOG.md`](CHANGELOG.md).

---

<div align="center">

<br/>

Built by **Maroš Ďuriš** with ❤️ · 2026

<br/>

[Report a Bug](https://github.com/durismaros/devtrace/issues) · [Request a Feature](https://github.com/durismaros/devtrace/issues)

<br/>

</div>
