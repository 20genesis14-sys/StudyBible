using System.IO;
using System.Reflection;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Snowball EN/RU parity against the rust-stemmers 1.2.0 dump: fixtures/stems_rust.tsv
/// is the verbatim copy of StudyBible-data work/strongs/semantic/stems_rust.tsv
/// (57 558 word → stem pairs produced by the Rust oracle stemmers over the real
/// dictionary vocabulary). Zero mismatches are allowed — the stemmer feeds
/// term_stem lookups and any drift changes ranking.
/// </summary>
public sealed class SnowballStemmerTests
{
    [Fact]
    public void RustStemmersParityFixture()
    {
        var asm = Assembly.GetExecutingAssembly();
        using var s = asm.GetManifestResourceStream("StudyBible.Tests.stems_rust.tsv")!;
        using var reader = new StreamReader(s);
        var total = 0;
        var bad = 0;
        string? firstBad = null;
        string? line;
        while ((line = reader.ReadLine()) != null)
        {
            var parts = line.Split('\t');
            if (parts.Length != 2)
            {
                continue;
            }
            total++;
            var got = SnowballStemmer.StemAuto(parts[0]);
            if (got != parts[1])
            {
                bad++;
                firstBad ??= parts[0] + " exp=" + parts[1] + " got=" + got;
            }
        }
        Assert.True(total > 50_000, "fixture must cover the full oracle vocabulary, got " + total);
        Assert.True(bad == 0, bad + " stemmer mismatches, first: " + firstBad);
    }

    [Theory]
    [InlineData("caresses", "caress")]
    [InlineData("ponies", "poni")]
    [InlineData("running", "run")]
    [InlineData("agreement", "agreement")]
    [InlineData("communication", "communic")]
    [InlineData("skies", "sky")]
    [InlineData("dying", "die")]
    public void EnglishKnownStems(string word, string stem)
    {
        Assert.Equal(stem, SnowballStemmer.StemEnglish(word));
    }

    [Theory]
    [InlineData("молимся", "мол")]
    [InlineData("тревоге", "тревог")]
    [InlineData("деньгах", "деньг")]
    [InlineData("бей", "бе")]
    [InlineData("давайте", "дава")]
    public void RussianKnownStems(string word, string stem)
    {
        Assert.Equal(stem, SnowballStemmer.StemRussian(word));
    }

    [Fact]
    public void AutoDispatchFollowsCyrillic()
    {
        Assert.Equal(SnowballStemmer.StemRussian("гнев"), SnowballStemmer.StemAuto("гнев"));
        Assert.Equal(SnowballStemmer.StemEnglish("anger"), SnowballStemmer.StemAuto("anger"));
    }
}
