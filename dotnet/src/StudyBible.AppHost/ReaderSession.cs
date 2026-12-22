using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using StudyBible.App;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// App-wide reader session (Stage 3 M3): the single AppServices instance the screens read
// modules, settings and position from, plus the AppSettings cells it mirrors. Started once
// from Program before the window mounts; a stored position survives a restart through
// ReaderSettingsStore.
internal static class ReaderSession
{
    private static ReaderShellState? _state;
    private static AppServices? _services;
    private static ReaderWorkspace? _workspace;
    private static bool _forceDark;

    public static AppServices Services => _services
        ?? throw new InvalidOperationException("ReaderSession.Start() has not run");

    public static ReaderShellState State => _state
        ?? throw new InvalidOperationException("ReaderSession.Start() has not run");

    /// <summary>
    /// The reading workspace of the process (ADR 0034/0037): the bounded back/forward stack
    /// and the two logical panes. One instance for the whole shell, outside the widget tree;
    /// every mutation persists into userdata.db so the next launch opens the same stack.
    /// </summary>
    public static ReaderWorkspace Workspace => _workspace
        ?? throw new InvalidOperationException("ReaderSession.Start() has not run");

    // Name profile of the book tiles: Synodal names for the Russian interface, English otherwise.
    public static NameProfile Profile => AppSettings.Language.Value == "ru" ? NameProfile.Synodal : NameProfile.English;

    // Data/native setup can fail on a machine without a data directory; the shell still opens
    // and says so instead of the process dying before the window exists.
    public static string? Failure { get; private set; }

    public static void Start(bool forceDark)
    {
        string dataDirectory = AppPaths.DataDirectory();
        string userDataPath = AppPaths.UserDataPath(dataDirectory);
        bool firstRun = !File.Exists(userDataPath);
        try
        {
            _services = AppServices.Create(dataDirectory, userDataPath);
        }
        catch (Exception e) when (e is ModuleException or IOException or UnauthorizedAccessException)
        {
            Failure = e.Message;
            return;
        }
        _state = new ReaderShellState(_services);
        _workspace = _services.LoadWorkspace();
        _workspace.Changed += static () => SaveWorkspace();
        _forceDark = forceDark;
        // Read-aloud (Stage 4 M5): the shell plays through the platform voice, with the
        // pronunciation dictionary and the dictionary stresses of a Russian chapter.
        TtsHost.Accentor = static () => DictAccentor.Builtin;
        TtsHost.Dictionary = static () => PronounceDict.Base;
        TtsHost.Preferences = static () => _services is null
            ? (ReaderSettings.VoiceEngineAuto, TtsVoiceDefaults.Rate)
            : (_services.Settings.VoiceEngine, _services.Settings.VoiceRate);
        var settings = _services.Settings;
        if (!firstRun)
        {
            AppSettings.Language.Value = settings.Language == UiLanguage.Ru ? "ru" : "en";
            if (!forceDark && settings.Theme != UiTheme.System)
            {
                AppSettings.IsDark.Value = settings.Theme == UiTheme.Dark;
            }
        }
        Mirror(settings);
        SyncReadingModule();
    }

    /// <summary>
    /// Publish a stored settings snapshot into the shell cells the screens read, and bump
    /// <see cref="AppSettings.SettingsRevision"/> so a screen that does not read one of these
    /// cells (the reading screen's font scale) still rebuilds on the change.
    /// </summary>
    public static void Mirror(ReaderSettings settings)
    {
        AppSettings.Theme.Value = settings.Theme;
        AppSettings.FontScale.Value = settings.FontScale;
        AppSettings.ReadingFont.Value = settings.ReadingFont;
        AppSettings.ReaderMode.Value = settings.ReaderMode;
        AppSettings.Layers.Value = settings.Layers;
        AppSettings.XrefModule.Value = settings.XrefModule;
        AppSettings.InterlinearModule.Value = settings.InterlinearModule;
        AppSettings.ParallelModule.Value = settings.CompareModule;
        AppSettings.StudyPaneRatio.Value = settings.StudyPaneRatio;
        ReadingInterlinear.Enabled.Value = settings.Interlinear;
        AppSettings.ModuleCacheMb.Value = settings.ModuleCacheMb;
        AppSettings.SettingsRevision.Value = AppSettings.SettingsRevision.Value + 1;
    }

    /// <summary>Persist the workspace document (one userdata meta key, separate from ui_settings).</summary>
    public static void SaveWorkspace()
    {
        if (_services is not null && _workspace is not null)
        {
            _services.SaveWorkspace(_workspace);
        }
    }

