# Changelog

All notable changes to DevTrace are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## 1.2.0 — 2026-11-28

Quality and safety release: a tested, CI-checked codebase, a machine-readable summary, and hardening against untrusted token data.

### Added

- `summary.json` output with the headline results: launches, cluster wallets by role, economics, launcher verdict and Helius usage.
- `--out <DIR>` option to choose the output folder.
- `--version` flag and `--option=value` syntax for all options.
- Unit test suite (xUnit) covering decoding, pricing, classification inputs, options, caching and formatting.
- End-to-end test script covering offline reports, `getTransactionsForAddress` and the standard-RPC fallback against a local Helius mock.
- GitHub Actions CI running the build, unit tests and end-to-end tests.
- [Methodology](docs/methodology.md) document with every rule and threshold.

### Changed

- Project layout reorganized into `src/`, `tests/` and `docs/`, with a solution file and shared build settings.
- Command-line errors now name the problem (unknown option, missing or out-of-range value, invalid address) and exit with code `2`. `--help` exits with `0`.
- Wallet addresses are validated as real Solana public keys, not by length.
- `labels.csv` accepts `#` comments and a header row and reports malformed lines. A missing `--labels` file is reported.
- HTTP 429 responses honour the `Retry-After` header.
- README rewritten and shortened. Details moved to the methodology document.

### Fixed

- An offline run could take a wallet's first funder from the newest part of a capped history and cache that wrong answer for later runs.
- Launcher fees deposited to an exchange, which the dev later withdrew from, were reported as fees returning to the dev.
- An interrupted run could leave a half-written cache file that broke every later run. Cache files are now written atomically, and an unreadable one is rebuilt.
- Identity labels already paid for were discarded when the Wallet Identity API failed partway through.
- `HELIUS_RPC_URL` values with their own query string or API key produced an invalid URL.
- The "First transactions" timeline did not order transactions within the same slot.

### Security

- Token names and descriptions are escaped in the report, so they cannot inject Markdown or HTML.
- CSV cells that would start a spreadsheet formula are defused.
- Off-chain metadata is fetched only from public hosts: loopback and private-network addresses are refused, including through redirects and DNS. Responses are capped at 1 MB.
- The API key is URL-encoded in requests.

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
