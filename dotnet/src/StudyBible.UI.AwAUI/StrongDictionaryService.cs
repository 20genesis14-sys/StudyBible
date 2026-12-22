using System;
using System.Collections.Generic;
using System.IO;
using StudyBible.Core;
using StudyBible.Data;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Strong dictionary service (Stage 4 M4 part 1): the classic EN+RU article lookup of the
/// oracle lexicon.dart plus the extended step-lexicon entries, morph expansions and LXX
/// equivalents of query_lex_and_entity. Resolution mirrors the oracle: the classic English
/// base is bundled (embedded resource), the Russian overlay is user data at
/// {data}/dictionaries/strongs_ru.json, and the step lexicon module is picked by language —
/// «strongs-step-ru» first for a non-English UI, «strongs-step» first otherwise, each with
/// the other as fallback (find_lex_module). One instance per data directory; the step
/// lexicon reader opens lazily on the first extended lookup and is owned here.
/// </summary>
public sealed class StrongDictionaryService : IDisposable
{
    /// <summary>Module id of the English step lexicon (STEPBible + UBS/CATSS sources).</summary>
    public const string StepModuleId = "strongs-step";

    /// <summary>Module id of the Russian step lexicon overlay.</summary>
    public const string StepRuModuleId = "strongs-step-ru";

    private readonly object _gate = new();
    private readonly string? _dataDirectory;
    private readonly string? _cacheDirectory;
    private readonly long _cacheBudget;
    private string? _stepPath;
    private string? _stepRuPath;
    private ClassicStrongLexicon? _classic;
    private ModuleReader? _stepReader;
    private StrongStepLexicon? _step;
    private ModuleReader? _stepRuReader;
    private StrongStepLexicon? _stepRu;
    private bool _stepTried;
    private bool _stepRuTried;
    private bool _disposed;

    /// <summary>
    /// Service over explicit module paths: <paramref name="stepPath"/>/«stepRuPath» are the
    /// resolved strongs-step/strongs-step-ru files (null when not installed — extended
    /// lookups then answer empty, exactly like the oracle without the aux module).
    /// </summary>
    public StrongDictionaryService(string? dataDirectory, string? stepPath, string? stepRuPath,
        string? cacheDirectory = null, long cacheBudget = 0)
    {
        _dataDirectory = dataDirectory;
        _stepPath = stepPath;
        _stepRuPath = stepRuPath;
        _cacheDirectory = cacheDirectory;
        _cacheBudget = cacheBudget;
    }

    /// <summary>Resolve the step lexicon paths of an installed catalog (null for a missing module).</summary>
    public static StrongDictionaryService FromCatalog(ModuleCatalog catalog, string? dataDirectory,
        string? cacheDirectory = null, long cacheBudget = 0)
    {
        return new StrongDictionaryService(
            dataDirectory,
            catalog.Find(StepModuleId)?.Path,
            catalog.Find(StepRuModuleId)?.Path,
            cacheDirectory,
            cacheBudget);
    }

    /// <summary>Classic merged dictionary (EN base + RU overlay), lazy one-time parse.</summary>
    public IStrongDictionary Classic
    {
        get
        {
            lock (_gate)
            {
                ThrowIfDisposed();
                return _classic ??= ClassicStrongLexicon.CreateDefault(_dataDirectory);
            }
        }
    }

    /// <summary>
    /// Card article of the oracle showStrongCard: the FIRST normalized number of the strong
    /// string, exact key then trailing-letter strip. Null when the dictionary carries no
    /// article — the card shows «Нет статьи … в словаре» then.
    /// </summary>
    public StrongArticle? FindCardArticle(string strong)
    {
        var first = FirstNormalizedCode(strong);
        return first is null ? null : Classic.FindCardArticle(first);
    }