    /// <summary>
    /// Record a reading transition in the workspace stack (oracle workspace.go): the stack
    /// is the short transition memory bounded to 250 entries, a duplicate of the current
    /// position refreshes its pane snapshot instead of writing a transition.
    /// </summary>
    public static void RecordTransition(ReadingPosition position, IReadOnlyDictionary<string, string>? pane = null)
    {
        if (_workspace is null || position.Module.Length == 0 || position.Book.Length == 0)
        {
            return;
        }
        Workspace.Go(WorkspaceLocation.OfVerse(position.Module, position.Book, position.Chapter, position.Verse,
            pane ?? SnapshotOf(_workspace)));
    }

    // Pane snapshot carried by a stack entry (oracle Location.pane): split mode, ratio and the
    // position of the other pane travel with the transition so a returned entry restores the
    // comparison layout of the workspace.
    private static IReadOnlyDictionary<string, string> SnapshotOf(ReaderWorkspace workspace)
    {
        var pane = workspace.Panes[1];
        return new Dictionary<string, string>
        {
            ["split"] = workspace.Split ? "true" : "false",
            ["ratio"] = workspace.SplitRatio.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture),
            ["other"] = string.Join("|", pane.Module, pane.Book,
                pane.Chapter.ToString(System.Globalization.CultureInfo.InvariantCulture),
                pane.Verse.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
    }

    /// <summary>After a catalog rescan (module import): pick up the reading module and refresh the cells.</summary>
    public static void RefreshAfterCatalogChange()
    {
        if (_services is null)
        {
            return;
        }
        SyncReadingModule();
        Mirror(_services.Settings);
    }

    private static void SyncReadingModule()
    {
        string moduleId = Services.ReadingModuleId ?? string.Empty;
        if (moduleId.Length == 0)
        {
            return;
        }
        var module = Services.Catalog.Find(moduleId);
        var position = Services.Settings.Position;
        string book = module is not null && module.Books.Any(b => b.Code == position.Book)
            ? position.Book
            : module is not null && module.Books.Count > 0 ? module.Books[0].Code : AppSettings.BookDefault;
        AppSettings.Translation.Value = moduleId;
        AppSettings.Book.Value = book;
        AppSettings.Chapter.Value = string.Equals(book, position.Book, StringComparison.Ordinal)
            ? position.Chapter
            : AppSettings.ChapterDefault;
    }

    // One place that persists a settings change: the store, AppServices, and the shell cells.
    private static void Save(Func<ReaderSettings, ReaderSettings> change)
    {
        if (_services is null)
        {
            return;
        }
        _services.SaveSettings(change(_services.Settings));
        Mirror(_services.Settings);
    }

    // Persist a chapter open and keep the shell cells in step with the stored position.
    // A user navigation is a workspace transition (ADR 0019/0034, oracle workspace.go); a
    // back/forward step or a synchronized follow of the other pane passes record: false so
    // the cursor move or the follower writes no history entry.
    public static ReadingPosition OpenChapter(string book, int chapter, int verse = 1, bool record = true)
    {
        var position = State.OpenChapter(book, chapter, verse);
        WorkspaceRestore.ApplyPosition(position);
        if (record)
        {
            RecordTransition(position);
            TouchChapterHistory(position);
        }
        return position;
    }

    // Chapter-history write of the oracle's history.touch (state.dart:840): fired on a chapter
    // open or change the user navigated to — never on a scroll (the verse save of SaveVerse
    // does not reach here) and never on a back/forward step or a pane follow, matching the
    // oracle where the touch lands on the reading screen boot and the active-pane chapter change.
    private static void TouchChapterHistory(ReadingPosition position)
    {
        if (_services is not null && position.Module.Length > 0 && position.Book.Length > 0)
        {
            _services.TouchChapterHistory(position.Module, position.Book, position.Chapter, position.Verse);
        }
    }

    /// <summary>
    /// Open a chapter in the translation a history row was recorded in (OQ 94 tails, oracle:
    /// history_screen.dart passes `e.module`): the reading flow switches to that translation when
    /// it is installed and else stays in the current one, then the chapter opens and the position
    /// is stored (<see cref="AppServices.HistoryEntryModule"/> makes the choice).
    /// </summary>
    public static ReadingPosition OpenChapterIn(string? moduleId, string book, int chapter, int verse = 1)
    {
        string resolved = Services.HistoryEntryModule(moduleId);
        if (resolved.Length > 0 && !string.Equals(resolved, Services.ReadingModuleId, StringComparison.Ordinal))
        {
            State.SelectTranslation(resolved);
        }
        var position = State.OpenChapter(book, chapter, verse);
        WorkspaceRestore.ApplyPosition(position);
        RecordTransition(position);
        TouchChapterHistory(position);
        return position;
    }

    // The verse the reader stopped at (scroll end or a verse tap): the Continue card and
    // the next launch resume the same spot, so only the verse cell of the position changes.
    public static ReadingPosition SaveVerse(int verse) => State.SaveVerse(verse);

    // Start reading a chapter before its screen mounts: the chapter grid tap and a committed
    // swipe kick the batch off while the route is still switching, so the reading screen
    // paints the verses on its first frame instead of an empty body (M4 chapter-open budget).
    public static void PreloadChapter(string book, int chapter)
    {
        if (Failure is not null)
        {
            return;
        }
        var task = State.NavigateToAsync(new ChapterRef(book, chapter));
        _ = task.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>
    /// Import a chosen module file (Stage 3 M7): validate, place, rescan the catalog and
    /// re-link the user records, then refresh the shell cells so the module is live in Home
    /// and Reading without a restart.
    /// </summary>
    public static async Task<ModuleImportResult> ImportModuleAsync(string name, Func<Task<Stream>> openRead)
    {
        if (_services is null)
        {
            return new ModuleImportResult(false, string.Empty, string.Empty, false,
                "module: data directory is unavailable");
        }
        var result = await ModuleImporter.ImportAsync(_services, name, openRead).ConfigureAwait(false);
        // A failure after the move (rescan or relink) still leaves the module installed, so
        // the shell cells are re-synced whenever the importer reports a module id.
        if (result.ModuleId.Length > 0)
        {
            RefreshAfterCatalogChange();
        }
        return result;
    }

    public static ReadingPosition SelectTranslation(string moduleId)
    {
        var before = State.Position;
        var position = State.SelectTranslation(moduleId);
        WorkspaceRestore.ApplyPosition(position);
        bool moved = !string.Equals(position.Module, before.Module, StringComparison.Ordinal)
            || !string.Equals(position.Book, before.Book, StringComparison.Ordinal)
            || position.Chapter != before.Chapter;
        if (moved)
        {
            RecordTransition(position);
            TouchChapterHistory(position);
        }
        return position;
    }

    // A book the user picked on the Books screen: it becomes the position at its first
    // chapter, so the Continue card and the rail always show the same place.
    public static void SelectBook(string book) => OpenChapter(book, AppSettings.ChapterDefault);

    public static void SetLanguage(string language)
    {
        string next = string.Equals(language, "ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";
        AppSettings.Language.Value = next;
        Save(s => s with { Language = next == "ru" ? UiLanguage.Ru : UiLanguage.En });
    }

    /// <summary>Switch the reading pane between Reading and Study and persist the choice.</summary>
    public static void SetReaderMode(ReaderMode mode) => Save(s => s with { ReaderMode = mode });

    /// <summary>Parallel translation of the Study panel; empty falls back to the first candidate (OQ 97).</summary>
    public static void SetParallelModule(string moduleId) => Save(s => s with { CompareModule = moduleId ?? string.Empty });

    /// <summary>Share of the reading split the Study pane takes; clamped to 0.25–0.75 (OQ 98).</summary>
    public static void SetStudyPaneRatio(double ratio) =>
        Save(s => s with { StudyPaneRatio = ReaderSettings.ClampStudyPaneRatio(ratio) });

    /// <summary>
    /// Load the layers of the Study panel for one chapter (Stage 3 M5): the cross-reference
    /// layer merged from the shared consensus module into the versification of the translation
    /// being read, plus the verse texts of the parallel translation — one batched read per need.
    /// </summary>
    public static async Task<ChapterData> LoadStudyAsync(ChapterRef chapter, string? parallelModuleId, CancellationToken ct = default)
    {
        var services = Services;
        string readingId = services.ReadingModuleId ?? string.Empty;
        string versification = services.Catalog.Find(readingId)?.Versification ?? string.Empty;
        string? xrefId = StudyModules.XrefModuleId(services.Catalog, services.Settings.XrefModule);
        string? compareId = StudyModules.ParallelModuleId(services.Catalog, readingId, parallelModuleId);
        using var source = new StudyChapterDataSource(services.Catalog, xrefId, compareId, versification);
        return await services.Pipeline.LoadAsync(chapter, StudyLayerIds.Panel, source, ct).ConfigureAwait(false);
    }

    public static void SetTheme(bool dark) => SetUiTheme(dark ? UiTheme.Dark : UiTheme.Light);

    /// <summary>Pick the colour theme; System follows the launch default (--dark stays on).</summary>
    public static void SetUiTheme(UiTheme theme)
    {
        AppSettings.IsDark.Value = theme == UiTheme.System ? _forceDark : theme == UiTheme.Dark;
        Save(s => s with { Theme = theme });
    }

    /// <summary>Family of the verse text; an unknown family rolls back to the default (OQ 96).</summary>
    public static void SetReadingFont(string family) => Save(s => s with { ReadingFont = family ?? string.Empty });

    /// <summary>Interlinear switch of the reading chrome, stored so it survives a restart (OQ 109).</summary>
    public static void SetInterlinear(bool enabled) => Save(s => s with { Interlinear = enabled });

    /// <summary>Reading text size factor, clamped to the settings range so it never rolls back to 1.0.</summary>
    public static void SetFontScale(double scale) =>
        Save(s => s with { FontScale = ReaderSettings.ClampFontScale(scale) });

    /// <summary>Enable or disable one reading-pane layer.</summary>
    public static void SetLayers(ReaderLayerSet layers) => Save(s => s with { Layers = layers });

    /// <summary>Cross-reference module id; empty picks the shared consensus module.</summary>
    public static void SetXrefModule(string moduleId) => Save(s => s with { XrefModule = moduleId ?? string.Empty });

    /// <summary>
    /// Pick the active reading plan (OQ 94); empty clears it. Picking a plan starts it today —
    /// the day index of the Home card is the calendar distance from this date, and picking
    /// another plan or the same one again restarts the count, as the Flutter plan screen does.
    /// </summary>
    public static void SetActivePlan(string planId) => SetActivePlan(planId, null);

    /// <summary>
    /// Pick the active reading plan starting on <paramref name="startDate"/> (OQ 94 tails): a
    /// strict yyyy-mm-dd date starts the count on that day, an empty or broken date starts it
    /// today, as the Flutter plan screen does. Empty id clears the plan and its start date.
    /// </summary>
    public static void SetActivePlan(string planId, string? startDate)
    {
        string id = planId ?? string.Empty;
        string start = id.Length == 0
            ? string.Empty
            : PlanLibrary.StartDateFor(startDate?.Trim(), DateOnly.FromDateTime(DateTime.Now));
        Save(s => s with { ActivePlan = id, PlanStart = start });
    }

    /// <summary>
    /// Move the start date of the active plan (OQ 94 tails). The canonical planStart key takes
    /// only a strict yyyy-mm-dd calendar date (PlanLibrary.IsValidPlanStartDate); a broken date
    /// rolls back to the stored one, the way ReaderSettings.Normalized never lets the document
    /// hold an invalid value.
    /// </summary>
    public static void SetPlanStart(string? date)
    {
        string stored = Services.Settings.PlanStart;
        string next = PlanLibrary.PlanStartAfter(date, stored);
        if (string.Equals(next, stored, StringComparison.Ordinal))
        {
            TouchUi();
            return;
        }
        Save(s => s with { PlanStart = next });
    }

    /// <summary>
    /// Mark a plan day read (OQ 94 tails, oracle: "Отметить день прочитанным"): every chapter of
    /// the day's passages becomes a read record of userdata.db. The settings revision bumps so
    /// screens holding the plan rebuild with the new marks.
    /// </summary>
    public static void MarkDayRead(IReadOnlyList<PlanReading> day)
    {
        Services.MarkChaptersRead(day);
        TouchUi();
    }

    /// <summary>Bump the settings revision so every subscribed screen rebuilds on a screen-local change.</summary>
    public static void TouchUi() => AppSettings.SettingsRevision.Value = AppSettings.SettingsRevision.Value + 1;

    /// <summary>Original-text module of the interlinear; empty runs the automatic probe (OQ 102).</summary>
    public static void SetInterlinearModule(string moduleId) =>
        Save(s => s with { InterlinearModule = moduleId ?? string.Empty });

    /// <summary>Disk budget of the unpacked-module cache in MiB (clamped to the settings range).</summary>
    public static void SetModuleCacheMb(int megabytes) =>
        Save(s => s with { ModuleCacheMb = ReaderSettings.ClampModuleCacheMb(megabytes) });

    /// <summary>Read-aloud engine of the stored settings ("auto" | "system", oracle voiceEngine).</summary>
    public static void SetTtsEngine(string engine) =>
        Save(s => s with { VoiceEngine = ReaderSettings.NormalizeVoiceEngine(engine) });

    /// <summary>Read-aloud speed multiplier, clamped to the oracle range 0.6–1.6 (voiceRate).</summary>
    public static void SetTtsRate(double rate) =>
        Save(s => s with { VoiceRate = ReaderSettings.ClampVoiceRate(rate) });

    public static void ToggleLanguage() => SetLanguage(AppSettings.Language.Value == "ru" ? "en" : "ru");

    public static void ToggleTheme() => SetTheme(!AppSettings.IsDark.Value);

}
