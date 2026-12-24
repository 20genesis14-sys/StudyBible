using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StudyBible.App;
using StudyBible.Core;
using StudyBible.Data;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Composition root of the reader UI (Stage 3 M2): typed settings, module catalog, chapter
/// data source, text shaper and the data paths — assembled once in <see cref="Create"/> with
/// explicit new-instances only (no DI container, no reflection: NativeAOT safe). Screens read
/// state and call <see cref="LoadChapterAsync"/>; every layer the settings enable is wired
/// here, so they never build readers or touch UserData keys themselves.
/// </summary>
public sealed class AppServices : IDisposable
{
    private readonly UserData _userData;
    private readonly string? _cacheDirectory;
    private readonly string? _requestedReadingModuleId;
    private ModuleChapterDataSource _chapterSource;
    private bool _sourceBuilt;
    private string? _interlinearModule;
    private bool _interlinearModuleResolved;
    private IReadOnlyList<CatalogModule>? _tokenisedModules;
    private IReadOnlyDictionary<string, IReadOnlyCollection<string>>? _tokenCoverage;
    private bool _disposed;

    private AppServices(
        string dataDirectory,
        string userDataPath,
        UserData userData,
        ReaderSettingsStore settingsStore,
        ModuleCatalog catalog,
        ITextShaper shaper,
        string? cacheDirectory,
        string? requestedReadingModuleId)
    {
        DataDirectory = dataDirectory;
        UserDataPath = userDataPath;
        ModulesDirectory = AppPaths.ModulesDirectory(dataDirectory);
        _userData = userData;
        _cacheDirectory = cacheDirectory;
        _requestedReadingModuleId = requestedReadingModuleId;
        SettingsStore = settingsStore;
        Catalog = catalog;
        Shaper = shaper;
        Registry = new ContributionRegistry();
        Pipeline = new ChapterDataPipeline(Registry);
        Pipeline.RegisterLayer(new ChapterLayer(), order: 0);
        Pipeline.RegisterLayer(new XrefsLayer(), order: 10);
        Pipeline.RegisterLayer(new CompareLayer(), order: 20);
        _chapterSource = new ModuleChapterDataSource(null, new ModuleLayerDataSource(null, null));
        SaveOrApply(SettingsStore.Load());
    }

    /// <summary>
    /// Build the whole UI service graph over one data directory: userdata.db (created when
    /// absent), the modules catalog and the chapter source over the chosen reading module.
    /// </summary>
    public static AppServices Create(
        string? dataDirectory = null,
        string? userDataPath = null,
        ITextShaper? shaper = null,
        string? readingModuleId = null)
    {
        var data = AppPaths.DataDirectory(dataDirectory);
        var userDataPathResolved = userDataPath is null
            ? AppPaths.UserDataPath(data)
            : System.IO.Path.GetFullPath(userDataPath);
        var userData = UserData.Open(userDataPathResolved);
        var store = new ReaderSettingsStore(userData);
        // The scan opens every module, so it already trims the unpacked cache to the stored budget.
        var catalog = ModuleCatalog.Scan(AppPaths.ModulesDirectory(data), null, store.Load().ModuleCacheBytes);
        return new AppServices(data, userDataPathResolved, userData, store, catalog,
            shaper ?? new AwAuiTextShaper(), null, readingModuleId);
    }

    public string DataDirectory { get; }
    public string ModulesDirectory { get; }
    public string UserDataPath { get; }
    public ReaderSettingsStore SettingsStore { get; }
    public ModuleCatalog Catalog { get; private set; }

    /// <summary>Cache directory of unpacked modules; the default sits inside the modules directory.</summary>
    public string CacheDirectory =>
        _cacheDirectory ?? System.IO.Path.Combine(ModulesDirectory, ".sbcache");

    /// <summary>
    /// Text shaper handed to <see cref="Create"/> unchanged — any ITextShaper is accepted,
    /// null falls back to the AwAUI adapter (<see cref="AwAuiTextShaper"/>).
    /// </summary>
    public ITextShaper Shaper { get; }

    /// <summary>Contribution registry of layers/panes/actions (single registration point).</summary>
    public ContributionRegistry Registry { get; }

