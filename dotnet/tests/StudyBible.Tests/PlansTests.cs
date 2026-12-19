using System.Collections.Generic;
using StudyBible.Core;
using System.Text.Json;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Oracle port of plans_test.dart: all plan books come from the canon,
/// chapter ranges within bounds — checksums against assets/data/plans.json.
/// </summary>
public class PlansTests
{
    private static readonly Dictionary<string, int> Chapters66 = new()
    {
        ["GEN"] = 50, ["EXO"] = 40, ["LEV"] = 27, ["NUM"] = 36, ["DEU"] = 34, ["JOS"] = 24,
        ["JDG"] = 21, ["RUT"] = 4, ["1SA"] = 31, ["2SA"] = 24, ["1KI"] = 22, ["2KI"] = 25,
        ["1CH"] = 29, ["2CH"] = 36, ["EZR"] = 10, ["NEH"] = 13, ["EST"] = 10, ["JOB"] = 42,
        ["PSA"] = 150, ["PRO"] = 31, ["ECC"] = 12, ["SNG"] = 8, ["ISA"] = 66, ["JER"] = 52,
        ["LAM"] = 5, ["EZK"] = 48, ["DAN"] = 12, ["HOS"] = 14, ["JOL"] = 3, ["AMO"] = 9,
        ["OBA"] = 1, ["JON"] = 4, ["MIC"] = 7, ["NAM"] = 3, ["HAB"] = 3, ["ZEP"] = 3,
        ["HAG"] = 2, ["ZEC"] = 14, ["MAL"] = 4, ["MAT"] = 28, ["MRK"] = 16, ["LUK"] = 24,
        ["JHN"] = 21, ["ACT"] = 28, ["ROM"] = 16, ["1CO"] = 16, ["2CO"] = 13, ["GAL"] = 6,
        ["EPH"] = 6, ["PHP"] = 4, ["COL"] = 4, ["1TH"] = 5, ["2TH"] = 3, ["1TI"] = 6,
        ["2TI"] = 4, ["TIT"] = 3, ["PHM"] = 1, ["HEB"] = 13, ["JAS"] = 5, ["1PE"] = 5,
        ["2PE"] = 3, ["1JN"] = 5, ["2JN"] = 1, ["3JN"] = 1, ["JUD"] = 1, ["REV"] = 22,
    };

    [Fact]
    public void All_plan_books_canonical_and_within_chapter_bounds()
    {
        var json = TestData.Text("StudyBible.Tests.plans.json");
        using var doc = JsonDocument.Parse(json);
        var plans = doc.RootElement.GetProperty("plans");
        foreach (var plan in plans.EnumerateArray())
        {
            var planId = plan.GetProperty("id").GetString() ?? "?";
            foreach (var day in plan.GetProperty("days").EnumerateArray())
            {
                Assert.True(day.GetArrayLength() > 0, $"пустой день в {planId}");
                foreach (var r in day.EnumerateArray())
                {
                    var b = r.GetProperty("b").GetString()!;
                    Assert.True(Chapters66.ContainsKey(b), $"{b} в {planId}");
                    Assert.True(r.GetProperty("f").GetInt32() >= 1, $"{b} f в {planId}");
                    Assert.True(r.GetProperty("t").GetInt32() <= Chapters66[b], $"{b} t в {planId}");
                }
            }
        }
    }

    [Fact]
    public void Canon66_books_exist_in_org_versification()
    {
        // Presence-only check: chapter counts differ by design — org follows the Hebrew
        // layout (Joel has 4 chapters there vs 3 in the synodal/eng scheme, Malachi 3
        // vs 4), so equality of counts must NOT be asserted across versifications.
        var org = Versification.Builtin("org")!;
        foreach (var code in Chapters66.Keys)
        {
            Assert.True(org.HasBook(BookCode.Create(code)), $"{code} нет в org");
        }
    }
}
