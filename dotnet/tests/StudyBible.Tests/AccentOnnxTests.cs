using StudyBible.Core;
using StudyBible.Data;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Deterministic RUAccent ONNX oracles. AccentWord is asserted directly because
/// AccentText intentionally consults the yo dictionary and stress lexicon first.
/// </summary>
public class AccentOnnxTests
{
    private static OnnxAccentor Create(string? yo = null, string? lexicon = null) =>
        new(TestData.Bytes("StudyBible.Tests.accent.onnx"), TestData.Text("StudyBible.Tests.vocab.txt"), yo, lexicon);

    [Fact]
    public void Neural_known_words_match_rust_oracle()
    {
        using var accentor = Create();
        Assert.Equal("сотвори́л", accentor.AccentWord("сотворил"));
        Assert.Equal("не́бо", accentor.AccentWord("небо"));
    }

    [Fact]
    public void Accent_text_keeps_structure_and_matches_rust_oracle()
    {
        using var accentor = Create(lexicon: "землю\tзе́млю\n");
        var output = accentor.AccentText("В начале сотворил Бог небо и землю.");
        Assert.StartsWith("В", output);
        Assert.Contains("Бог", output);
        Assert.Contains(" и ", output);
        Assert.EndsWith(".", output);
        Assert.Contains("сотвори́л", output);
        Assert.Contains("не́бо", output);
        Assert.Contains("зе́млю", output);
        Assert.DoesNotContain("+", output);
    }

    [Fact]
    public void Dictionaries_win_over_neural_fallback_in_order()
    {
        using var accentor = Create("елка\tёлка\n", "сотворил\tсо́творил\n");
        Assert.Equal("ёлка", accentor.AccentText("елка"));
        Assert.Equal("со́творил", accentor.AccentText("сотворил"));
    }

    [Fact]
    public void Case_and_single_vowel_rules_match_dictionary_accentor()
    {
        using var accentor = Create(lexicon: "небо\tне́бо\n");
        Assert.Equal("НЕ́БО", accentor.AccentText("НЕБО"));
        Assert.Equal("Бог", accentor.AccentText("Бог"));
        Assert.Equal("уже́", accentor.AccentText("уже́"));
    }

    [Fact]
    public void Bad_vocab_fails_at_construction()
    {
        Assert.Throws<System.IO.InvalidDataException>(() =>
            new OnnxAccentor(TestData.Bytes("StudyBible.Tests.accent.onnx"), "[unk]\n"));
    }
}