    /// <summary>Chapter data pipeline: one batched read per distinct need per chapter.</summary>
    public ChapterDataPipeline Pipeline { get; }

    /// <summary>Current data source: "chapter" over the reading module, xrefs over the xref module.</summary>
    public IChapterDataSource ChapterSource => _chapterSource;

    /// <summary>Layer typeIds enabled by the current settings, in registration order.</summary>
    public IReadOnlyList<string> ActiveLayerIds { get; private set; } = Array.Empty<string>();

    /// <summary>
    /// Meta key of the reading workspace document in userdata.db (ADR 0034/0037, oracle
    /// parity: the Flutter oracle keeps the workspace stack under its own record, separate
    /// from the settings document, so no settings key changes shape).
    /// </summary>
    public const string WorkspaceMetaKey = "reader_workspace";

    /// <summary>Load the reading workspace document (empty workspace when absent or broken).</summary>
    public ReaderWorkspace LoadWorkspace() =>
        ReaderWorkspace.Deserialize(_userData.MetaGet(WorkspaceMetaKey));

    /// <summary>Persist the reading workspace document.</summary>
    public void SaveWorkspace(ReaderWorkspace workspace)
    {
        if (workspace is null)
        {
            throw new ArgumentNullException(nameof(workspace));
        }
        _userData.MetaSet(WorkspaceMetaKey, workspace.Serialize());
    }

    /// <summary>Snapshot of the stored settings; the UI state reads this.</summary>
    public ReaderSettings Settings { get; private set; } = ReaderSettings.Default;

    /// <summary>Module id the reading flow is read from, null when the catalog is empty.</summary>
    public string? ReadingModuleId { get; private set; }

    /// <summary>Module id the xrefs layer reads from, null when none is selected or present.</summary>
    public string? XrefModuleId { get; private set; }

    /// <summary>
    /// Open the interlinear feed of one chapter: the tokenised words of the module resolved
    /// for the chapter's book (see <see cref="InterlinearModuleIdFor"/>) plus the verse text
    /// of <paramref name="translation"/> (the chapter the reading flow already loaded, so the
    /// tiers say the same words). The caller owns the returned feed and disposes it; the
    /// feed holds its own module handle and nothing of this service, so a settings change
    /// never pulls data out from under it.
    /// </summary>
    public InterlinearFeed? OpenInterlinear(ChapterRef chapter, Chapter? translation = null)
    {
        if (ResolveInterlinearModuleId(chapter.Book) is not { } moduleId
            || Catalog.Find(moduleId) is not { } module)
        {
            return null;
        }
        return InterlinearFeed.Open(module.Path, chapter.Book, checked((ushort)chapter.Chapter), translation, _cacheDirectory, CacheBudgetBytes);
    }

    /// <summary>
    /// Catalog modules carrying tokens and alignment — the originals the interlinear can read.
    /// The list is built once per catalog (each module is opened once) so the settings picker
    /// never re-opens modules while it builds.
    /// </summary>
    public IReadOnlyList<CatalogModule> TokenisedModules
    {
        get
        {
            EnsureTokenisedScan();
            return _tokenisedModules!;
        }
    }

    /// <summary>
    /// Coverage-blind probe of the originals module, resolved on first read of this
    /// property: the first catalog module (catalog order is module id order) that
    /// carries token rows and alignment, kind "interlinear" tried before kind "bible" —
    /// or the user's configured pick. This is the fallback the absent notice names; the
    /// resolution the reading flow actually reads is per book, see
    /// <see cref="InterlinearModuleIdFor"/>. A
    /// module counts only when its tokens are real (see <see cref="HasInterlinearRows"/>) —
    /// bible translations such as engbsb keep an empty tokens table, and a schema-only probe
    /// picked one of them and left the interlinear without originals (docs/OPEN-QUESTIONS.md
    /// 102). Without a kind "interlinear" module the pick is any bible module with token
    /// rows, so a full data directory can still resolve to a tokenised translation rather than
    /// a source text: the settings slot of docs/OPEN-QUESTIONS.md 102 makes the choice the user's.
    /// </summary>
    public string? InterlinearModuleId
    {
        get
        {
            if (!_interlinearModuleResolved)
            {
                _interlinearModule = ResolveInterlinearModuleId();
                _interlinearModuleResolved = true;
            }
            return _interlinearModule;
        }
    }

