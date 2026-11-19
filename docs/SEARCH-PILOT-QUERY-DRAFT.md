# Search pilot query draft

**Status: generated examples for owner review only.** This preparation is not
real-user evidence, an accepted evaluation set, a frozen corpus, or a
held-out benchmark. No aliases were added or tuned from these examples.

The external draft is
`C:\StudyBible-data\work\strongs\semantic\eval_user_queries_draft.json`.
It contains 40 synthetic RU/EN queries (24 Russian, 16 English), evenly
covering everyday-life topics, remembered-passage paraphrases,
biblical/theological terms, and named entities/events. Each entry has a
provenance marker, pending review status, three proposed expected English
coordinates with relevance values, and at least one explicitly irrelevant or
misleading example. Sensitive mental-health and bereavement wording is flagged
for careful owner review; it must not imply diagnosis or treat clinical
depression as an exact synonym of sadness or grief.

Expected coordinates were checked against actual verse text in the local
`eng-kjv2006` module, identified in `data/modules.json` as the KJV 1769
public-domain source (outside the UK). The draft stores source module IDs and
coordinates, not Bible quotations; no Bible prose is copied into this
repository. OSIS coordinate validation uses `data/profiles/books.tsv` and
`data/versification/eng.vrs`.

## Review gates

Before any evaluation use, the owner should:

1. Replace, remove, or add examples as desired, including owner-supplied
   non-sensitive examples. Do not add private user messages to Git.
2. Approve query wording, categories, source passages, the 0/1/2 relevance
   rubric, and misleading-hit examples; check for doctrinal assumptions and
   sensitive-content risks.
3. Decide whether any reviewed queries can be used for tuning and separately
   designate a genuinely unseen held-out set. Synthetic examples cannot
   satisfy real-user acceptance or independent held-out evaluation.
4. Only after approval, create a separately versioned evaluation corpus,
   record its hash and provenance, and obtain separate approval before
   changing `term_alias` or running benchmark/tuning work.

No literal-search baseline, model/index build, alias change, or performance
measurement is part of this preparation.

## Validation

From the repository root, with the documented Python 3.11 interpreter:

```powershell
C:\Users\Ольга\AppData\Local\Programs\Python\Python311\python.exe tools\strongs\semantic\validate_pilot_queries.py C:\StudyBible-data\work\strongs\semantic\eval_user_queries_draft.json --repo-root C:\StudyBible --data-dir C:\StudyBible-data
C:\Users\Ольга\AppData\Local\Programs\Python\Python311\python.exe -m unittest discover -s tools\strongs\semantic -p test_validate_pilot_queries.py -v
```

The validator checks required metadata, unique IDs and normalized queries,
candidate train/held-out disjointness, required categories and language mix,
reference bounds against the repository catalog/English versification,
passage count and rubric values, and (when the local module is available)
that every expected and misleading coordinate exists in the read-only
`eng-kjv2006.sb` source. Add `--show-source-text` to inspect the expected
passage text directly from the local module without copying it into the repo.
