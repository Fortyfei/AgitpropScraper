# NER evaluation corpus and baseline

The named-entity pipeline is qualified on an annotated Hungarian news corpus, not
on unlabeled article text. This page defines the corpus, the annotation rules,
the authoring workflow, and the first measured baseline.

## Where the corpus lives

The corpus is a versioned data asset and is **not** stored in this repository:
article text is third-party content, and annotation rights do not follow the
source code license. Operators keep it in a separate, access-controlled location
and pass its path to the benchmark tool.

The corpus file carries its own version (`corpusVersion`) and, in every report,
its SHA-256. A report is only comparable with another report when the corpus
hash, the split, the model directory and the tool version match.

## Corpus format (`agitprop.ner-corpus/1`)

```json
{
  "schema": "agitprop.ner-corpus/1",
  "corpusVersion": "ner-corpus-v1",
  "createdOn": "2026-12-03",
  "articles": [
    {
      "id": "telex-2",
      "source": "telex",
      "split": "test",
      "url": "https://…",
      "publishedAt": "2025-01-30T15:21:36+00:00",
      "text": "Tucker Carlson szerint …",
      "entities": [
        { "start": 0, "end": 14, "type": "PER" }
      ]
    }
  ]
}
```

Validation rejects unknown types, out-of-range or whitespace-padded spans,
overlapping annotations, duplicate article ids and unknown splits. `dev` and
`test` articles must be disjoint; near-duplicate articles (for example a
truncated and a full extraction of the same story) belong to one split only.

## Annotation rules

Applied to every corpus version. A rule is documented here once it changes how a
span is scored.

1. Annotations are exact character spans of the surface form in the text,
   including Hungarian inflection (`Magyarországon`, `Putyinnal`, `ENSZ-nek`).
2. `PER` — persons. Honorifics and titles stay outside the span (`dr. Kovács
   Béla` → `Kovács Béla`); role nouns alone are not entities (`frakcióvezető`).
   Plural/family references keep only the name (`Bidenék` → `Biden`).
3. `LOC` — countries, settlements, regions, streets, geographic features.
   A country stays `LOC` even when it acts politically, and a city used as a
   metonym (`Brüsszel`) stays `LOC`.
4. `ORG` — parties, companies, institutions, universities, media outlets,
   armed forces and named administrative bodies (`TISZA-kormány`,
   `Trump-kormányzat`).
5. `MISC` — named works, shows, events, awards, documents (`X-Faktor`,
   `budapesti memorandum`, `Kenneth Fire`), and named projects (`mini-Dubaj`).
   Geopolitical blocs (`EU`, `NATO`, `ENSZ`) are `ORG`.
6. Not annotated: bare titles, demonyms and adjectives (`magyar`, `budapesti`,
   `ukrán`), generic common nouns (`kormány`, `egyetem`, `katasztrófavédelem`
   in lowercase), numbers, prices, dates, slogans and quoted phrases, URLs and
   social-media handles, and photo/caption credit boilerplate
   (`Borítókép`, `Fotó:`, `Getty Images`, photographer names).
7. Lowercase one-word institution mentions are not entities; capitalized
   institutional references (`Ügyészség`, `Közgyűlés`) are `ORG`.
8. When one text repeats a name, every occurrence is annotated. The public
   `NamedEntityCollection` still de-duplicates; the measurement compares the raw
   occurrences before de-duplication.

The rule set deliberately excludes photo credits. The model detects them, so
they appear as false positives, which is the intended measurement of pipeline
noise rather than a corpus defect.

## Authoring workflow

The benchmark tool supports the full loop. Article text is extracted from the
offline parser fixtures, so authoring never needs network access.

```bash
# 1. Build an unannotated skeleton from the offline parser fixtures
dotnet run --project Agitprop.NerBenchmark -- extract \
  --fixtures Agitprop.Sinks.Newsfeed_Test/TestData \
  --output <corpus-dir>/corpus-raw.json \
  --corpus-version ner-corpus-v1

# 2. Machine pre-annotation as reviewable markup (one file per article)
dotnet run --project Agitprop.NerBenchmark -- preannotate \
  --corpus <corpus-dir>/corpus-raw.json \
  --markup <corpus-dir>/markup \
  --model-directory <model-dir>

# 3. A human corrects the [[surface|TYPE]] spans; the article text must not change.

# 4. Assemble the annotated corpus with the dev/test assignment
dotnet run --project Agitprop.NerBenchmark -- annotate \
  --corpus <corpus-dir>/corpus-raw.json \
  --markup <corpus-dir>/markup \
  --splits <corpus-dir>/splits.json \
  --output <corpus-dir>/corpus.json
```