    private string? ResolveInterlinearModuleId() => ResolveInterlinearModuleId(null);

    /// <summary>
    /// Originals module the interlinear reads for one open book: the user's configured
    /// pick first (OQ 102), then the first tokenised module (kind "interlinear" before
    /// kind "bible", catalog order inside a kind) that really carries token rows for
    /// <paramref name="book"/>, and — when no module covers it — the plain first tokenised
    /// module, so the absent notice can still name one. Null when the catalog has no
    /// tokenised module at all. This is the id the feed key of the reading screen carries,
    /// so a rescan that changes the resolution rebuilds the feed instead of reusing it.
    /// </summary>
    public string? InterlinearModuleIdFor(string book) => ResolveInterlinearModuleId(book);

    /// <summary>
    /// Resolution of the originals module, optionally for one book: the user's pick first,
    /// then the first tokenised module (kind "interlinear" before kind "bible", catalog order
    /// inside a kind) that really carries token rows for that book, and — when no module covers
    /// it — the plain first tokenised module, so the feed can still name it in the absent
    /// notice. The per-book step is what a mixed set needs: ru_rlob covers 31 books only, so
    /// with oshb/ugnt installed ISA must resolve to oshb and JHN to a module that carries it,
    /// never to the first tokenised module of the catalog (docs/OPEN-QUESTIONS.md 153).
    /// </summary>
    private string? ResolveInterlinearModuleId(string? book)
    {
        // The user's pick (originals module of the settings, OQ 102) wins over the probe
        // whenever the catalog carries it and it really holds tokens with alignment.
        string configured = Settings.InterlinearModule;
        if (configured.Length > 0 && TokenisedModules.Any(m => string.Equals(m.Id, configured, StringComparison.Ordinal)))
        {
            return configured;
        }
        if (book is not null)
        {
            string? covering = ProbeTokenised(module => TokenCoverageCover(module, book));
            if (covering is not null)
            {
                return covering;
            }
        }
        return ProbeTokenised(null);
    }

    private string? ProbeTokenised(Func<CatalogModule, bool>? extra)
    {
        foreach (var kind in new[] { "interlinear", "bible" })
        {
            foreach (var module in TokenisedModules)
            {
                if (!string.Equals(module.Kind, kind, StringComparison.Ordinal))
                {
                    continue;
                }
                if (extra is null || extra(module))
                {
                    return module.Id;
                }
            }
        }
        return null;
    }

    private bool TokenCoverageCover(CatalogModule module, string book)
    {
        EnsureTokenisedScan();
        return _tokenCoverage!.TryGetValue(module.Id, out var books) && books.Contains(book);
    }

    /// <summary>
    /// One scan of the catalog for tokenised modules (the settings picker list) plus the set
    /// of books each really carries token rows for — read in the same open of the module, so
    /// the per-book probe of the interlinear resolution never re-opens a module file.
    /// </summary>
    private void EnsureTokenisedScan()
    {
        if (_tokenisedModules is not null)
        {
            return;
        }
        var list = new List<CatalogModule>();
        var coverage = new Dictionary<string, IReadOnlyCollection<string>>(StringComparer.Ordinal);
        foreach (var module in Catalog.Modules)
        {
            if (ProbeTokenisedBooks(module) is { } books)
            {
                list.Add(module);
                coverage[module.Id] = books;
            }
        }
        _tokenisedModules = list;
        _tokenCoverage = coverage;
    }

