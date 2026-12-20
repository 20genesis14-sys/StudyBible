using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// DictAccentor oracles — the dictionary part of crates/studybible-accent/tests/accent.rs.
/// The neural adapter is covered separately in AccentOnnxTests; these assertions pin
/// the dictionary-only behaviour: dictionary hits for covered words, pass-through for
/// single-vowel words, structure preservation.
/// </summary>
public class AccentTests
{
    private static readonly DictAccentor A = DictAccentor.Builtin;

    [Fact]
    public void Text_keeps_structure()
    {
        var output = A.AccentText("В начале сотворил Бог небо и землю.");
        Assert.StartsWith("В", output);
        Assert.Contains("Бог", output); // single-vowel — no stress
        Assert.Contains(" и ", output);
        Assert.EndsWith(".", output);
        Assert.Contains("сотвори́л", output);
        Assert.Contains("не́бо", output);
        Assert.Contains("зе́млю", output);
        Assert.DoesNotContain("+", output);
    }

    [Fact]
    public void Lexicon_hits_carry_case()
    {
        Assert.Equal("сотвори́л", A.AccentText("сотворил"));
        Assert.Equal("Сотвори́л", A.AccentText("Сотворил"));
        Assert.Equal("НЕ́БО", A.AccentText("НЕБО"));
    }

    [Fact]
    public void Words_with_yo_or_accent_pass_through()
    {
        Assert.Equal("ёлка", A.AccentText("ёлка"));
        Assert.Equal("уже́", A.AccentText("уже́"));
        // Single-vowel words are not accented even if the lexicon had them.
        Assert.Equal("Бог", A.AccentText("Бог"));
    }

    [Fact]
    public void Hyphens_are_not_part_of_the_word()
    {
        var output = A.AccentText("-сотворил-");
        Assert.Equal("-сотвори́л-", output);
    }
}

/// <summary>Oracle port of PronounceDict (lib/voice/pronounce.dart) behaviour.</summary>
public class PronounceTests
{
    [Fact]
    public void Baseline_names_are_substituted_whole_word_only()
    {
        var d = PronounceDict.Base;
        Assert.Equal("дави́д", d.Apply("давид"));
        Assert.Equal("Дави́д царь", d.Apply("Давид царь"));
        // Whole words only: «Бог» must not touch «Богослова» — here «иов» inside «Иову» stays.
        Assert.Equal("Иову", d.Apply("Иову"));
    }

    [Fact]
    public void Raw_dictionary_and_tsv_merge()
    {
        var raw = PronounceDict.Raw(new System.Collections.Generic.Dictionary<string, string> { ["авраам"] = "авраа́мx" });
        Assert.Equal("авраа́мx", raw.Apply("авраам"));
        // Raw has no baseline: «иов» untouched.
        Assert.Equal("иов", raw.Apply("иов"));

        var merged = PronounceDict.Merged("# комментарий\nиов\tио́вв\n");
        Assert.Equal("ио́вв", merged.Apply("иов"));
        Assert.Equal("дави́д", merged.Apply("давид")); // baseline survives
    }
}
