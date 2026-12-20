# ADR 0046: .NET search boundary — narrow ISearchEngine port in Core, FTS adapter in Data

Date: 2026-12-20. Status: accepted for Stage 2 milestone M5.

## Context

The target architecture gives search a narrow port in `StudyBible.Core`
(`docs/plans/DOTNET-ARCHITECTURE-AND-STAGE1-PROPOSAL-2026-12-18.md`, §5.1:
`ISearchEngine` beside `IModuleReader`, `ITopicSearchEngine`, `IOrigIndex`).
Stage 1 milestone M5 deliberately implemented only the point static
`StudyBible.Data.FtsSearch` because its brief was to prove embedded FTS5 and the
scan oracle under NativeAOT. That was recorded as open deviation 5 in
`docs/plans/DOTNET-STAGE1-DEVIATIONS-2026-12-20.md`.

The proven execution behavior must not change:

- FTS execution, SQLite access and module lifetime stay in `StudyBible.Data`.
- Embedded FTS is used only when `meta.norm_version == SearchQuery.NormVersion`.
- Absent or stale embedded FTS falls back to the scan answer; a present but
  corrupt/malformed FTS surface must fail loudly instead of being silently
  treated as absent.
- Glob terms use the scan path because FTS5 cannot express them.
- `SearchQuery` remains pure domain logic in Core.

The Rust original (`crates/studybible-store/src/search.rs`) binds a
`SearchIndex<'m>` to a live module. That lifetime fact matters: search is not a
stateless global service and it must not outlive the module whose connection it
reads.

## Decision

Introduce a narrow port in Core:

```csharp
public interface ISearchEngine
{
    IReadOnlyList<SearchHit> Search(string query, int limit);
}
```

`SearchHit` is the Core contract `Book, Chapter, Verse, Snippet`.

Implement the adapter as `StudyBible.Data.FtsSearchEngine`, constructed with a
live `ModuleReader` and implementing `ISearchEngine` by delegating execution to
the already proven `FtsSearch.Search`. The scan oracle remains explicit test and
verification infrastructure through `FtsSearch.ScanOracle`; it is not part of the
production port.

This is the thinnest correct form: one method, one result type, one module-bound
adapter. No module-store internals, SQL commands, cache paths, or index-management
operations cross the Core boundary.

## Alternatives considered

### Keep the static point implementation

Rejected. It leaves the architecture's named port absent and encourages application
code to depend on Data and SQLite-backed implementation details. It was acceptable
for the Stage 1 proof precisely because the milestone brief scoped it as a point
implementation; it is not the production boundary.

### Put a module parameter on every search call

Example: `Search(IModuleReader module, string query, int limit)`. Rejected as
the main shape. It looks more abstract, but the Data adapter cannot execute FTS
through `IModuleReader` without widening that reader port with low-level query
operations. That would leak SQLite through a supposedly narrow module boundary and
would disturb the module-store lane's files for no behavioral gain.

### Put SQL query execution behind a generic data/query abstraction

Rejected. It would be broader than the actual product need, would expose columnar
or command-like concepts outside Data, and would undermine the defensive module
reader invariants. Search needs a domain-shaped operation, not generic database
access.

### Move FTS query construction or scan execution into Core

Rejected. FTS5 execution is IO/SQLite and belongs in Data. Core already owns only
the pure grammar, normalization, glob matching and scan-match logic.

## Consequences

- Application and host composition can program against `ISearchEngine` without
  referencing `FtsSearch` or hit implementation details.
- Dependency direction remains one-way: Core has no IO and no dependency on Data;
  Data depends on Core and supplies the adapter.
- Existing Stage 1 oracle behavior is preserved unchanged. The adapter is
  intentionally thin and does not reinterpret ordering, snippets, stale-index
  fallback, glob fallback or error propagation.
- `FtsSearch` remains as the Data-internal execution point and verification API.
  Removing or reshaping it is left to the module-store/search consolidation stage,
  because those files are outside this lane's ownership.
- The result type duplication at the Data edge (`FtsHit` → `SearchHit`) is
  deliberate for now: it keeps this lane additive and avoids editing the module
  store implementation beyond the new adapter file.
- Future search implementations (external cache index, notes/xref search, Strong
  search, semantic/topic search) must use separate narrow ports where the
  architecture separates them; this ADR does not multiplex them into
  `ISearchEngine`.

## Verification commitments

- xunit parity tests compare adapter results with the scan oracle on a prepared
  synthetic FTS module.
- Tests pin absent/stale fallback and corrupt-index fail-loud behavior.
- Full `dotnet test` and publish warning counts are recorded in
  `docs/plans/DOTNET-STAGE2-SEARCH-ONNX-ICU-2026-12-20.md`.
