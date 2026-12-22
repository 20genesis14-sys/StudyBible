using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// «All occurrences» tests (Stage 4 M4 part 1): the single-module windowed facade (owner
/// decision 2026-12-22, OQ 125 — the scope is one translation like the oracle) and the
/// real-data golden pins of the oracle reverse Strong search (engbsb G3056/H430 — golden
/// captured by the python scan of the layer links table, .empryo/tmp/strongs/oracle-golden.json).
/// </summary>
public class StrongOccurrencesTests
{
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

}
