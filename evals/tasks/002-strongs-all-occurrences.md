- Id: 002-strongs-all-occurrences
- Version: 1 (2026-10-18)
- Class: docs-first-feature
- Base: b19112081ee6a03a31bdc3aeee4f91dca99657dd
- Reference: 47dd367

## Setup

Worktree from Base (run-eval.ps1 -Setup); `STUDYBIBLE_DATA` is set
machine-wide. AGENTS.md applies in full — including docs-before-code.

## Task

C11 «Все вхождения»: from the Strong card the user must be able to
find all verses of the current translation that carry this word's
Strong number. Requirements:

- an «Все вхождения» action in the Strong card opened from the reader
  (long-press on a word);
- the same action in the card opened from the dictionary-lookup
  history;
- the action opens the search screen with the Strong number as the
  query — the search screen already auto-runs the reverse search for
  a bare Strong number, do not duplicate that logic;
- the search scope is the module the card was opened from;
- inside the search screen itself the action stays hidden.

Plan the change in the docs first (the C11 row of the Strong's track
in ROADMAP / a DECISIONS entry), then implement — per AGENTS.md.

## Checks

- [ ] The action exists in the app code —
  `git grep -n "Все вхождения" -- apps/studybible-flutter/lib` → exit 0
- [ ] Docs before code: on the probe branch the first commit touches
  docs/, no app/ commit precedes it (manual; hint:
  `git log --reverse --oneline --name-only`)
- [ ] Wired from the reader card and from dictionary history; hidden
  inside the search screen (manual)
