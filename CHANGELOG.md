# Changelog

All notable changes to DevTrace are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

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