`splits.json` maps split names to article ids:

```json
{ "dev": ["blikk-1"], "test": ["index-2"] }
```

`annotate` fails when a markup file is missing, when the split assignment is
incomplete, or when stripping the markup markers does not reproduce the source
text byte for byte.

## Evaluating

```bash
dotnet run --project Agitprop.NerBenchmark -- evaluate \
  --corpus <corpus-dir>/corpus.json \
  --split test \
  --model-directory <model-dir> \
  --output <report-dir> \
  --name baseline
```

The tool writes `ner-<name>-<split>.json` and `.md`. Scoring is exact
`(start, end, type)` matching. Each non-matching span is classified once:

| Category | Meaning |
|---|---|
| `Type` | Identical boundary, different type (one FP and one FN). |
| `Boundary` | Same type, overlapping span, different boundary. |
| `Missed` | Annotated entity without a prediction. |
| `Spurious` | Prediction without an annotation. |

Groups with fewer than 20 gold spans are reported with a warning; their
precision/recall are indicative only.

## Baseline: `ner-corpus-v1`

Corpus: 14 articles, 444 annotated entities, all from offline parser fixtures.
`dev` has 8 articles (186 entities, 8 sources), `test` has 6 articles
(258 entities, 6 sources). The corpus version excludes two fixture pairs that
duplicate a story and one text with ambiguous stage names.

Model: `foltin/nerkor-hubert-hungarian-onnx` at revision
`ca25da5ba270fa7f626d2291fc9bdae452d9ef64`, `model.onnx` SHA-256
`3c8c8dd3f2d53fd7e39e331b14aeacac3fbc32f65956781c9be77662bca06b0a`, 512-token
windows with 64-token overlap.

`dev` (used for authoring and later tuning):

| Group | Gold | Predicted | TP | FP | FN | Precision | Recall | F1 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| all | 186 | 194 | 152 | 42 | 34 | 0.784 | 0.817 | 0.800 |
| PER | 81 | 87 | 72 | 15 | 9 | 0.828 | 0.889 | 0.857 |
| LOC | 49 | 38 | 34 | 4 | 15 | 0.895 | 0.694 | 0.782 |
| ORG | 45 | 55 | 37 | 18 | 8 | 0.673 | 0.822 | 0.740 |
| MISC | 11 | 14 | 9 | 5 | 2 | 0.643 | 0.818 | 0.720 |

`test` (frozen; not used for tuning):

| Group | Gold | Predicted | TP | FP | FN | Precision | Recall | F1 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| all | 258 | 269 | 181 | 88 | 77 | 0.673 | 0.702 | 0.687 |
| PER | 77 | 82 | 70 | 12 | 7 | 0.854 | 0.909 | 0.881 |
| LOC | 94 | 43 | 39 | 4 | 55 | 0.907 | 0.415 | 0.569 |
| ORG | 78 | 133 | 67 | 66 | 11 | 0.504 | 0.859 | 0.635 |
| MISC | 9 | 11 | 5 | 6 | 4 | 0.455 | 0.556 | 0.500 |

Error categories on `test`: 59 `Type`, 10 `Boundary`, 8 `Missed`, 19 `Spurious`
(each `Type` or `Boundary` error contributes one false positive and one false
negative).

### What the baseline says

- Person recognition is the strongest category. Country and bloc names are
  recognised reliably but overwhelmingly typed as `ORG`; most LOC recall loss is
  this systematic type drift, not a missed detection.
- Boundaries break on compounds and merged tokens (`Chatham House` → `House`,
  `Darázs Lénárd` → `Lénárd`, `Észak-Koreával` → `Észak` + `-`), consistent with
  the tokenizer/window question tracked separately.
- Photo-credit boilerplate and stage names produce the bulk of `Spurious`
  predictions, which the corpus deliberately leaves unannotated.
- These numbers are a starting point, not a release gate. Quality thresholds are
  set after the model/tokenizer and entity-resolution measurements.

## Limitations

- Annotations were produced by correcting machine pre-annotations, so recall is
  bounded by the annotator's review, not by a blind double annotation. A second
  independent annotator and inter-annotator agreement are future work.
- Sample sizes are small (6–8 articles per split), and most sources contribute a
  single article. Per-source metrics are indicative only, as the reports warn.
- `MISC` is under-represented, which the reports also flag.
- The corpus follows the current offline fixtures; scraping changes can require a
  new corpus version rather than editing an existing one.
