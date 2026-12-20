# Russian Dictionary Provenance

The embedded runtime dictionary (`src/Balda.Infrastructure/Dictionary/Data/ru-nouns.txt.gz`) is a derived artifact generated reproducibly by `tools/Balda.DictionaryBuilder` (DDIA 2e ch01 — *System of Record vs. Derived Data*).

## Upstream Source

- **Repository:** [Harrix/Russian-Nouns](https://github.com/Harrix/Russian-Nouns) (derived primarily from T. F. Efremova's explanatory dictionary)
- **License:** MIT License (`Copyright © 2018-present Sergienko Anton`)
- **Pinned Commit:** `6f0ae9f0619cf0401c6935b7cbba1165bf4c7f19`
- **Source File:** `https://raw.githubusercontent.com/Harrix/Russian-Nouns/6f0ae9f0619cf0401c6935b7cbba1165bf4c7f19/dist/russian_nouns.txt`

## Filtering & Normalization Rules

1. Trim leading/trailing whitespace.
2. Keep only pure Russian Cyrillic words matching `[А-ЯЁа-яё]+` with length between `2` and `25` characters (skips hyphenated entries, multi-word phrases, abbreviations with punctuation, digits, or non-Cyrillic characters).
3. Canonicalize `ё` / `Ё` → `Е` and uppercase every letter (`А`–`Я`).
4. Deduplicate and sort with `StringComparer.Ordinal`.
5. Validate every curated seed word in `SeedCatalog.cs` (`ru-seeds-5.txt` and `ru-seeds-7.txt`) for exact length and membership in the compiled dictionary; fail the build if any seed is invalid.

## Current Build Output

Recorded in `src/Balda.Infrastructure/Dictionary/Data/dictionary-manifest.json` and verified by `tests/Balda.Server.Tests`:

- **Raw lines:** `51,301`
- **Skipped:** `391`
- **Compiled canonical nouns:** `50,851`
- **GZip size:** `192,051` bytes
- **5-letter seeds:** `345`
- **7-letter seeds:** `184`
- **SHA-256 (`ru-nouns.txt.gz`):** `3f06f85caa3da6e5e2338cc05dd067de53b4f83a168abfe881063cb1c5ef45b8`

## Rebuilding

```bash
curl -fsSL \
  https://raw.githubusercontent.com/Harrix/Russian-Nouns/6f0ae9f0619cf0401c6935b7cbba1165bf4c7f19/dist/russian_nouns.txt \
  -o /tmp/russian_nouns.txt

dotnet run --project tools/Balda.DictionaryBuilder -- \
  /tmp/russian_nouns.txt \
  src/Balda.Infrastructure/Dictionary/Data
```
