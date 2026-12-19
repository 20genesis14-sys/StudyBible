using System.Linq;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>Oracle port of versification_ext.rs — .vrs parsing edge cases and verse conversion.</summary>
public class VersificationExtTests
{
    private static VerseKey K(string b, ushort c, ushort v) => new(BookCode.Create(b), c, v);

    [Fact]
    public void Mappings()
    {
        var rsc = Versification.Builtin("rsc")!;
        var org = Versification.Builtin("org")!;

        // A verse without an explicit mapping keeps its number.
        Assert.Equal(new[] { K("GEN", 1, 1) }, rsc.ToOrg(K("GEN", 1, 1)).ToArray());

        // Ps 22:1 rsc → Ps 23:1 org.
        Assert.Equal(new[] { K("PSA", 23, 1) }, rsc.ToOrg(K("PSA", 22, 1)).ToArray());
        Assert.Equal(new[] { K("PSA", 22, 1) }, rsc.FromOrg(K("PSA", 23, 1)).ToArray());

        Assert.Equal(new[] { K("PSA", 23, 1) }, rsc.Convert(org, K("PSA", 22, 1)).ToArray());
        Assert.Equal(new[] { K("GEN", 1, 1) }, rsc.Convert(rsc, K("GEN", 1, 1)).ToArray());

        // Segment carries onto the mapping result.
        var segA = new VerseKey(BookCode.Create("PSA"), 22, 1, 1);
        Assert.Equal(new[] { new VerseKey(BookCode.Create("PSA"), 23, 1, 1) }, rsc.Convert(org, segA).ToArray());
        var orgA = new VerseKey(BookCode.Create("PSA"), 23, 1, 1);
        Assert.Equal(new[] { new VerseKey(BookCode.Create("PSA"), 22, 1, 1) }, org.Convert(rsc, orgA).ToArray());
    }

    [Fact]
    public void Vul_dag_mappings_fixed()
    {
        var vul = Versification.Builtin("vul")!;
        var org = Versification.Builtin("org")!;
        Assert.DoesNotContain(vul.Skipped, s =>
            s.Contains("DAG 3:52") || s.Contains("DAG 13") || s.Contains("DAG 14"));
        Assert.Equal(new[] { K("S3Y", 1, 29), K("S3Y", 1, 30) }, vul.ToOrg(K("DAG", 3, 52)).ToArray());
        Assert.Equal(new[] { K("S3Y", 1, 31) }, vul.ToOrg(K("DAG", 3, 53)).ToArray());
        Assert.Equal(new[] { K("SUS", 1, 63) }, vul.ToOrg(K("DAG", 13, 63)).ToArray());
        Assert.Equal(new[] { K("DAN", 13, 63), K("DAG", 13, 63) }, vul.FromOrg(K("SUS", 1, 63)).ToArray());
        Assert.Equal(new[] { K("BEL", 1, 42) }, vul.ToOrg(K("DAG", 14, 42)).ToArray());
        Assert.Equal(new[] { K("SUS", 1, 63) }, vul.Convert(org, K("DAG", 13, 63)).ToArray());
    }
}
