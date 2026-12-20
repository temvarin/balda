# ADR-0004: Build-Time Russian Dictionary Pipeline and Spouse Override

- **Status:** Accepted
- **Date:** 2026-12-20
- **References:** DDIA 2e ch01 (System of Record vs Derived Data)

## Context

Balda requires validating Russian common nouns (singular nominative, plus standard *pluralia tantum* such as *ножницы*, *очки*, *сани*). Runtime external dictionary APIs add latency, external failure modes, privacy exposure, and potential billing costs. Yet no static dictionary covers every modern word, diminutive, or household term two spouses agree is valid.

## Decision

1. Treat the upstream open-licensed dataset **`Harrix/Russian-Nouns` (MIT License)** as the build-time source, compiled reproducibly by `tools/Balda.DictionaryBuilder` into derived immutable runtime assets embedded in `Balda.Infrastructure`:
   - `ru-nouns.txt.gz` (canonical uppercase Cyrillic, `Ё` normalized to `Е`, deduplicated, ordinal-sorted)
   - `ru-seeds-5.txt` and `ru-seeds-7.txt` (curated everyday 5- and 7-letter Russian nouns verified against `ru-nouns.txt.gz`)
   - `dictionary-manifest.json` (source URL, commit/date, MIT license, counts, SHA-256 digest)
2. Load `ru-nouns.txt.gz` once at startup into an immutable `FrozenSet<string>` (`StringComparer.Ordinal`) for microsecond O(1) lookup, zero runtime cost, and deterministic tests.
3. Canonicalize **`Ё` and `Е` as equivalent** (`Ё → Е`) across input, dictionary lookup, seed words, and duplicate-word checks.
4. Support **Spouse Override («Предложить слово»)**: if a played word is absent from both the built-in dictionary and the shared house dictionary, the game transitions to `AwaitingApproval`. The opponent either rejects (turn returns to proposer) or approves (points awarded, optionally persisting the word in `dictionary/house-words.json` — «Наш словарь» — via CAS retry).

## Consequences

- **Positive:** \$0 runtime validation cost, MIT license cleanliness, instant offline-safe lookup on the server, full provenance & SHA-256 verification, and zero frustrating false rejections thanks to the spouse override.
- **Negative:** Dictionary updates require rerunning `Balda.DictionaryBuilder` and redeploying (~0.5 MB embedded gzip asset).

## Compliance

- `docs/dictionary-provenance.md` documents source, license, filtering rules, and rebuild steps.
- `tests/Balda.Server.Tests` verifies `ru-nouns.txt.gz` SHA-256 matches `dictionary-manifest.json`, checks word count, core noun presence (`БАЛДА`, `КОЛБА`, `ЕЖ`, `НОЖНИЦЫ`), and validates all 5- and 7-letter seed pools.
