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

[**Overview**](#overview) · [**Features**](#features) · [**Quick Start**](#quick-start) · [**Usage**](#usage) · [**Output**](#output) · [**How It Works**](#how-it-works) · [**License**](#license)

<br/>

</div>

---

## Overview

Give **DevTrace** a wallet that creates tokens (a "dev"). It downloads the dev's history, every token it launched, the first trades of each token and the funders of the wallets involved. Then it writes a report on how the operation works, who is behind it, and who loses money to it.

| Question | Answered by |
|---|---|
| How did it start? | Funding chain, first transactions, weekly ramp-up |
| How does it launch? | Cadence, hours, dev-buy tiers, transaction fingerprint |
| How are tokens chosen? | Names, X posts, post-to-launch delay, re-used images |
| What happens to the tokens? | Peak market cap, buyers, lifetime, migrations |
| Who buys? | Operator wallets with evidence, outside sniper bots |
| How are the wallets linked? | Funders, shared funders, transfers, money flows |
| Whose launcher is it? | Fee-wallet trace and the other wallets using it |
| Who profits? | Dev result, operator and outsider results |

> **Every claim comes with its evidence.** Each wallet's role lists the on-chain links behind it, so the report can be checked transaction by transaction.

---

## Features

- **Launch detection.** Finds every token the dev created. pump.fun `create` and `create_v2` instructions are decoded for name, ticker and metadata.
- **Operator cluster.** Links wallets to the dev through co-signed launches, funding and transfers, and separates them from outside sniper bots.
- **Launcher tracing.** Finds the launcher tool's fee wallet and every other wallet that launches with it.
- **Router-independent trades.** Trades are read from balance changes, so they work for Axiom, Photon, Jupiter or direct buys, and for non-SOL quote tokens.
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
| `report` | Rebuilds the report from the cache: no API calls |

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
| `--deep <N>` | 3 | Full histories of the N biggest operator wallets |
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

**Labels.** Exchange names that Helius doesn't know can go in `data/labels.csv`, one `address,label` per line. Wallets funded by a labelled exchange are not linked to each other.

---

## Output

Everything is written to `data/<DEV_WALLET>/`:

| File | Contents |
|---|---|
| `report.md` | The full report, with tables and a link graph |
| `wallets.csv` | Every buyer: role, score, evidence, timing, PnL, funder |
| `launches.csv` | Every token: metadata, socials, dev buy, dev PnL, peak market cap |
| `trades.csv` | Every buy and sell in the trading windows |
| `graph.dot` | Link graph, rendered with `dot -Tsvg graph.dot -o graph.svg` |

<details>
<summary><b>More CSV tables</b></summary>

<br/>

| File | Contents |
|---|---|
| `funding.csv` | First funder of every examined wallet |
| `transfers.csv` | SOL/USDC transfers of the dev and the deep-scanned operator wallets |
| `token_moves.csv` | Launch tokens moved between wallets without a sale |
| `launcher_users.csv` | Every wallet that paid the launcher fee wallet, and how many tokens it launched |

</details>

---

## How It Works

| Role | Rule |
|---|---|
| **Operator** | An on-chain link to the dev or another operator (co-signed launch, buying inside the creation transaction, paying a private launcher's fee wallet, funding, a shared non-exchange funder, direct transfers) and a score of at least 3. |
| **Likely operator** | Behaviour only: buys within about 2 slots of creation in many launches, fixed size, sells with the dev, profitable. |
| **Recurring bot** | Buys many launches with no link, usually at a loss. |

**Guards against false links.** A launcher fee paid by more than 15 different buyers is treated as a public platform fee. A funder of 8 or more examined wallets, or one labelled as an exchange, does not link wallets.

**Post-to-launch delay.** X post IDs contain their creation time, so the delay between a linked post and the launch is exact.

> [!NOTE]
> Each token's trading is analysed for its first `--token-tx` transactions; the dev's own result always comes from its full history. Off-chain coordination is invisible, and a "likely operator" is a lead, not proof. The report is an analysis aid, not legal or financial advice.

<details>
<summary><b>Troubleshooting</b></summary>

<br/>

| Problem | Fix |
|---|---|
| `Missing Helius API key` | Set `HELIUS_API_KEY` or pass `--key`. |
| `getTransactionsForAddress is not available` | DevTrace falls back to standard RPC automatically. Lower `--max-tokens` / `--token-tx` to save credits. |
| `Nothing cached for this wallet` | `report` only reads the cache. Run without `report` first. |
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
