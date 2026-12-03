"""Compare the recognizer's own tokenizer with the reference tokenizer.json.

The C# side writes a dump via:

    dotnet run --project Agitprop.NerBenchmark -- tokenize \
        --text <text file> --output <dump.json> --model-directory <model-dir>

This script re-tokenizes the same words with the reference library and reports
every mismatch, plus the offset mapping needed for entity spans.

Requires: pip install tokenizers
"""

import argparse
import json
import sys
from pathlib import Path

from tokenizers import Tokenizer


def load_dump(path: Path) -> dict:
    with path.open(encoding="utf-8") as handle:
        return json.load(handle)


def compare(reference: Tokenizer, dump: dict) -> dict:
    words = dump["words"]
    mismatches = []

    for word in words:
        encoding = reference.encode(word["text"], add_special_tokens=False)
        expected = list(encoding.ids)
        actual = list(word["pieceIds"])
        if expected != actual:
            mismatches.append(
                {
                    "text": word["text"],
                    "start": word["start"],
                    "end": word["end"],
                    "ours": actual,
                    "reference": expected,
                    "referencePieces": encoding.tokens,
                }
            )

    return {
        "words": len(words),
        "oursPieces": sum(len(word["pieceIds"]) for word in words),
        "referencePieces": sum(
            len(reference.encode(word["text"], add_special_tokens=False).ids) for word in words
        ),
        "mismatches": mismatches,
    }


def compare_offsets(reference: Tokenizer, dump: dict) -> dict:
    """The reference reports character offsets per piece; our offsets are per word."""
    text = dump["text"]
    encoding = reference.encode(text, add_special_tokens=False)
    reference_ids = list(encoding.ids)
    ours_ids = []
    for word in dump["words"]:
        ours_ids.extend(word["pieceIds"])

    return {
        "textLength": len(text),
        "oursPieces": len(ours_ids),
        "referencePieces": len(reference_ids),
        "sameIdSequence": ours_ids == reference_ids,
        "firstDivergence": next(
            (index for index, (a, b) in enumerate(zip(ours_ids, reference_ids)) if a != b),
            None,
        )
        if ours_ids != reference_ids
        else None,
    }


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("--dump", required=True, type=Path, help="JSON produced by `tokenize`.")
    parser.add_argument("--tokenizer-json", required=True, type=Path, help="Reference tokenizer.json.")
    parser.add_argument("--output", type=Path, help="Optional JSON report path.")
    parser.add_argument("--show", type=int, default=20, help="Mismatches to print.")
    args = parser.parse_args()

    reference = Tokenizer.from_file(str(args.tokenizer_json))
    dump = load_dump(args.dump)

    per_word = compare(reference, dump)
    full_text = compare_offsets(reference, dump)
    report = {"perWord": per_word, "fullText": full_text}

    print(f"words: {per_word['words']}")
    print(f"pieces ours/reference: {per_word['oursPieces']}/{per_word['referencePieces']}")
    print(f"word-level mismatches: {len(per_word['mismatches'])}")
    print(f"full-text identical id sequence: {full_text['sameIdSequence']}")
    if not full_text["sameIdSequence"]:
        print(f"first divergent piece index: {full_text['firstDivergence']}")

    for mismatch in per_word["mismatches"][: args.show]:
        print(
            f"  {mismatch['text']!r} ({mismatch['start']}-{mismatch['end']}): "
            f"ours={mismatch['ours']} reference={mismatch['reference']} "
            f"pieces={mismatch['referencePieces']}"
        )

    if args.output:
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding="utf-8")
        print(f"report: {args.output}")

    return 0 if not per_word["mismatches"] else 1


if __name__ == "__main__":
    sys.exit(main())
