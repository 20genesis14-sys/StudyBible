using System;
using System.Collections.Generic;
using System.Text;

namespace StudyBible.Core;

/// <summary>Combining acute — the stress mark after the stressed letter.</summary>
public static class AccentMark
{
    public const char Char = '\u0301';
}

/// <summary>
/// Accentuation port (ADR 0017). The v1 implementation is dictionary-based
/// (<see cref="DictAccentor"/>); the neural RUAccent ONNX adapter is postponed
/// by owner decision and plugs into the same port later.
/// </summary>
public interface IAccentor
{
    /// <summary>Stress marks in text: U+0301 after the stressed vowel, structure preserved.</summary>
    string AccentText(string text);
}

/// <summary>
/// Dictionary accentuator: yo-dictionary (<c>yo_words.tsv</c>: ё is always stressed)
/// + stress lexicon (<c>lexicon.tsv</c> with U+0301), then a pass-through fallback.
/// Port of the dictionary part of studybible-accent — without the neural model
/// (postponed, see docs). The fallback leaves homographs unaccented rather than wrong.
/// </summary>
public sealed class DictAccentor : IAccentor
{
    private readonly Dictionary<string, string> _yo;
    private readonly Dictionary<string, string> _lexicon;

    public DictAccentor(string? yoWordsTsv, string? lexiconTsv)
    {
        _yo = ParseTsv(yoWordsTsv);
        _lexicon = ParseTsv(lexiconTsv);
    }

    private static readonly Lazy<DictAccentor> BuiltinLazy = new(() => new DictAccentor(
        EmbeddedData.Text("StudyBible.Data.yo_words.tsv"),
        EmbeddedData.Text("StudyBible.Data.lexicon.tsv")));

    /// <summary>Dictionary accentuator over the built-in voice assets.</summary>
    public static DictAccentor Builtin => BuiltinLazy.Value;

    private static Dictionary<string, string> ParseTsv(string? tsv)
    {
        var m = new Dictionary<string, string>(StringComparer.Ordinal);
        if (tsv is null)
        {
            return m;
        }
        foreach (var rawLine in tsv.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var tab = line.IndexOf('\t');
            if (tab <= 0)
            {
                continue;
            }
            var k = line.Substring(0, tab);
            var v = line.Substring(tab + 1);
            if (k.Length > 0 && v.Length > 0)
            {
                m[k] = v;
            }
        }
        return m;
    }

    private static bool IsWordChar(char c) =>
        c == '-' || c == AccentMark.Char || c is >= '\u0400' and <= '\u04FF';

    private static bool IsVowel(char c) =>
        char.ToLowerInvariant(c) is 'а' or 'е' or 'ё' or 'и' or 'о' or 'у' or 'ы' or 'э' or 'ю' or 'я';

    /// <summary>Stress in one word: U+0301 after the stressed vowel. Words already
    /// carrying U+0301 or «ё», and single-vowel words, return unchanged.</summary>
    public string AccentWord(string word)
    {
        // Without the neural model there is no letter-level inference:
        // dictionary lookups happen in AccentOrYo, anything else passes through.
        return word;
    }

    /// <summary>
    /// Stress in text: word splitting (Cyrillic, inner hyphen),
    /// punctuation/spacing/case preserved. Order per word: yo-dictionary → stress lexicon.
    /// </summary>
    public string AccentText(string text)
    {
        var outSb = new StringBuilder(text.Length + 16);
        var word = new StringBuilder();

        void Flush()
        {
            if (word.Length == 0)
            {
                return;
            }
            var w = word.ToString();
            // Leading/trailing hyphens are not part of the word.
            var lead = 0;
            while (lead < w.Length && w[lead] == '-')
            {
                lead++;
            }
            var trail = 0;
            while (trail < w.Length - lead && w[w.Length - 1 - trail] == '-')
            {
                trail++;
            }
            if (lead + trail >= w.Length)
            {
                outSb.Append(w);
            }
            else
            {
                outSb.Append(w, 0, lead);
                outSb.Append(AccentOrYo(w.Substring(lead, w.Length - lead - trail)));
                outSb.Append(w, w.Length - trail, trail);
            }
            word.Clear();
        }

        foreach (var c in text)
        {
            if (IsWordChar(c))
            {
                word.Append(c);
            }
            else
            {
                Flush();
                outSb.Append(c);
            }
        }
        Flush();
        return outSb.ToString();
    }

    /// <summary>One word: yo-dictionary first (ё is always stressed), then the stress
    /// lexicon. Single-vowel words are not accented — speech turns choppy («же́», «на́д»).</summary>
    private string AccentOrYo(string word)
    {
        if (word.Length == 0)
        {
            return string.Empty;
        }
        var hasAccentOrYo = false;
        foreach (var c in word)
        {
            if (c == AccentMark.Char || c == 'ё' || c == 'Ё')
            {
                hasAccentOrYo = true;
                break;
            }
        }
        if (hasAccentOrYo)
        {
            return word;
        }
        var lower = word.ToLowerInvariant();
        string DictRep(string rep)
        {
            var anyUpper = false;
            var anyLower = false;
            foreach (var c in word)
            {
                if (char.IsUpper(c)) anyUpper = true;
                if (char.IsLower(c)) anyLower = true;
            }
            if (anyUpper && !anyLower)
            {
                return rep.ToUpperInvariant();
            }
            if (word.Length > 0 && char.IsUpper(word[0]) && rep.Length > 0)
            {
                return char.ToUpperInvariant(rep[0]) + rep.Substring(1);
            }
            return rep;
        }

        if (_yo.TryGetValue(lower, out var yoRep))
        {
            return DictRep(yoRep);
        }
        var vowels = 0;
        foreach (var c in word)
        {
            if (IsVowel(c))
            {
                vowels++;
            }
        }
        if (vowels <= 1)
        {
            return word;
        }
        if (_lexicon.TryGetValue(lower, out var lexRep))
        {
            return DictRep(lexRep);
        }
        return AccentWord(word);
    }
}
