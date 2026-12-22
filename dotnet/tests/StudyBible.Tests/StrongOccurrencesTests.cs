using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// «All occurrences» tests (Stage 4 M4 part 1): the per-module windowed facade, the
/// cross-module merge order and pagination, the module-id tagging and the real-data golden
/// pins of the oracle reverse Strong search (engbsb G3056/H430 — golden captured by the
/// python scan of the layer links table, .empryo/tmp/strongs/oracle-golden.json).
/// </summary>
public class StrongOccurrencesTests
{
    [Fact]
    public void Merge_keeps_module_order_and_inner_order()
    {
        var a = new[]
        {
            new StrongOccurrence("m-a", "GEN", 1, 1, Array.Empty<ushort>(), "a1"),
            new StrongOccurrence("m-a", "GEN", 1, 2, Array.Empty<ushort>(), "a2"),
        };
        var b = new[]
        {
            new StrongOccurrence("m-b", "MAT", 5, 32, Array.Empty<ushort>(), "b1"),
        };
        var merged = StrongOccurrences.Merge(new[]
        {
            ("m-a", (IEnumerable<StrongOccurrence>)a),
            ("m-b", (IEnumerable<StrongOccurrence>)b),
        }).ToList();
        Assert.Equal(new[] { "a1", "a2", "b1" }, merged.Select(h => h.Snippet).ToArray());
        Assert.Equal(new[] { "m-a", "m-a", "m-b" }, merged.Select(h => h.ModuleId).ToArray());
    }

    [Fact]
    public void Oracle_page_constants_match_the_oracle()
    {
        Assert.Equal(500, StrongOccurrences.Page);
        Assert.Equal(30000, StrongOccurrences.FetchLimit);
        Assert.Equal(StrongOccurrences.Page, SearchUiService.StrongPage);
        Assert.Equal(StrongOccurrences.FetchLimit, SearchUiService.StrongFetchLimit);
    }

    private static string ModulePath(string name)
    {
        var data = AwAuiTestData.RequireDataDirectory();
        var path = Path.Combine(data, "modules", name);
        if (!File.Exists(path))
        {
            throw new Xunit.Sdk.XunitException(AwAuiTestData.MissingMessage + " (module " + name + ")");
        }
        return path;
    }

    [Fact]
    public void Engbsb_G3056_occurrences_match_the_oracle_scan()
    {
        var path = ModulePath("engbsb.sb");
        using var module = ModuleReader.Open(path);
        using var resolved = SearchUiService.ResolveStrongsLayer(module, path);
        Assert.NotNull(resolved.Layer); // the layer must fit — otherwise the golden is meaningless

        // Golden of oracle-golden.json: 313 verses, first five in canonical order.
        var first = StrongOccurrences.InModule(module, "G3056", 0, 5, resolved.Layer);
        Assert.Equal(5, first.Count);
        Assert.Equal(("MAT", (ushort)5, (ushort)32), (first[0].Book, first[0].Chapter, first[0].Verse));
        Assert.Equal(("MAT", (ushort)7, (ushort)24), (first[1].Book, first[1].Chapter, first[1].Verse));
        Assert.Equal(("MAT", (ushort)7, (ushort)26), (first[2].Book, first[2].Chapter, first[2].Verse));
        Assert.Equal(("MAT", (ushort)7, (ushort)28), (first[3].Book, first[3].Chapter, first[3].Verse));
        Assert.Equal(("MAT", (ushort)8, (ushort)8), (first[4].Book, first[4].Chapter, first[4].Verse));
        Assert.Equal("engbsb", first[0].ModuleId);
        // The first hit marks word index 11 in the snippet, like the layer scan states.
        Assert.Equal(new ushort[] { 11 }, first[0].Words.ToArray());
        Assert.Contains("[", first[0].Snippet);

        // Streamed total equals the golden scan count — the paging never drops or repeats a verse.
        var total = StrongOccurrences.StreamModule(module, "G3056", resolved.Layer).Count();
        Assert.Equal(313, total);
    }

    [Fact]
    public void Engbsb_H430_count_and_first_hit_match_the_golden()
    {
        var path = ModulePath("engbsb.sb");
        using var module = ModuleReader.Open(path);
        using var resolved = SearchUiService.ResolveStrongsLayer(module, path);
        Assert.NotNull(resolved.Layer);
        var first = StrongOccurrences.InModule(module, "H430", 0, 3, resolved.Layer);
        Assert.Equal(("GEN", (ushort)1, (ushort)1), (first[0].Book, first[0].Chapter, first[0].Verse));
        Assert.Equal(("GEN", (ushort)1, (ushort)2), (first[1].Book, first[1].Chapter, first[1].Verse));
        Assert.Equal(("GEN", (ushort)1, (ushort)3), (first[2].Book, first[2].Chapter, first[2].Verse));
        Assert.Equal(2224, StrongOccurrences.StreamModule(module, "H430", resolved.Layer).Count());
    }

    [Fact]
    public void InModule_service_pages_with_lookahead()
    {
        var path = ModulePath("engbsb.sb");
        var page1 = StrongOccurrencesService.InModule(path, "G3056", 0, 5);
        Assert.Equal(5, page1.Hits.Count);
        Assert.True(page1.HasMore);
        Assert.Equal(("MAT", (ushort)5, (ushort)32), (page1.Hits[0].Book, page1.Hits[0].Chapter, page1.Hits[0].Verse));
        var rest = StrongOccurrencesService.InModule(path, "G3056", 308, 5);
        Assert.Equal(5, rest.Hits.Count);
        Assert.False(rest.HasMore); // 308 + 5 = 313 — the exact end of the golden corpus
        var pastEnd = StrongOccurrencesService.InModule(path, "G3056", 313, 5);
        Assert.Empty(pastEnd.Hits);
        Assert.False(pastEnd.HasMore);
        // A non-strong string never reaches the scan.
        Assert.Empty(StrongOccurrencesService.InModule(path, "not a number", 0, 5).Hits);
    }

    [Fact]
    public void InAllModules_enumerates_catalog_modules_in_order()
    {
        var data = AwAuiTestData.RequireDataDirectory();
        var catalog = ModuleCatalog.Scan(Path.Combine(data, "modules"));
        var page = StrongOccurrencesService.InAllModules(catalog, "G3056", 0, 10);
        Assert.Equal(10, page.Hits.Count);
        Assert.True(page.HasMore);
        // Rows carry their module ids; the first module in catalog order contributes first.
        Assert.All(page.Hits, h => Assert.False(string.IsNullOrEmpty(h.ModuleId)));
        var firstModule = page.Hits[0].ModuleId;
        Assert.Equal(catalog.Modules
            .Where(m => m.Kind == ReaderShell.BibleKind && m.Books.Count > 0)
            .Select(m => m.Id)
            .OrderBy(id => id, StringComparer.Ordinal)
            .First(), firstModule);
        // Windowing across the merged sequence: page 2 continues exactly where page 1 ended.
        var page2 = StrongOccurrencesService.InAllModules(catalog, "G3056", 10, 10);
        var all = StrongOccurrencesService.InAllModules(catalog, "G3056", 0, 20);
        Assert.Equal(all.Hits.Skip(10).Select(h => (h.ModuleId, h.Book, h.Chapter, h.Verse)).ToArray(),
            page2.Hits.Select(h => (h.ModuleId, h.Book, h.Chapter, h.Verse)).ToArray());
    }
}
