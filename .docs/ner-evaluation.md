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

## Public benchmark: NYTK-NerKor

The importer reads the official [NYTK-NerKor repository](https://github.com/nytud/NYTK-NerKor)
from the pinned revision `7c9c5b5f1f3ec7f94e724e0b92f3afa8eb262d00` (CC BY-SA 4.0).
It supports the official `test` and `devel` splits (`devel` is reported as benchmark `dev`).
The corpus is licensed CC BY-SA 4.0 and requires attribution to Simon and Vádász (2021),
“Introducing NYTK-NerKor, A Gold Standard Hungarian Named Entity Annotated Corpus”,
[doi:10.1007/978-3-030-83527-9_19](https://doi.org/10.1007/978-3-030-83527-9_19).
The source files are CoNLL-U Plus, and the importer locates `FORM` and `CONLL:NER` from
`# global.columns` rather than assuming fixed column positions. IOB2 `B-`/`I-` tags become exact
character spans; malformed rows, unsupported labels, or invalid IOB2 transitions fail the import.

```bash
git clone https://github.com/nytud/NYTK-NerKor <external-dir>/NYTK-NerKor
git -C <external-dir>/NYTK-NerKor checkout 7c9c5b5f1f3ec7f94e724e0b92f3afa8eb262d00

dotnet run --project Agitprop.NerBenchmark -- import-nerkor \
  --repository-root <external-dir>/NYTK-NerKor --split test \
  --output <external-dir>/nytk-nerkor-test.json

dotnet run --project Agitprop.NerBenchmark -- evaluate \
  --corpus <external-dir>/nytk-nerkor-test.json --split test \
  --output <external-dir>/ner-reports --name nytk-nerkor
```

The JSON and Markdown evaluation reports record the corpus version and hash, source URL, pinned
source revision, upstream split, license, aggregate source SHA-256, model source and revision
(from an explicit model manifest, or by pinned-model checksum identification), and model SHA-256.
The aggregate source digest is computed in sorted relative-path order over each path, a NUL byte,
the exact file bytes, and a NUL byte. The corpus JSON and reports may contain licensed article text;
keep them outside this repository and do not commit them.

CoNLL-U Plus stores tokens but not original inter-token whitespace. The importer therefore
reconstructs text deterministically by joining tokens with spaces, attaching common closing
punctuation, and respecting `Hyph:Hyph` token markers; entity offsets are exact in that text. This
limitation must be kept in mind when interpreting or comparing model scores against benchmarks with
original raw text.

## Public benchmark: Szeged business NER

The official [Hungarian Named Entity Corpora page](https://rgai.inf.u-szeged.hu/node/130) provides
[`business_NER.zip`](https://rgai.inf.u-szeged.hu/sites/rgai.inf.u-szeged.hu/files/business_NER.zip),
release 1.0. The verified archive SHA-256 is
`eefbbb1835a8a1850592492b9bb3650295ffef96e9f6e9f942b60b35535e4039`; it contains
`hun_ner_corpus.txt`, `readme.txt`, `License.txt`, and `Authors.txt`. The corpus text SHA-256 is
`52c59f53cdce686d02075965786ea638d9a1c06e256e156f2777013015a3397c`; the license SHA-256 is
`a332c9239e223c1fb615796489febd6ac7d0699cf4cd9a262b354d022dca4d22`. The importer reads a local
ZIP and records all three hashes. The source text is Windows-1250; rows have exactly two
tab-separated fields (token and tag), with blank lines separating sentences.

The labels use IOB1 conventions: `I-X` can start an entity, continue one of the same type, or begin
a different type after closing the prior span. `B-X` marks a new adjacent same-type entity. The
importer preserves that distinction and rejects malformed rows and unsupported labels. Since the
source does not preserve original whitespace or article boundaries, it reconstructs text and exact
offsets deterministically; the resulting corpus is a single aggregate business-newswire document.

The bundled `License.txt` is the University of Szeged Hungarian Named Entity Corpus License 1.0
(Copyright 2006). It permits use, copying, modification and distribution subject to preserving the
copyright notice, complete disclaimer, and the citation to Szarvas, Farkas, Felfoldi, Kocsor and
Csirik, "Highly accurate Named Entity corpus for Hungarian" (LREC 2006). The license explicitly
makes no warranty that use will not infringe third-party rights. The source README identifies the
texts as short MTIEco (Magyar Tavirati Iroda Rt.) business-news articles from 2002; this historical
business domain is not representative of modern or general-domain Hungarian; MISC labels are
limited to proper nouns. The release README reports 10,533 ORG phrases, but the archive's IOB1 tags
produce 10,529 ORG spans. The four unmarked boundaries cannot be inferred safely, so this known
annotation/count discrepancy is retained as a limitation rather than guessed around. The full license text
is retained in imported-corpus provenance and JSON/Markdown reports. Keep the downloaded archive,
imported corpus and reports outside this repository; never commit the article text.

```bash
curl -L \
  https://rgai.inf.u-szeged.hu/sites/rgai.inf.u-szeged.hu/files/business_NER.zip \
  -o <external-dir>/business_NER.zip

dotnet run --project Agitprop.NerBenchmark -- import-szeged \
  --archive <external-dir>/business_NER.zip \
  --output <external-dir>/szeged-business.json

dotnet run --project Agitprop.NerBenchmark -- evaluate \
  --corpus <external-dir>/szeged-business.json --split unassigned \
  --output <external-dir>/ner-reports --name szeged-business
```

Szeged results remain separate from NYTK-NerKor results; do not merge their metrics.

## Evaluating

```bash
dotnet run --project Agitprop.NerBenchmark -- evaluate \
  --corpus <corpus-dir>/corpus.json \
  --split test \
  --model-directory <model-dir> \
  --output <report-dir> \
  --name baseline
```

`--max-tokens` and `--overlap` override the window for an experiment; the report
records the effective window and the inference duration.

The default remains the pinned production model. To evaluate a local candidate, pass
both `--manifest` and an explicit `--model-directory`; manifest mode never downloads
assets. The manifest must provide a nonempty source and revision plus SHA-256 values
for all three local assets:

```json
{
  "source": "https://huggingface.co/daraboscs/nerkor-hubert-hungarian-onnx-int8",
  "revision": "d6feedb9680dcae7fc661b755ad2210054fecadf",
  "assets": {
    "model.onnx": "1b92282718489d4645b7445cb076358d41a1955f0347b2bd9a0fdf73385761e5",
    "tokenizer.json": "<SHA-256 of the candidate tokenizer.json>",
    "config.json": "<SHA-256 of the candidate config.json>"
  }
}
```

Replace the two tokenizer/config placeholders with the hashes of the local candidate files
(for example, `Get-FileHash <path> -Algorithm SHA256` in PowerShell).
Save this as `<candidate-dir>/manifest.json`, place the corresponding assets in
`<candidate-dir>/model/`, then invoke evaluation explicitly:

```bash
dotnet run --project Agitprop.NerBenchmark -- evaluate \
  --corpus <corpus-dir>/corpus.json --split test \
  --model-directory <candidate-dir>/model \
  --manifest <candidate-dir>/manifest.json \
  --output <report-dir> --name candidate
```

Every asset must already exist locally and match its manifest hash; missing or invalid
hashes and mismatched files fail before inference. Reports preserve the manifest source
and revision. This opt-in benchmark mode does not change production model provisioning.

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

## Tokenizer and window verification

Measurement is only meaningful if the recognizer sees the same tokens as the model's
reference tokenizer, so both are checked before scoring.

```bash
# Our own word/piece tokenization, and the shapes the ONNX graph declares
dotnet run --project Agitprop.NerBenchmark -- tokenize \
  --text Agitprop.NerBenchmark/tools/tokenizer-edge-cases.txt \
  --output <out>/edge-dump.json --model-directory <model-dir>
dotnet run --project Agitprop.NerBenchmark -- model-info --model-directory <model-dir>

# Compare against the reference tokenizer that ships next to the model
pip install tokenizers
python Agitprop.NerBenchmark/tools/compare_tokenizer.py \
  --dump <out>/edge-dump.json --tokenizer-json <model-dir>/tokenizer.json
```

`compare_tokenizer.py` reports mismatched word ids, the full-text id sequence and the
first divergence.

### Results

- **Graph limit.** The ONNX inputs are dynamic (`[-1, -1]`), so the graph accepts any
  length, but `config.json` declares `max_position_embeddings: 512` and a 600-token
  window fails in the embedding `Add` node. 512 is therefore a hard limit and the
  model card's 128 is the finetuning length. The recognizer now reads
  `max_position_embeddings`, rejects a larger window at construction, and logs the
  effective window and overlap.
- **Parity on real text.** All 14 corpus articles (7,352 words, 352-piece edge-case
  file) produce an identical token-id sequence to the reference tokenizer.
- **Fixed difference.** The recognizer separated Unicode punctuation but not ASCII
  symbols, so `id=42`, `<jel>`, `2×2=4` and `a_b` were merged into one word. A word
  containing a symbol then became `[UNK]`, which silently removed any entity inside
  it. ASCII punctuation and symbols are now separate tokens, while non-ASCII symbols
  (`×`, `€`, `°`) stay inside the word, exactly as the reference does.
- **Known residual difference.** The reference `BertNormalizer` (`clean_text: true`)
  deletes control characters, so `alma\u00ADfa` becomes `almafa`; the recognizer treats
  them as a boundary (`alma`, `fa`). This keeps character offsets valid for entity
  spans. CJK text is also not space-separated. Neither occurs in the Hungarian
  corpus, but both are reasons to re-run the comparison after a model change.

### Window size

The same corpus at the same model revision, varying only the window (`dev`/`test`
F1):

| Window / overlap | dev F1 | test F1 | Test inference |
|---|---|---|---|
| 512 / 64 (production default) | 0.800 | 0.687 | 3.1 s per article |
| 512 / 0 | 0.816 | 0.696 | — |
| 256 / 64 | 0.779 | 0.683 | 3.7 s per article |
| 128 / 32 (finetuning length) | 0.779 | 0.696 | 3.9 s per article |
| 128 / 64 | 0.792 | 0.691 | — |

The spread is about 0.015 F1 and changes sign between the splits, i.e. it is noise at
this sample size: the 128-token finetuning length gives no measurable advantage, while
it needs 2–4× more inference calls. The 512-token default stays. `NLP:WindowTokens`
and `NLP:WindowOverlapTokens` exist so the experiment can be repeated.

## Entity resolution measurement

Recognition and resolution are measured separately, because a correctly recognized name can still be
linked to the wrong subject.

### Labeling the canonical identity

An annotation may carry a third markup segment:

```
[[Magyarországon|LOC|Magyarország|LOC]]   resolves to this catalog entity
[[Balog Kevin|PER|!new]]                  no catalog entity exists; a new row is correct
[[Tisza|MISC|!rejected]]                  no type picks a meaning; the mention must be dropped
[[Putyin|PER]]                            unlabeled; skipped by the resolution measurement
```

`label-candidates` writes one TSV row per distinct surface and type with the resolver's current
suggestion, which makes the review mechanical:

```bash
dotnet run --project Agitprop.NerBenchmark -- label-candidates \
  --corpus <corpus.json> --output <corpus-dir>/resolution-candidates.tsv
```

Labeling policy:

- A surface the curated catalog answers to gets that entity as the expectation, including inflections
  and declared aliases (`Ukrajnán` → `Ukrajna`).
- An unambiguous name with no catalog entity gets `!new`; this is what catches a false link.
- A bare surname or generic reference whose referent depends on the sentence (`Darázs`, `Magyar`,
  `Bizottság`, `Ügyészség`) stays unlabeled. These are cross-surface merge questions owned by the
  entity-merge work, not resolver contract cases. The same holds for one subject spelled two ways
  (`ELTE` / `Eötvös Loránd Tudományegyetem`, `Hortay` / `Hortay Olivér`).

### Modes

```bash
# Resolver only: every labeled gold surface is resolved by its own text and type
dotnet run --project Agitprop.NerBenchmark -- evaluate-resolution \
  --corpus <corpus.json> --split test --mode gold --output <report-dir>

# End to end: only mentions the recognizer found with the exact same boundary are resolved
dotnet run --project Agitprop.NerBenchmark -- evaluate-resolution \
  --corpus <corpus.json> --split test --mode end-to-end \
  --model-directory <model-dir> --output <report-dir>
```

Outcomes: `Correct`, `WrongLink` (another existing entity), `FalseLink` (linked where a new entity was
expected), `MissedEntity` (created where a catalog entity was expected), `MissedRejection`,
`FalseRejection`. The report also counts type conflicts and ambiguous aliases.

End-to-end deliberately matches on boundaries only, so a type error from the recognizer still reaches
the resolver. This is how the pipeline behaves in production and it shows whether resolution absorbs
that error.

### Results (`ner-corpus-v1`)

| Mode | Split | Labeled | Coverage | Accuracy | Type conflicts |
|---|---|---:|---:|---:|---:|
| gold | dev | 173 / 186 | 93.0% | 1.000 | 0 |
| gold | test | 214 / 258 | 82.9% | 1.000 | 0 |
| end-to-end | dev | 156 / 173 | 90.2% | 1.000 | — |
| end-to-end | test | 199 / 214 | 93.0% | 1.000 | 40 |

The end-to-end `test` run is the interesting one: 40 of 199 resolved mentions (20%) arrive with a type
the catalog does not use for that subject — overwhelmingly a country typed `ORG` — and every one still
links to the correct entity through the single-candidate cross-type fallback. So the LOC/ORG drift
measured in the recognition baseline costs ranking precision on the type axis, but it does not yet
cost identity: the "Magyarország" mentions become one entity regardless. That fallback is also the
point of highest risk in the resolver, which is what the ambiguity work has to bound.

### Limitations

- Gold for catalog-covered surfaces is "the identity the catalog declares", so those rows verify that
  the resolver honours its own catalog rather than an independent human judgment. Independent judgments
  are limited to the `!new` rows. A blind second annotation is the next step.
- The corpus contains no case where the resolver should reject, so `MissedRejection` stays zero by
  construction; the rejection branch is covered by `EntityResolverTests` instead.
- Unlabeled mentions are listed above; they are the merge/ambiguity gap, not resolved here.

## Baseline: `ner-corpus-v1`

Latency on this machine: about 2.0 s per `dev` article and 3.1 s per `test` article at
the production 512/64 window (CPU inference, including tokenization and span
extraction).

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