    // Books with real token rows of one module, or null when the module is no tokenised
    // original at all (no tokens/alignment or every token table empty — engbsb ships an
    // empty tokens table, see docs/OPEN-QUESTIONS.md 102). The effective table is the one
    // ReadTokens reads: token_pack wins over tokens when the pack carries rows.
    private HashSet<string>? ProbeTokenisedBooks(CatalogModule module)
    {
        try
        {
            using var reader = ModuleReader.Open(module.Path, _cacheDirectory, CacheBudgetBytes);
            if (!reader.HasTokens || !reader.HasAlignment || !HasTokenRows(reader))
            {
                return null;
            }
            var table = reader.HasTokenPack ? "token_pack" : "tokens";
            var codes = new Dictionary<long, string>();
            foreach (var book in reader.Books)
            {
                codes[book.BookId] = book.Code;
            }
            var set = new HashSet<string>(StringComparer.Ordinal);
            using var command = reader.CreateQuery("SELECT DISTINCT book_id FROM " + table);
            using var rows = command.ExecuteReader();
            while (rows.Read())
            {
                if (codes.TryGetValue(rows.GetInt64(0), out var code))
                {
                    set.Add(code);
                }
            }
            return set;
        }
        catch (Exception e) when (e is ModuleException or System.IO.IOException
            or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // A module can ship an empty tokens/token_pack table (engbsb does): the interlinear
    // probe and the settings picker only take modules that really carry word rows.
    private static bool HasTokenRows(ModuleReader reader)
    {
        foreach (var table in new[] { "tokens", "token_pack" })
        {
            try
            {
                using var command = reader.CreateQuery("SELECT 1 FROM " + table + " LIMIT 1");
                if (command.ExecuteScalar() is not (null or DBNull))
                {
                    return true;
                }
            }
            catch (Exception e) when (e is ModuleException or System.Data.Common.DbException)
            {
            }
        }
        return false;
    }

    /// <summary>
    /// Layer typeIds for a settings snapshot: "chapter" always, then the layers the user
    /// enabled. Layers with no registered implementation yet (footnotes/strong's in this
    /// milestone) are not listed, so the pipeline never queries for them.
    /// </summary>
    public static IReadOnlyList<string> LayerIdsFor(ReaderSettings settings)
    {
        var normalized = (settings ?? ReaderSettings.Default).Normalized();
        var ids = new List<string> { LayerIds.Chapter };
        if (normalized.Layers.Xrefs)
        {
            ids.Add(LayerIds.Xrefs);
        }
        if (normalized.Layers.Compare)
        {
            ids.Add(LayerIds.Compare);
        }
        return ids;
    }

    /// <summary>Persist settings and rewire the source when the chosen modules changed.</summary>
    public void SaveSettings(ReaderSettings settings)
    {
        var normalized = (settings ?? ReaderSettings.Default).Normalized();
        SettingsStore.Save(normalized);
        SaveOrApply(normalized);
        ApplyCacheBudget();
    }

    /// <summary>
    /// Re-scan the modules directory after an import or removal: a new module appears in the
    /// catalog, a replaced one is re-read through a fresh chapter source, and the cache is
    /// trimmed to the stored budget.
    /// </summary>
    public void RescanCatalog()
    {
        Catalog = ModuleCatalog.Scan(ModulesDirectory, _cacheDirectory, CacheBudgetBytes);
        _tokenisedModules = null;
        _tokenCoverage = null;
        _interlinearModuleResolved = false;
        SaveOrApply(Settings, forceRebuild: true);
        ApplyCacheBudget();
    }

    /// <summary>
    /// Re-link the live records of userdata.db to the installed modules of the catalog
    /// (<see cref="UserData.Relink"/>), resolving each module id through a fresh reading of
    /// the module file. Modules the catalog does not know leave their records skipped.
    /// </summary>
    public RelinkStats RelinkEntries()
    {
        var opened = new List<ModuleRelinkSource>();
        try
        {
            return _userData.Relink(id =>
            {
                if (Catalog.Find(id) is not { } module)
                {
                    return null;
                }
                var source = ModuleRelinkSource.Open(module.Path, _cacheDirectory, CacheBudgetBytes);
                if (source is not null)
                {
                    opened.Add(source);
                }
                return source;
            });
        }
        finally
        {
            foreach (var source in opened)
            {
                source.Dispose();
            }
        }
    }

    /// <summary>Re-read settings from userdata.db (another process may have written them).</summary>
    public void ReloadSettings() => SaveOrApply(SettingsStore.Load());

    /// <summary>Reading plans of the embedded plans.json (OQ 94); empty when the document is missing.</summary>
    public IReadOnlyList<ReadingPlan> ReadingPlans => PlanLibrary.Plans;

    /// <summary>The active plan of the settings, null when none is chosen or the id is unknown.</summary>
    public ReadingPlan? ActivePlan()
    {
        string id = Settings.ActivePlan;
        if (id.Length == 0)
        {
            return null;
        }
        foreach (var plan in PlanLibrary.Plans)
        {
            if (string.Equals(plan.Id, id, StringComparison.Ordinal))
            {
                return plan;
            }
        }
        return null;
    }

    /// <summary>Verse-of-the-day schedule entry of a date, null when the schedule has none.</summary>
    public DailyVerse? DailyVerseFor(DateOnly date) => PlanLibrary.DailyFor(date);

    /// <summary>
    /// Plain text of one verse read from the active translation (OQ 94): the verse-of-the-day
    /// card shows the real text of the module the user reads, never a bundled string. Null when
    /// the module, the chapter or the verse is unavailable — the card then shows the reference only.
    /// </summary>
    public string? VerseTextOfActiveModule(string bookCode, int chapter, int verse)
    {
        if (ReadingModuleId is null || Catalog.Find(ReadingModuleId) is not { } module)
        {
            return null;
        }
        if (verse < 1 || verse > ushort.MaxValue || chapter < 1 || chapter > ushort.MaxValue)
        {
            return null;
        }
        try
        {
            using var reader = ModuleReader.Open(module.Path, _cacheDirectory, Settings.ModuleCacheBytes);
            var text = reader.ReadChapter(bookCode, (ushort)chapter)?.VerseText((ushort)verse);
            return text is null ? null : text.Trim();
        }
        catch (Exception e) when (e is ModuleException or System.IO.IOException
            or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>
    /// Pseudo-module of the read-progress records (oracle: apps/studybible-flutter/rust
    /// src/api/userdata.rs PROGRESS_MODULE): the records live in userdata.db next to real
    /// bookmarks and carry the chapter mark the Flutter app writes.
    /// </summary>
    public const string ProgressModule = "*";

    /// <summary>Text of a "chapter read" record of the progress pseudo-module.</summary>
    public const string ReadTag = "read";

    /// <summary>
    /// Chapters marked read in userdata.db (OQ 94 tails; oracle: progress_load): the "read"
    /// highlight records of the pseudo-module "*" as "BOOK:chapter" keys. A verse-0 record is a
    /// whole chapter; the last-verse records of the same module are not chapter marks.
    /// </summary>
    public IReadOnlySet<string> ReadChapters()
    {
        var read = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in _userData.Entries(UserKind.Highlight, ProgressModule))
        {
            if (entry.Verse == 0 && entry.Book.Length > 0
                && string.Equals(entry.Text, ReadTag, StringComparison.Ordinal))
            {
                read.Add(PlanProgress.ChapterKey(entry.Book, entry.Chapter));
            }
        }
        return read;
    }

    /// <summary>
    /// Mark one chapter read (oracle: progress_mark_read); a second mark of the same chapter
    /// writes nothing. Returns true when a record was added.
    /// </summary>
    public bool MarkChapterRead(string book, int chapter)
    {
        if (book.Length == 0 || chapter < 1 || chapter > ushort.MaxValue
            || !BookCode.TryCreate(book, out var code))
        {
            return false;
        }
        if (ReadChapters().Contains(PlanProgress.ChapterKey(book, chapter)))
        {
            return false;
        }
        _userData.Add(UserKind.Highlight, ProgressModule, code, (ushort)chapter, 0, ReadTag, string.Empty);
        return true;
    }

    /// <summary>Mark every chapter of a plan day read; returns how many records were new.</summary>
    public int MarkChaptersRead(IReadOnlyList<PlanReading> day)
    {
        int marked = 0;
        foreach (var reading in day)
        {
            for (int chapter = reading.From; chapter <= reading.To; chapter++)
            {
                if (MarkChapterRead(reading.Book, chapter))
                {
                    marked++;
                }
            }
        }
        return marked;
    }

    /// <summary>Every chapter-history entry of userdata.db, newest first (the full history screen).</summary>
    public IReadOnlyList<UserEntry> ReadingHistory() => ReadingHistory(int.MaxValue);

    /// <summary>
    /// Installed readable translation with this id, null when the catalog does not carry it or
    /// it is not a bible module with books (the same test <see cref="ReaderShell.Translations"/>
    /// applies, so a layer or dictionary module never counts as a translation).
    /// </summary>
    public string? TranslationModuleId(string? moduleId)
    {
        if (string.IsNullOrEmpty(moduleId) || Catalog.Find(moduleId) is not { } module)
        {
            return null;
        }
        return string.Equals(module.Kind, ReaderShell.BibleKind, StringComparison.Ordinal) && module.Books.Count > 0
            ? module.Id
            : null;
    }

    /// <summary>
    /// Module a history row opens in (oracle: history_screen.dart passes `e.module` to the
    /// reading screen): the module the entry was recorded in when that translation is installed,
    /// else the current reading module — a history entry of a removed translation still opens its
    /// chapter in what the reader has now instead of leaving the screen broken.
    /// </summary>
    public string HistoryEntryModule(string? entryModule) =>
        TranslationModuleId(entryModule) ?? ReadingModuleId ?? string.Empty;

    /// <summary>
    /// Port of the oracle's history.touch (state.dart:840): one hist record per
    /// (module, book, chapter) — the real chapter and the verse the chapter opened at,
    /// an empty context. A repeat opening of the same chapter replaces the older record,
    /// so the fresh copy lands newest and ReadingHistory stays a recency list.
    /// </summary>
    public void TouchChapterHistory(string module, string book, int chapter, int verse = 0)
    {
        if (string.IsNullOrEmpty(module) || !BookCode.TryCreate(book, out _) || chapter < 1 || chapter > ushort.MaxValue)
        {
            return;
        }
        PushHistory(module, book, "hist", string.Empty,
            e => e.Text == "hist" && e.Module == module && e.Book == book && e.Chapter == chapter,
            chapter, Math.Clamp(verse, 0, ushort.MaxValue));
    }

    /// <summary>
    /// Port of the oracle's history.touchSearch (state.dart:863): one hist:search record per
    /// distinct query — module "search", book SRH, chapter/verse 0, the query in context.
    /// An earlier record of the same query is replaced so the fresh copy lands newest.
    /// </summary>
    public void TouchSearchHistory(string query)
    {
        var q = (query ?? string.Empty).Trim();
        if (q.Length == 0)
        {
            return;
        }
        PushHistory("search", "SRH", "hist:search", q,
            e => e.Text == "hist:search" && e.Context == q);
    }

    /// <summary>
    /// Port of the oracle's history.touchDict (state.dart:852): module "lexicon", book LEX,
    /// context "{strong}|{word}"; dedupe keyed on the strong number alone, like the oracle.
    /// </summary>
    public void TouchDictHistory(string strong, string word)
    {
        if (string.IsNullOrEmpty(strong))
        {
            return;
        }
        PushHistory("lexicon", "LEX", "hist:dict", strong + "|" + (word ?? string.Empty),
            e => e.Text == "hist:dict" && e.Context.Split('|')[0] == strong);
    }

    /// <summary>All live history-kind records, unfiltered — the raw surface the touch writes land in.</summary>
    public IReadOnlyList<UserEntry> HistoryEntries() => _userData.Entries(UserKind.History);

    // Shared replace-then-insert of the oracle's ReadingHistory._push: same-kind records that
    // match are deleted first, then the fresh entry goes in with the current timestamp.
    private void PushHistory(string module, string book, string text, string context, Func<UserEntry, bool> same,
        int chapter = 0, int verse = 0)
    {
        // Composite read-modify-write: UserData methods serialize on the instance monitor
        // (MethodImpl Synchronized — the search debounce timer touches history off the UI
        // thread), so locking the instance itself keeps the dedupe-then-insert atomic
        // against concurrent touches on the same monitor.
        lock (_userData)
        {
            var entries = _userData.Entries(UserKind.History);
            foreach (var entry in entries)
            {
                if (same(entry))
                {
                    _userData.Remove(entry.Id);
                }
            }
            _userData.Add(UserKind.History, module, BookCode.Create(book), (ushort)chapter, (ushort)verse, text, context);
        }
    }

    /// <summary>
    /// Most recent chapter-history entries of userdata.db (OQ 94): kind hist with the chapter
    /// payload the Flutter app writes (text "hist"), newest first. The SQL ordering of
    /// UserData.Entries is positional, so the recency sort happens here.
    /// </summary>
    public IReadOnlyList<UserEntry> ReadingHistory(int count)
    {
        var entries = _userData.Entries(UserKind.History);
        var list = new List<UserEntry>();
        foreach (var entry in entries)
        {
            if (!string.Equals(entry.Text, "hist", StringComparison.Ordinal))
            {
                continue;
            }
            list.Add(entry);
        }
        list.Sort(static (a, b) => b.Created.CompareTo(a.Created));
        return list.Count <= count ? list : list.GetRange(0, count);
    }

    /// <summary>Load one chapter with the layers the current settings enable.</summary>
    public Task<ChapterData> LoadChapterAsync(ChapterRef chapter, CancellationToken ct = default) =>
        Pipeline.LoadAsync(chapter, ActiveLayerIds, ChapterSource, ct);

    /// <summary>Load one chapter with an explicit layer list (a saved layout or a preview).</summary>
    public Task<ChapterData> LoadChapterAsync(ChapterRef chapter, IReadOnlyList<string> layerIds, CancellationToken ct) =>
        Pipeline.LoadAsync(chapter, layerIds, ChapterSource, ct);


    // ------------------------------------------------------------ user records (Stage 4 M3)

    /// <summary>
    /// Live user records (hl, note, mark, tag) of one chapter in one module — the read side
    /// of the oracle's entries_chapter (userdata.rs): highlight painting, verse markers and
    /// the note dialog all read through here, never straight at UserData.
    /// </summary>
    public IReadOnlyList<UserEntry> ChapterEntries(string module, string book, int chapter)
    {
        if (string.IsNullOrEmpty(module) || !BookCode.TryCreate(book, out var code) || chapter < 1 || chapter > ushort.MaxValue)
        {
            return Array.Empty<UserEntry>();
        }
        return _userData.EntriesForChapter(module, code, (ushort)chapter);
    }

    /// <summary>User-facing records of one kind across all modules (oracle entries_list + the real() filter of bookmarks_screen).</summary>
    public IReadOnlyList<UserEntry> UserEntriesOf(UserKind kind)
    {
        var list = new List<UserEntry>();
        foreach (var entry in _userData.Entries(kind))
        {
            if (UserEntries.IsUserEntry(entry))
            {
                list.Add(entry);
            }
        }
        return list;
    }

    /// <summary>
    /// Write a user record the way the oracle's entry_add does (userdata.rs): the anchor verse
    /// carries the versification and module identity of the writing module plus the canonical
    /// org range, so a later relink can re-anchor the record after a module update. Records of
    /// pseudo-modules and free notes (empty module or book) skip the binding, exactly like the
    /// oracle's skip_bind. Returns the record id; empty when the book code is not a book.
    /// </summary>
    public string AddUserEntry(UserKind kind, string module, string book, int chapter, int verse,
        string text, string context, string frag = "", long? created = null)
    {
        // Free records of the oracle (module '', book '' — free notes of the entries screen)
        // anchor nowhere: the default BookCode writes the empty book the oracle rows carry,
        // while a present book must still be a real code.
        bool freeAnchor = string.IsNullOrEmpty(book);
        BookCode code = default;
        if (!freeAnchor)
        {
            string bookCode = book.Length >= 3 ? book.Substring(0, 3) : book;
            if (!BookCode.TryCreate(bookCode, out code))
            {
                return string.Empty;
            }
        }
        var bind = new UserBind();
        bool free = string.IsNullOrEmpty(module) || string.IsNullOrEmpty(book)
            || string.Equals(module, "*", StringComparison.Ordinal)
            || string.Equals(module, "settings", StringComparison.Ordinal);
        if (!free && Catalog.Find(module) is { } m)
        {
            bind.Vrs = m.Versification ?? string.Empty;
            bind.ModuleVer = m.Version ?? string.Empty;
            if (m.Versification is { Length: > 0 } vrsName && Versification.Builtin(vrsName) is { } vrs
                && chapter >= 1 && verse >= 1
                && UserData.CanonRange(vrs, new VerseKey(code, (ushort)chapter, (ushort)verse)) is { } range)
            {
                bind.CanonFrom = range.From;
                bind.CanonTo = range.To;
            }
        }
        return _userData.AddFrag(kind, module ?? string.Empty, code,
            (ushort)Math.Clamp(chapter, 0, ushort.MaxValue), (ushort)Math.Clamp(verse, 0, ushort.MaxValue),
            text ?? string.Empty, context ?? string.Empty, frag ?? string.Empty, bind, created);
    }

    /// <summary>Update the text of a user record (note body, bookmark caption, highlight colour).</summary>
    public bool UpdateUserEntry(string id, string text) =>
        id.Length > 0 && _userData.Update(id, text ?? string.Empty);

    /// <summary>Tombstone a user record; the row stays for archive merge, like the oracle.</summary>
    public bool RemoveUserEntry(string id) => id.Length > 0 && _userData.Remove(id);

    /// <summary>
    /// Cross-cutting history feed of the oracle's history_screen (state.dart ReadingHistory.load):
    /// every live hist-kind record whose text starts with "hist" — chapters, Strong's lookups and
    /// search queries in one tape, newest update first.
    /// </summary>
    public IReadOnlyList<UserEntry> HistoryFeed()
    {
        var list = new List<UserEntry>();
        foreach (var entry in _userData.Entries(UserKind.History))
        {
            if (entry.Text.StartsWith("hist", StringComparison.Ordinal))
            {
                list.Add(entry);
            }
        }
        list.Sort(static (a, b) => b.Updated.CompareTo(a.Updated));
        return list;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _chapterSource.Dispose();
        _userData.Dispose();
    }

    private void SaveOrApply(ReaderSettings settings, bool forceRebuild = false)
    {
        Settings = settings;
        _interlinearModuleResolved = false;
        ActiveLayerIds = LayerIdsFor(settings);
        var readingId = ResolveReadingModuleId(settings);
        var xrefId = settings.XrefModule.Length > 0 && Catalog.Find(settings.XrefModule) is not null
            ? settings.XrefModule
            : null;
        if (_sourceBuilt && !forceRebuild
            && string.Equals(readingId, ReadingModuleId, StringComparison.Ordinal)
            && string.Equals(xrefId, XrefModuleId, StringComparison.Ordinal))
        {
            return;
        }
        ReadingModuleId = readingId;
        XrefModuleId = xrefId;
        var readingModule = OpenModule(readingId);
        var xrefModule = OpenModule(xrefId);
        var previous = _chapterSource;
        // Swap first, retire after: the old source keeps its readers alive until every
        // load it already started has finished, so an in-flight chapter read on a
        // background thread never sees a disposed connection.
        _chapterSource = new ModuleChapterDataSource(readingModule, new ModuleLayerDataSource(xrefModule, null), () => xrefModule?.Dispose());
        _sourceBuilt = true;
        previous.Dispose();
    }

    private string? ResolveReadingModuleId(ReaderSettings settings)
    {
        if (_requestedReadingModuleId is not null && Catalog.Find(_requestedReadingModuleId) is not null)
        {
            return _requestedReadingModuleId;
        }
        if (Catalog.Find(settings.Position.Module) is not null)
        {
            return settings.Position.Module;
        }
        if (Catalog.Find("russyn") is not null)
        {
            return "russyn";
        }
        return Catalog.Modules.FirstOrDefault()?.Id;
    }

    private ModuleReader? OpenModule(string? id)
    {
        if (id is null || Catalog.Find(id) is not { } module)
        {
            return null;
        }
        return ModuleReader.Open(module.Path, _cacheDirectory, CacheBudgetBytes);
    }

    /// <summary>Disk budget the settings allow the unpacked-module cache (moduleCacheMb).</summary>
    private long CacheBudgetBytes => Settings.ModuleCacheBytes;

    /// <summary>Trim the unpacked-module cache to the budget the settings carry (moduleCacheMb).</summary>
    private void ApplyCacheBudget() => ModuleCache.Evict(CacheDirectory, CacheBudgetBytes);
}

/// <summary>Stable layer typeIds (eternal: saved layouts reference them).</summary>
public static class LayerIds
{
    public const string Chapter = "layer.chapter";
    public const string Xrefs = "layer.xrefs";
    public const string Compare = "layer.compare";
}
