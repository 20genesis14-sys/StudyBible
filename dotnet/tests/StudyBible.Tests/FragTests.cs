using System.Text;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Frag oracles: content-based anchoring on Russian, Greek and Hebrew text,
/// with explicit UTF-16/UTF-8 range typing (arch doc §5.1 — the byte/code-unit boundary).
/// </summary>
public class FragTests
{
    [Fact]
    public void Exact_fragment_russian()
    {
        var text = "В начале сотворил Бог небо и землю.";
        var ranges = Frag.Find(text, "Бог небо", "", "");
        var r = Assert.Single(ranges);
        Assert.Equal("Бог небо", text.Substring(r.Start, r.End - r.Start));
    }

    [Fact]
    public void Punctuation_and_notes_do_not_break_matching()
    {
        // A footnote caller and punctuation between words are invisible to the matcher.
        var text = "В начале° сотворил Бог, небо и землю.";
        var ranges = Frag.Find(text, "Бог небо", "", "");
        var r = Assert.Single(ranges);
        Assert.Equal("Бог, небо", text.Substring(r.Start, r.End - r.Start));
    }

    [Fact]
    public void Context_disambiguates()
    {
        // The matcher works on normalized char sequences without word boundaries,
        // so a single-letter fragment also hits inside words — pick clash-free text.
        var text = "раз и два и ещё";
        Assert.Equal(2, Frag.Find(text, "и", "", "").Count);
        Assert.Single(Frag.Find(text, "и", "раз", "два"));
        var none = Frag.Find(text, "и", "несуществующий", "");
        Assert.Empty(none);
    }

    [Fact]
    public void Greek_polytonic()
    {
        var text = "Ἐν ἀρχῇ ἦν ὁ λόγος";
        var ranges = Frag.Find(text, "ὁ λόγος", "", "");
        var r = Assert.Single(ranges);
        Assert.Equal("ὁ λόγος", text.Substring(r.Start, r.End - r.Start));
    }

    [Fact]
    public void Hebrew_with_cantillation()
    {
        var text = "בְּרֵאשִׁ֖ית בָּרָ֣א אֱלֹהִ֑ים";
        var ranges = Frag.Find(text, "בָּרָ֣א אֱלֹהִ֑ים", "", "");
        var r = Assert.Single(ranges);
        Assert.Equal("בָּרָ֣א אֱלֹהִ֑ים", text.Substring(r.Start, r.End - r.Start));
    }

    [Fact]
    public void Utf8_ranges_match_byte_positions()
    {
        // Cyrillic is 2 bytes per char in UTF-8: byte ranges must be wider than UTF-16 ones.
        var text = "В начале сотворил Бог небо и землю.";
        var bytes = Encoding.UTF8.GetBytes(text);
        var u8 = Assert.Single(Frag.FindUtf8(bytes, "Бог небо", "", ""));
        var u16 = Assert.Single(Frag.Find(text, "Бог небо", "", ""));
        var slice = Encoding.UTF8.GetString(bytes[u8.Start..u8.End]);
        Assert.Equal("Бог небо", slice);
        Assert.Equal(TextEncodingBridge.ToUtf8(text, u16), u8);
        Assert.Equal(TextEncodingBridge.ToUtf16(text, u8), u16);
    }

    [Fact]
    public void Astral_letters_do_not_collide_by_high_surrogate()
    {
        // U+10400 and U+10428 share the high surrogate D801 — a char-wise (UTF-16)
        // comparison would equate them; Rust iterates Unicode scalar values and does not.
        var text = "abc \U00010400def";
        Assert.Empty(Frag.Find(text, "\U00010428", "", ""));
        var hit = Assert.Single(Frag.Find(text, "\U00010400", "", ""));
        Assert.Equal("𐐀", text[hit.Start..hit.End]);
        Assert.Equal(2, hit.End - hit.Start); // the pair is one logical char but 2 UTF-16 units
    }
}
