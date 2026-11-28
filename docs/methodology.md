# Methodology

How DevTrace turns raw transactions into launches, trades, links, roles and economics. All thresholds below are constants in the source and are listed here so the results can be checked.

## Launches

Any transaction signed by the dev that initializes a new token mint. pump.fun `create` / `create_v2` instructions are decoded directly for name, ticker and metadata URI. Other launchpads are recognized by the program that created the mint.

## Trades

Trades are computed from each wallet's real balance changes, so they work for any router (Axiom, Photon, Jupiter, direct). Tokens quoted in something other than SOL (such as PUMP) are valued in SOL using swaps observed in the data, with today's price as a fallback.

## Dev buy and routing

| Payment pattern | Classified as |
|---|---|
| Small (median ≤ 0.1 SOL), recurring inside creation transactions | Launcher fee (rotating vanity fee addresses each count) |
| Large (median ≥ 0.5 SOL), inside the creation tx or within 5 s of it, in ≥ 60% of cases | Dev-buy routing: added to the dev buy and the dev's costs |

## Peak market cap

Only trades of at least 0.05 SOL and 0.0001% of supply count. The price series then goes through a 5-trade median filter, so one or two mispriced trades cannot set the peak.

## Unbacked sells

Each wallet's balance of each token is replayed through its buys and transfers. Sells beyond that balance (creator allocations on some launchpads, tokens received through a program) are reported separately and can be excluded from group results.

## Links (hard evidence)

| Evidence | Rule |
|---|---|
| **Co-signature** (strongest) | Two wallets signed the same transaction, so one party holds both keys. Signers that co-sign with more than 20 wallets (relayers, bot fee payers) are ignored. |
| **Funding** | First funded by a cluster wallet, funded a cluster wallet, or the same non-exchange money source. One-time relay wallets (≤ 6 transactions, passed on ≥ 90% within 15 minutes) are skipped, up to 3 hops. |
| **Transfers** | Direct SOL/USDC transfers or launch-token transfers with a cluster wallet. |
| **Creation tx** | Buying inside the dev's creation transaction. |
| **Private launcher** | Paying the fee wallet of a private launcher tool. |

### Guards against false links

- Without a fee-wallet trace, a launcher fee paid by more than 15 traders is treated as a public platform fee.
- A source that funded 8 or more examined wallets, or that is labelled as an exchange, does not link wallets.

## Roles

Linked wallets need a score of at least 3.

| Role | Rule |
|---|---|
| **Bundler** | Linked; buys within 1 slot of creation (median) in at least 5% of launches. |
| **Support** | Linked; in at least 10 tokens, and in at least 60% of tokens shared with the dev its first buy comes after the dev's first sell. Absorbs the dev's exit and usually loses money. |
| **Operator** | Any other linked wallet. |
| **Likely operator** | Behaviour only (fast, fixed-size, profitable buys in many launches), no on-chain link. |
| **Recurring bot** | Many launches, no link, usually at a loss: outside sniper or copy bots. |

## Launcher tool

The fee wallet's full history lists every wallet that used the tool. Payers that only sent dust (< 0.001 SOL) are spam and ignored. With 5 or fewer real launchers, or 95% of launches made by the top 5, it is a **private tool**. Fee money sent back to the dev, directly or through one non-exchange wallet, is reported as proof of ownership.

## Economics

- **Dev result.** From the dev's full history (all launches, routed buys included), plus creator fees and rewards.
- **Balance check.** Solves *current balance = transfers in + rewards + creator fees − transfers out + trading result* for the trading result, as an independent check.
- **Group results.** Dev, bundlers, support, other operators and outsiders, for complete token windows and for all windows.
- **Support losses.** The loss rate measured on complete windows is applied to all support buys and compared with the refills support wallets received.

## X accounts

Post IDs contain their creation time, so the post-to-launch delay is exact. Per account:

- Launches within 1 s of the post in at least half the cases mean the dev runs the account.
- A median delay of 3–120 s means other people's fresh posts are turned into tokens.

## Labels

Common exchange hot wallets (Binance 2, KuCoin, Bybit Wallet 10, Gate, Kraken) and Axiom Rewards are built in. Add more in `data/labels.csv`, one `address,label` per line. Blank lines, `#` comments and a header row are ignored.

- Labels containing an exchange name (Binance, Bybit, Kraken, OKX, Coinbase…) are treated as exchanges, so wallets funded by them are **not** considered linked.
- Labels containing "reward" or "cashback" are counted as platform rewards in the dev's economics.

## Cost

Helius `getTransactionsForAddress` costs **10 credits per 100 transactions**. The free plan has 1M credits a month.

| Part | Typical credits |
|---|---|
| Dev history (26,000 transactions) | ~2,700 |
| 3,184 tokens × up to 300 transactions | ~35,000–100,000 (dead tokens have few transactions) |
| First funders (80 wallets) | ~800 |
| 3 cluster histories | ~1,000–10,000 |
| Current balance of the dev | 1 |
| Launcher fee wallet | up to ~3,000 |
| Token metadata (DAS) | ~40 |

The exact estimate is printed after the dev history is downloaded, and the total at the end of every run.

Without `getTransactionsForAddress` on your plan, the tool falls back to standard RPC (`getSignaturesForAddress` + `getTransaction`). That costs about 1 credit per transaction and is slower, so use `--max-tokens 500` or `--token-tx 150`. Exchange labels (Wallet Identity API) need a paid plan; on the free plan that step is skipped.

## Limits

- Each token's trading is analysed for its first `--token-tx` transactions. The dev's own PnL always comes from its full history.
- Historical values of non-SOL quote tokens use observed swaps when available, otherwise today's price.
- In fallback RPC mode the order of transactions within the same slot is not known.
- The balance check needs a complete dev history; tokens and stablecoins still held show up as part of the gap.
- Off-chain coordination (Telegram groups, tool settings, paid promotions) is invisible on-chain. "Likely operator" is a lead, not proof.
