using System;
using System.Collections.Generic;
using StudyBible.Core;

namespace StudyBible.Data;

/// <summary>
/// Topical search engine over a translation module and the semantic-vec index found
/// beside it (oracle: semantic_search, apps/studybible-flutter/rust/src/api/semantic.rs:1211-1264).
/// Ranked eng-coordinate hits are converted into the translation versification and the
/// verse text becomes the snippet (translated_verse, orig_idx.rs:300-340). A missing or
/// unreadable index or translation yields an empty result, never an error.
/// </summary>
public sealed class TopicSearchEngine : ITopicSearchEngine, IDisposable
{
    private readonly ModuleReader? _translation;
    private readonly string? _translationPath;
    private readonly TopicIndexReader? _index;
    private readonly bool _ownsTranslation;

    /// <summary>
    /// Bind the engine to an already open translation module and the index resolved from its path.
    /// The translation stays caller-owned: Dispose never closes it. The path returned by
    /// <see cref="Open"/> instead owns the reader it created and closes it on Dispose.
    /// </summary>
    public TopicSearchEngine(ModuleReader translation, string translationPath, TopicIndexReader? index)
    {
        _translation = translation;
        _translationPath = translationPath;
        _index = index;
    }

    private TopicSearchEngine(ModuleReader translation, string translationPath, TopicIndexReader? index, bool ownsTranslation)
        : this(translation, translationPath, index)
    {
        _ownsTranslation = ownsTranslation;
    }

    /// <summary>Open translation and index by path; null when the translation does not open.</summary>
    public static TopicSearchEngine? Open(string modulePath, string? cacheDirectory = null)
    {
        ModuleReader translation;
        try
        {
            translation = ModuleReader.Open(modulePath, cacheDirectory);
        }
        catch (ModuleException)
        {
            return null;
        }
        catch (System.IO.IOException)
        {
            return null;
        }
        return new TopicSearchEngine(translation, modulePath, TopicIndexReader.OpenFor(modulePath, cacheDirectory), ownsTranslation: true);
    }

    /// <summary>True when the semantic-vec index was found — the oracle disables the input otherwise.</summary>
    public bool HasIndex => _index != null;

    public IReadOnlyList<TopicSearchHit> Search(string query, int limit)
    {
        var lim = Math.Clamp(limit, 1, 500); // semantic.rs:1217
        var result = new List<TopicSearchHit>();
        if (_index == null || _translation == null || string.IsNullOrWhiteSpace(query))
        {
            return result;
        }
        var scored = TopicRanker.SearchRanked(_index, _translation, _translationPath, query);
        var codes = _index.BookCodes();
        var targetVrs = _translation.Meta.Versification;
        foreach (var hit in scored)
        {
            if (result.Count >= lim)
            {
                break;
            }
            var code = codes.TryGetValue(hit.BookId, out var c) ? c : string.Empty;
            ushort tch = (ushort)hit.Chapter;
            ushort tvs = (ushort)hit.Verse;
            var snippet = string.Empty;
            if (BookCode.TryCreate(code, out var bc))
            {
                var translated = TranslatedVerse(_translation, targetVrs, bc, hit.Chapter, hit.Verse);
                if (translated != null)
                {
                    tch = translated.Value.Chapter;
                    tvs = translated.Value.Verse;
                    snippet = translated.Value.Text;
                }
            }
            result.Add(new TopicSearchHit(code, tch, tvs, snippet, hit.Score));
        }
        return result;
    }

    /// <summary>
    /// Verse of the open translation for eng coordinates: versification conversion
    /// eng → module, then the verse text (orig_idx.rs:300-340). Null when the verse is absent.
    /// </summary>
    internal static (ushort Chapter, ushort Verse, string Text)? TranslatedVerse(
        ModuleReader tm, string targetVrs, BookCode bcode, long ch, long vs)
    {
        if (Versification.Builtin("eng") is not { } eng || ch > ushort.MaxValue || vs > ushort.MaxValue)
        {
            return null;
        }
        var key = new VerseKey(bcode, (ushort)ch, (ushort)vs);
        List<VerseKey> keys;
        if (targetVrs == "eng")
        {
            keys = new List<VerseKey> { key };
        }
        else
        {
            if (Versification.Builtin(targetVrs) is not { } target)
            {
                return null;
            }
            keys = eng.Convert(target, key);
        }
        if (BookCatalog.Builtin.ByCode(bcode)?.OrderList is not ushort bid)
        {
            return null;
        }
        foreach (var k in keys)
        {
            var bookId = BookCatalog.Builtin.ByCode(k.Book)?.OrderList ?? bid;
            using var command = tm.CreateQuery(
                "SELECT CAST(text AS BLOB) FROM verses WHERE book_id=?1 AND chapter=?2 AND verse=?3",
                (long)bookId, (long)k.Chapter, (long)k.Verse);
            if (command.ExecuteScalar() is byte[] bytes)
            {
                return (k.Chapter, k.Verse, ModuleReader.Utf8(bytes, "verses.text"));
            }
        }
        return null;
    }

    public void Dispose()
    {
        _index?.Dispose();
        if (_ownsTranslation)
        {
            _translation?.Dispose();
        }
    }
}
