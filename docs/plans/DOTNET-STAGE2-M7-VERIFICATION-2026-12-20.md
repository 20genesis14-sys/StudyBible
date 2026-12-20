# DOTNET Stage 2 M7 — linux-x64 integrated verification and publish hygiene — 2026-12-20

Verification-only milestone: no code changed, no commits. dev at a830a6a (all 5 data branches merged).
Executor: integration conveyor lane. Everything ran in the main checkout /home/ged300/StudyBible;
artifacts under .empryo/tmp/stage2-device/ (untracked).

## 1. Baseline — PASS
\`cd dotnet && dotnet test tests/StudyBible.Tests -c Release\` on clean dev: **178/178 passed, 0 failed**.
Log: m7-baseline-test.log.

## 2. Publish hygiene linux-x64 — PASS
Command: \`dotnet publish src/StudyBible.Smoke -c Release -r linux-x64 --self-contained -o .empryo/tmp/stage2-device/publish-linux-x64\`
- exit 0; IL warnings (IL2xxx/IL3xxx grep): **0**; binary 12,448,376 bytes.
- Log: publish-linux-x64.log. Binary: publish-linux-x64/StudyBible.Smoke.

## 3. Integrated host proof — PASS (with probe-shape note)
The published NativeAOT binary itself opened and read real modules (\`dump\` canonical chapter):
- Bundled assets: eng-kjv2006.sbz GEN1 rc=0 805 lines/48,270 B; russyn.sbz rc=0 184 lines/20,031 B.
- Store bible modules: eng-kjv2006.sb, engwebp.sb (1002 lines), int_en.sb MAT1 (560 lines), russyn.sb,
  ru_rob.sb (828 lines), engbsb.sb, oshb.sb (702 lines), ugnt.sb MAT1 (647 lines), engasv.sbz, rusb.sbz —
  all rc=0 with real content.
- step-orig.sbz (STEP interlinear): rc=0, 979 lines/140,835 B.
- Probe-shape note (NOT a defect): layer-only modules (engbsb-strongs, russyn-strongs, step-orig-idx,
  openbible-xrefs, xrefs-consensus) exit rc=134 on the \`dump\` probe because CanonicalDump.Chapter throws
  "not a module v1: no chapter GEN 1" — these modules carry no bible chapters BY DESIGN. The module files
  themselves OPEN successfully (failure happens at chapter-read level). Their correct read paths are
  proven in section 5. Log: host-proof.log.

## 4. Chapter bytes vs Rust oracle — PASS
Matrix of M1: /tmp/packoracle (Rust, read-only oracle binary) vs published .NET Smoke \`ta\` command,
chapters 1..50 token+alignment streams. Log: oracle-compare.log; outputs oracle-*.txt / dotnet-*.txt.
| module/book | oracle lines | dotnet lines | result |
|---|---|---|---|
| eng-kjv2006 GEN | 29,854 | 29,854 | BYTE-IDENTICAL |
| engwebp GEN | 64,330 | 64,330 | BYTE-IDENTICAL |
| int_en MAT | 36,618 | 36,618 | 372 diff lines — the documented NFC deviation (U+0387 ANO TELEIA); NFC-normalized streams are byte-identical |

## 5. Layers / xref / search smoke — PASS (16/16 checks)
Harness: layersmoke/ (evidence-only console referencing StudyBible.Data). Log: layer-smoke.log.
- engbsb-strongs.sbz: opens, HasLinks+fastpath true, fits engbsb target; GEN1 links=745; H0430 window hits=100 (first GEN 1:1).
- russyn-strongs.sbz: fits russyn; GEN1 links=636.
- step-orig-idx.sbz: opens; ParseWid("Gen.1.1#03") ok; ReadOrigTokens → H0430G/אֱלֹהִים.
- openbible-xrefs.sbz: HasXrefTargets, GEN1 targets=195.
- xrefs-consensus.sbz: GEN1 targets=255.
- FTS5 integration: russyn.sb query "Бог" → 10 hits (first GEN 1:1); engwebp.sb query "love" → 10 hits (first GEN 22:2).

## Defects found
None. The only deviations observed are (a) the documented int_en NFC deviation and (b) the dump-probe
shape mismatch on layer-only modules — both expected behavior, not defects.

## Artifacts (.empryo/tmp/stage2-device/)
m7-baseline-test.log, publish-linux-x64.log, publish-linux-x64/ (binary), host-proof.sh, host-proof.log,
oracle-*.txt, dotnet-*.txt, oracle-compare.log, layersmoke/ (harness), layer-smoke.log, this journal.

