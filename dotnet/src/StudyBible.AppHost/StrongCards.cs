using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

/// <summary>A card request stored by a host screen: the tap payload plus the module that scopes it.</summary>
internal sealed record StrongCardReq(string Strong, string Word, string Attrs);

/// <summary>One loaded card body: the extended step-lexicon sections and the classic article.</summary>
internal sealed record StrongCardData(
    StrongArticle? Article,
    IReadOnlyList<StrongLexEntry> Entries,
    IReadOnlyList<StrongMorphEntry> Morphs);

/// <summary>Data load behind the Strong card: the classic lookup is cached per data directory,
/// the extended step lexicon is opened per card (readers owned and disposed there).</summary>
internal static class StrongCards
{
    private static readonly object Gate = new();
    private static IStrongDictionary? _classic;
    private static string _classicSource = string.Empty;

    /// <summary>The first normalized code of a strong string — the «All occurrences» query (oracle findCode).</summary>
    public static string? FirstCode(string strong) => StrongDictionaryService.FirstNormalizedCode(strong);

    /// <summary>
    /// Route of the «All occurrences» tap: the search screen with the first normalized code
    /// in the q parameter (StudyBibleRoutes.SearchPath, kept literal here because this file is
    /// linked into the tests without the router table).
    /// </summary>
    public static string SearchLocation(string strong) =>
        "/search?q=" + Uri.EscapeDataString(FirstCode(strong) ?? strong.Trim());

    /// <summary>The classic merged article (embedded EN + RU overlay), one-time parse per data directory.</summary>
    public static StrongArticle? Article(AppServices? services, string strong)
    {
        var lexicon = Classic(services?.DataDirectory ?? string.Empty);
        var code = FirstCode(strong);
        return code is null ? null : lexicon.FindCardArticle(code);
    }

    private static IStrongDictionary Classic(string dataDirectory)
    {
        lock (Gate)
        {
            if (_classic is null || !string.Equals(_classicSource, dataDirectory ?? string.Empty, StringComparison.Ordinal))
            {
                _classic = ClassicStrongLexicon.CreateDefault(dataDirectory);
                _classicSource = dataDirectory ?? string.Empty;
            }
            return _classic!;
        }
    }

    /// <summary>The card body load: extended sections when allowed, then the classic article. Never throws.</summary>
    public static StrongCardData Load(AppServices? services, string strong, string attrs, bool extended)
    {
        if (services is null)
        {
            // No services (nothing installed): the embedded English dictionary still answers,
            // exactly like the oracle before the first catalog scan.
            StrongArticle? fallback = null;
            try
            {
                fallback = Article(null, strong);
            }
            catch (Exception)
            {
                fallback = null;
            }
            return new StrongCardData(fallback, Array.Empty<StrongLexEntry>(), Array.Empty<StrongMorphEntry>());
        }
        IReadOnlyList<StrongLexEntry> entries = Array.Empty<StrongLexEntry>();
        IReadOnlyList<StrongMorphEntry> morphs = Array.Empty<StrongMorphEntry>();
        if (extended)
        {
            try
            {
                using var dict = StrongDictionaryService.FromCatalog(
                    services.Catalog, services.DataDirectory, services.CacheDirectory, services.Settings.ModuleCacheBytes);
                entries = dict.LexEntries(strong, AppSettings.Language.Value);
                string codes = AttrValue(attrs, "morph");
                if (codes.Length > 0)
                {
                    morphs = dict.Morph(codes, AppSettings.Language.Value);
                }
            }
            catch (Exception)
            {
                // An unreadable step module or a failing catalog must never take the card down:
                // the body degrades to the classic article, like the oracle without aux modules.
                entries = Array.Empty<StrongLexEntry>();
                morphs = Array.Empty<StrongMorphEntry>();
            }
        }
        StrongArticle? article = null;
        try
        {
            article = Article(services, strong);
        }
        catch (Exception)
        {
            article = null;
        }
        return new StrongCardData(article, entries, morphs);
    }

    /// <summary>The value of an attribute of the tapped word («lemma="…" morph="N-NSM"»).</summary>
    public static string AttrValue(string attrs, string name)
    {
        if (attrs.Length == 0)
        {
            return string.Empty;
        }
        var match = Regex.Match(attrs, name + "=\"([^\"]*)\"");
        return match.Success ? match.Groups[1].Value : string.Empty;
    }
}
