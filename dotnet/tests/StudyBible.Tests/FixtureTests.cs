using System.Collections.Generic;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>Oracle port of crates/studybible-core/tests/it/fixtures.rs —
/// data/tests/references.tsv and data/tests/versification.tsv on real core code.</summary>
public class FixtureTests
{
    private static Versification Vrs(string name) =>
        Versification.Builtin(name) ?? throw new System.InvalidOperationException($"нет версификации {name}");

    [Fact]
    public void References()
    {
        var cat = BookCatalog.Builtin;
        var org = Vrs("org");
        foreach (var r in TestData.Rows("StudyBible.Tests.references.tsv"))
        {
            var (input, names, v, expect, expectOrg) = (r[0], r[1], r[2], r[3], r[4]);
            var profile = names switch
            {
                "syn" => NameProfile.Synodal,
                "en" => NameProfile.English,
                var n => throw new System.InvalidOperationException($"профиль {n}"),
            };
            Reference reference;
            try
            {
                reference = ReferenceParse.Parse(input, profile, Vrs(v), cat);
            }
            catch (ParseError e)
            {
                throw new Xunit.Sdk.XunitException($"{input}: {e.Message}");
            }
            Assert.True(reference.Osis(cat) == expect, $"{input}: {reference.Osis(cat)} != {expect}");
            if (expectOrg != "-")
            {
                var converted = reference.Convert(Vrs(v), org);
                Assert.NotNull(converted);
                Assert.True(converted!.Osis(cat) == expectOrg, $"{input} → org: {converted.Osis(cat)} != {expectOrg}");
            }
        }
    }

    [Fact]
    public void Versification_mappings()
    {
        var eng = Vrs("eng");
        foreach (var r in TestData.Rows("StudyBible.Tests.versification.tsv"))
        {
            var v = Vrs(r[0]);
            var src = VerseKey.Parse(r[1]);
            var orgSet = new SortedSet<VerseKey>();
            foreach (var s in r[2].Split(','))
            {
                orgSet.Add(VerseKey.Parse(s));
            }
            var kjv = VerseKey.Parse(r[3]);
            Assert.True(v.Contains(src), $"{r[1]}: нет в {r[0]}");
            var actual = new SortedSet<VerseKey>(v.ToOrg(src));
            Assert.True(actual.SetEquals(orgSet), $"{r[1]} → org");
            Assert.Contains(eng.ToOrg(kjv), k => orgSet.Contains(k));
            Assert.Contains(kjv, v.Convert(eng, src));
        }
    }
}
