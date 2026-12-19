using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>Oracle port of references_ext.rs.</summary>
public class ReferencesExtTests
{
    private static BookCatalog Cat => BookCatalog.Builtin;

    private static Reference Syn(string s) =>
        ReferenceParse.Parse(s, NameProfile.Synodal, Versification.Builtin("rsc")!, Cat);

    [Fact]
    public void Psalm_shift_rsc_to_org()
    {
        var r = Syn("Пс 22:1");
        Assert.Equal("Ps.22.1", r.Osis(Cat));
        var org = r.Convert(Versification.Builtin("rsc")!, Versification.Builtin("org")!);
        Assert.NotNull(org);
        Assert.Equal("Ps.23.1", org!.Osis(Cat));

        var back = ReferenceParse.Parse("Ps 23:1", NameProfile.English, Versification.Builtin("org")!, Cat)
            .Convert(Versification.Builtin("org")!, Versification.Builtin("rsc")!);
        Assert.NotNull(back);
        Assert.Equal("Ps.22.1", back!.Osis(Cat));
    }
}
