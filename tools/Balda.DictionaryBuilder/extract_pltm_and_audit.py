"""Helper script for Balda's Efremova dictionary pipeline.

Modes:
  --mode pltm <mn-candidates.txt> <pltm-out.txt>
      Filters lowercase мн.-only headwords using pymorphy3 (OpenCorpora)
      to retain only genuine pluralia tantum nouns (NOUN + Pltm).

  --mode verify <compiled-words.txt> <report.json>
      Audits the compiled lexicon word list against pymorphy3 POS tags
      and asserts golden include/exclude expectations.
"""

import argparse
import json
import sys
from collections import Counter
from pathlib import Path

import pymorphy3

GOLDEN_INCLUDES = [
    "БАЛДА", "ДОМ", "КОФЕ", "ЕВРО", "ДЕПО", "КИНО", "КАКАДУ", "ДОЛЛАР", "ИЕНА",
    "НОЖНИЦЫ", "САНИ", "ВОРОТА", "ДЕНЬГИ", "ЩИ", "СТОЛОВАЯ", "ВАННАЯ",
    "МОРОЖЕНОЕ", "ЖИВОТНОЕ", "БУДУЩЕЕ", "УЧЕНЫЙ", "ПРОХОЖИЙ",
]

GOLDEN_EXCLUDES = [
    "БЕГАТЬ", "ДОБРЫЙ", "КРАСИВЫЙ", "БЫСТРО", "АВСТРАЛИЙЦЫ", "АВАНСЫ",
    "КРАСНЫЙ", "МОСКВА", "РОССИЯ", "СТОЛЫ",
]

# Classic Russian pluralia tantum nouns that OpenCorpora folds under an archaic/informal singular lemma.
EXPLICIT_PLTM_ALLOWLIST = {
    "ДЕНЬГИ",
}


def normalize_key(word: str) -> str:
    return word.strip().upper().replace("Ё", "Е")


def run_pltm(morph: pymorphy3.MorphAnalyzer, input_path: Path, output_path: Path) -> int:
    candidates = [line.strip() for line in input_path.read_text(encoding="utf-8").splitlines() if line.strip()]
    kept: set[str] = set(EXPLICIT_PLTM_ALLOWLIST)
    rejected_sample: list[str] = []

    for word in candidates:
        parses = morph.parse(word)
        is_pltm = False
        has_different_sg_lemma = False

        for p in parses:
            if not p.is_known:
                continue
            # Ignore proper-name homographs (e.g. "Саня" conflicting with "сани").
            if any(flag in p.tag for flag in ("Name", "Surn", "Patr", "Geox", "Orgn")):
                continue
            if p.tag.POS == "NOUN" and "Pltm" in p.tag:
                is_pltm = True
            elif p.tag.POS == "NOUN" and p.tag.number == "plur" and p.tag.case == "nomn":
                # Regular plural of a singular noun (lemma differs from plural form).
                if normalize_key(p.normal_form) != normalize_key(word):
                    has_different_sg_lemma = True

        if is_pltm and not has_different_sg_lemma:
            kept.add(normalize_key(word))
        elif len(rejected_sample) < 30:
            rejected_sample.append(word)

    output_path.parent.mkdir(parents=True, exist_ok=True)
    output_path.write_text("\n".join(sorted(kept)) + "\n", encoding="utf-8")
    print(f"Pltm filter: kept {len(kept)} of {len(candidates)} мн.-only candidates.")
    print(f"Sample rejected: {', '.join(rejected_sample[:20])}")
    return 0


def run_verify(morph: pymorphy3.MorphAnalyzer, words_path: Path, report_path: Path) -> int:
    words = [line.strip() for line in words_path.read_text(encoding="utf-8").splitlines() if line.strip()]
    word_set = set(words)

    missing_includes = [w for w in GOLDEN_INCLUDES if w not in word_set]
    unexpected_excludes = [w for w in GOLDEN_EXCLUDES if w in word_set]

    pos_counts: Counter[str] = Counter()
    noun_confirmed = 0
    substantivized_adj = 0
    unknown_to_opencorpora = 0
    suspicious_non_noun: list[dict[str, str]] = []

    for w in words:
        parses = morph.parse(w.lower())
        known = [p for p in parses if p.is_known]
        if not known:
            unknown_to_opencorpora += 1
            pos_counts["UNKNOWN"] += 1
            continue

        top = known[0]
        top_pos = top.tag.POS or "NONE"
        pos_counts[top_pos] += 1

        has_noun_parse = any(p.tag.POS == "NOUN" for p in known)
        has_adj_parse = any(p.tag.POS == "ADJF" for p in known)
        if has_noun_parse:
            noun_confirmed += 1
        elif has_adj_parse:
            substantivized_adj += 1
        else:
            if len(suspicious_non_noun) < 40:
                suspicious_non_noun.append({"word": w, "top_pos": top_pos, "tag": str(top.tag)})

    report = {
        "totalWords": len(words),
        "goldenIncludesPassed": len(missing_includes) == 0,
        "missingGoldenIncludes": missing_includes,
        "goldenExcludesPassed": len(unexpected_excludes) == 0,
        "unexpectedGoldenExcludes": unexpected_excludes,
        "nounConfirmedByOpenCorpora": noun_confirmed,
        "substantivizedAdjectives": substantivized_adj,
        "unknownToOpenCorpora": unknown_to_opencorpora,
        "topPosBreakdown": dict(pos_counts.most_common()),
        "suspiciousNonNounSample": suspicious_non_noun,
    }

    report_path.parent.mkdir(parents=True, exist_ok=True)
    report_path.write_text(json.dumps(report, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    print(f"Verified {len(words):,} words:")
    print(f"  Noun-confirmed (OpenCorpora): {noun_confirmed:,}")
    print(f"  Substantivized adj (ADJF):    {substantivized_adj:,}")
    print(f"  Unknown to OpenCorpora:       {unknown_to_opencorpora:,}")
    print(f"  Missing golden includes:      {missing_includes}")
    print(f"  Unexpected golden excludes:   {unexpected_excludes}")
    print(f"  Suspicious non-noun count:    {len(suspicious_non_noun)} (capped at 40)")
    if suspicious_non_noun:
        print(f"  Sample suspicious: {[s['word'] + ':' + s['top_pos'] for s in suspicious_non_noun[:20]]}")

    if missing_includes or unexpected_excludes:
        return 1
    return 0


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--mode", choices=["pltm", "verify"], required=True)
    parser.add_argument("input_path", type=Path)
    parser.add_argument("output_path", type=Path)
    args = parser.parse_args()

    morph = pymorphy3.MorphAnalyzer()
    if args.mode == "pltm":
        return run_pltm(morph, args.input_path, args.output_path)
    return run_verify(morph, args.input_path, args.output_path)


if __name__ == "__main__":
    sys.exit(main())
