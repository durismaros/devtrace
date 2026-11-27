# Changelog

All notable changes to DevTrace are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## 1.1.0 — 2026-11-28

Accuracy release: proof of common control, relay-aware funding and a reconciled view of who profits.

### Added

- Common-control detection from co-signed transactions, ignoring hub signers such as relayers.
- Funding sources that skip one-time relay wallets, up to 3 hops.
- Bundler, support and operator roles for linked wallets.
- Classification of payments around launches into launcher fees and dev-buy routing.
- Detection of launcher fees flowing back to the dev.
- Balance check that reconciles the dev's result with its current balance.
- Support-wallet loss estimate, compared with the refills they receive.
- Per-account reading of X links: the dev's own account or sniped posts.
- Built-in labels for common exchange hot wallets and Axiom Rewards.
- `common_control.csv` and `payment_recipients.csv`, plus new columns in `funding.csv` and `wallets.csv`.
- Synthetic dataset and Helius mock for offline and online testing.

### Changed

- Code reorganized into `Model/`, `Collect/`, `Analysis/` and `Report/`, with one file per report section.
- Group results distinguish complete from incomplete trading windows and separate sells without visible backing.

### Fixed

- Peak market cap could be set by a single mispriced trade. A minimum trade size and a median filter now apply.
- Missing block times showed as 1970 instead of "unknown".
- Dust payers could make a private launcher look commercial.
- Dev buys paid through a routing wallet were not counted as a cost.

---

## 1.0.0 — 2026-11-26

Initial release.

### Added

- Full-history download of a dev wallet through Helius `getTransactionsForAddress`, with automatic fallback to standard RPC.
- Detection of every token the dev created, with pump.fun `create` / `create_v2` decoding.
- Trading windows for each token, valued in SOL for any router or quote token.
- Operator, likely-operator and recurring-bot classification, with the evidence for each wallet.
- First-funder tracing, funder-of-funder chains and launcher fee-wallet tracing.
- Token metadata from DAS and off-chain JSON, including X post-to-launch delay.
- Markdown report in ten sections, CSV exports and a Graphviz link graph.
- Local, resumable cache shared between investigations, and an offline `report` command.
- Custom address labels through `labels.csv`.