    /// <summary>First normalized code of a possibly multi-number strong string (oracle findCode).</summary>
    public static string? FirstNormalizedCode(string strong)
    {
        var normalized = SearchUiService.NormalizeStrong(strong) ?? strong.Trim();
        if (normalized.Length == 0)
        {
            return null;
        }
        var space = normalized.IndexOf(' ');
        return space < 0 ? normalized : normalized.Substring(0, space);
    }

    /// <summary>
    /// Extended lexicon entries for a strong list in the UI language: the oracle picks
    /// strongs-step-ru first for a non-English UI and strongs-step first otherwise, each
    /// falling back to the other when its module is not installed.
    /// </summary>
    public IReadOnlyList<StrongLexEntry> LexEntries(string strong, string lang)
    {
        return LexiconFor(lang)?.Entries(strong) ?? (IReadOnlyList<StrongLexEntry>)Array.Empty<StrongLexEntry>();
    }

    /// <summary>Morph expansions in the UI language, same module pick as <see cref="LexEntries"/>.</summary>
    public IReadOnlyList<StrongMorphEntry> Morph(string morphCodes, string lang)
    {
        return LexiconFor(lang)?.Morph(morphCodes) ?? (IReadOnlyList<StrongMorphEntry>)Array.Empty<StrongMorphEntry>();
    }

    /// <summary>True when the Russian overlay of the classic dictionary is in effect (attribution).</summary>
    public bool HasRussian => Classic.HasRussian;

    /// <summary>
    /// The ONE lexicon module of the oracle find_lex_module: non-English UI takes
    /// strongs-step-ru when installed, English takes strongs-step (never mixing definitions
    /// of two languages into one answer); each falls back to the other ONLY when its own
    /// module is absent — a file that exists but fails to open answers empty forever,
    /// exactly like the oracle's open_cached failing on every call.
    /// </summary>
    private StrongStepLexicon? LexiconFor(string lang)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            var ruInstalled = _stepRuPath is not null && File.Exists(_stepRuPath);
            var enInstalled = _stepPath is not null && File.Exists(_stepPath);
            var wantRu = !string.Equals(lang, "en", StringComparison.Ordinal);
            if (wantRu && ruInstalled)
            {
                return RuLexicon();
            }
            if (!wantRu && enInstalled)
            {
                return EnLexicon();
            }
            // The module of the UI language is not installed — the oracle's or_else picks
            // the other language's file then, broken or not.
            return wantRu ? EnLexicon() ?? RuLexicon() : RuLexicon() ?? EnLexicon();
        }
    }

    private StrongStepLexicon? EnLexicon()
    {
        if (_step is null && !_stepTried && _stepPath is not null && File.Exists(_stepPath))
        {
            _stepTried = true;
            try
            {
                _stepReader = ModuleReader.Open(_stepPath, _cacheDirectory, _cacheBudget);
                _step = new StrongStepLexicon(_stepReader);
            }
            catch (Exception)
            {
                // A file that exists but fails to open stays broken: the oracle's open_cached
                // fails on every call then, so the answer is empty — never the other language.
                _stepTried = true;
            }
        }
        return _step;
    }

    private StrongStepLexicon? RuLexicon()
    {
        // An unreadable lexicon module must not take the service down — but it is not
        // forgotten either: like the oracle, the broken file keeps answering empty.
        if (_stepRu is null && !_stepRuTried && _stepRuPath is not null && File.Exists(_stepRuPath))
        {
            _stepRuTried = true;
            try
            {
                _stepRuReader = ModuleReader.Open(_stepRuPath, _cacheDirectory, _cacheBudget);
                _stepRu = new StrongStepLexicon(_stepRuReader);
            }
            catch (Exception)
            {
                // Same rule as EnLexicon: a broken file never falls back to the English
                // lexicon — find_lex_module picks the existing file and open fails forever.
                _stepRuTried = true;
            }
        }
        return _stepRu;
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(StrongDictionaryService));
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _stepReader?.Dispose();
            _stepRuReader?.Dispose();
            _stepReader = null;
            _stepRuReader = null;
            _step = null;
            _stepRu = null;
        }
    }
}
