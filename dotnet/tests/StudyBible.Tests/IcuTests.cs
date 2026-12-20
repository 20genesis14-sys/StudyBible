using System.Globalization;
using System.Text;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// ICU/globalization boundary for search. These tests intentionally fail in
/// globalization-invariant mode because string.Normalize is a no-op there.
/// </summary>
public class IcuTests
{
    [Fact]
    public void Runtime_performs_real_unicode_normalization()
    {
        Assert.True(SearchNormalizationRuntime.IsActive,
            "host must run with InvariantGlobalization=false");
        Assert.Equal("\u00e9", "e\u0301".Normalize(NormalizationForm.FormC));
    }

    [Fact]
    public void Hebrew_and_greek_marks_are_removed_through_icu_normalization()
    {
        Assert.Equal("ב", Normalize.ForSearch("בּ"));
        Assert.Equal("α", Normalize.ForSearch("ά"));
        Assert.Equal("λογοσ", Normalize.ForSearch("λόγος"));
    }

    [Fact]
    public void Search_casing_is_unconditional_unicode_not_locale_sensitive()
    {
        // Rust char::to_lowercase is unconditional Unicode casing. Turkish locale
        // casing differs for ASCII I and would break oracle parity if used here.
        Assert.Equal("i", Normalize.ForSearch("I"));
        Assert.Equal("i", "I".ToLowerInvariant());
        Assert.Equal("\u0131", new CultureInfo("tr-TR").TextInfo.ToLower("I"));
    }
}
