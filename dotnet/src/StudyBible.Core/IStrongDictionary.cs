using System.Collections.Generic;

namespace StudyBible.Core;

/// <summary>
/// One article of the classic Strong dictionary (lexicon.dart LexiconEntry): the English
/// Open Scriptures base with the Russian overlay already merged in. Empty fields stay empty —
/// the overlay replaces only what it carries (ru expl/lemma/xlit/pron), the English article
/// keeps supplying the rest (defs bullets, derivation, KJV renderings).
/// </summary>
public sealed record StrongArticle(
    string Key,
    string Lemma,
    string Xlit,
    string Pos,
    string Pron,
    IReadOnlyList<string> Defs,
    string Deriv,
    string Expl,
    string Kjv);

/// <summary>
/// Classic Strong dictionary of the oracle lexicon.dart: the bundled English base plus the
/// optional Russian overlay (strongs_ru.json user data). Lookup keys are the unpadded
/// classical numbers («H29», «G3056») — normalization is the caller's job
/// (SearchUiService.NormalizeStrong), exactly like the oracle normalizes before the lookup.
/// </summary>
public interface IStrongDictionary
{
    /// <summary>True when the Russian overlay was found and merged (attribution in the UI).</summary>
    bool HasRussian { get; }

    /// <summary>Number of entries after the overlay merge.</summary>
    int Count { get; }

    /// <summary>
    /// Article by exact dictionary key. The card fallback of the oracle
    /// (reader_dialogs.dart: «dict[firstCode] ?? dict[firstCode minus trailing A..Z]») lives
    /// in <see cref="StrongDictionaryLookup"/> — this method is the raw exact-key read.
    /// </summary>
    StrongArticle? Find(string key);
}

/// <summary>Lookup semantics of the oracle Strong card over any <see cref="IStrongDictionary"/>.</summary>
public static class StrongDictionaryLookup
{
    /// <summary>
    /// Card lookup of reader_dialogs.dart with the owner-confirmed oracle-bug fix
    /// (OQ 124, 2026-12-22): the exact key first, then the key with ONE trailing ASCII
    /// letter stripped — and after the strip the leading zeros of the digits are removed,
    /// because the classical dictionary keys are unpadded («H0029G» → «H0029» → «H29»);
    /// a padded code without a letter tries the unpadded form as well («H0029» → «H29»).
    /// Null when no variant is in the dictionary — the oracle shows «Нет статьи … в словаре» then.
    /// </summary>
    public static StrongArticle? FindCardArticle(this IStrongDictionary dict, string key)
    {
        key = key.ToUpperInvariant();
        var hit = dict.Find(key);
        if (hit is not null)
        {
            return hit;
        }
        var unpadded = UnpadStrongKey(key);
        if (unpadded is not null)
        {
            hit = dict.Find(unpadded);
            if (hit is not null)
            {
                return hit;
            }
        }
        if (key.Length > 1 && key[^1] is >= 'A' and <= 'Z' or >= 'a' and <= 'z')
        {
            var stripped = key.Substring(0, key.Length - 1);
            hit = dict.Find(stripped);
            if (hit is not null)
            {
                return hit;
            }
            unpadded = UnpadStrongKey(stripped);
            if (unpadded is not null)
            {
                return dict.Find(unpadded);
            }
        }
        return null;
    }

    /// <summary>
    /// «H0029» → «H29»: the leading zeros of the digit run of a letter-plus-digits key are
    /// removed (at least one digit always remains). Null when the key is not a padded
    /// letter-plus-digits form or has nothing to unpad.
    /// </summary>
    private static string? UnpadStrongKey(string key)
    {
        if (key.Length < 3 || key[0] is not (>= 'A' and <= 'Z' or >= 'a' and <= 'z'))
        {
            return null;
        }
        var i = 1;
        while (i < key.Length && key[i] == '0')
        {
            i++;
        }
        if (i == 1 || i >= key.Length)
        {
            return null;
        }
        for (var j = i; j < key.Length; j++)
        {
            if (key[j] is < '0' or > '9')
            {
                return null;
            }
        }
        return key.Substring(0, 1) + key.Substring(i);
    }
}

/// <summary>
/// Access to the embedded English Strong dictionary JSON (Open Scriptures, public domain /
/// CC-BY-SA — the same asset the Flutter oracle bundles at assets/data/strongs.json,
/// linked into the assembly at build time, never copied).
/// </summary>
public static class StrongDictionaryAsset
{
    /// <summary>Raw JSON text of the English base dictionary (~3.7 MB, lazy one-time read).</summary>
    public static string EnglishJson() => EmbeddedData.Text("StudyBible.Data.strongs.json");
}
