using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AwAUI;
using AwAUI.Controls;
using AwAUI.Platform;
using AwAUI.Router;
using AwAUI.UI;
using StudyBible.App;
using StudyBible.App.Interlinear;
using StudyBible.Core;
using StudyBible.UI.AwAUI;
using UserEntry = StudyBible.Data.UserEntry;
using UserKind = StudyBible.Data.UserKind;

namespace StudyBible.AppHost;

// Reading (Stage 3 M4) and Study (Stage 3 M5): the chapter of the route through ReaderSession
// (the one AppServices in the process) painted as a virtualized verse feed — an ItemsRepeater
// over the verses of the "chapter" layer, so only the rows on screen are laid out. A horizontal
// pan on the panel switches to the neighbouring chapter of the same book and cancels a chapter
// still on its way (ChapterNavigationLoader).
//
// The "Interlinear" switch of the reading chrome (M6) replaces the verse text of each feed row
// with the drawn interlinear verse of that chapter (ReadingInterlinear.cs): the originals with
// their niqqud under the Hebrew verse, the Greek originals below the Greek one, and a word card
// on a tap of an original word. Study keeps its own text feed with the verse panel, so the
// switch lives in the Reading chrome only.
//
// Study mode (M5) keeps the same feed, adds the footnote markers of the chapter model, and opens
// the verse panel — a bottom sheet under 600 CSS px, a right-hand pane above it — with the
// Verse / Footnotes / Parallels / Commentary tabs over the xrefs and compare layers. On desktop
// the verse text is selectable with a mouse or a pen and the selection gets its own bubble;
// a drag that starts on verse text no longer also swipes the chapter (SelectionPanGate).
internal sealed class ReadingScreen : Component
{
    private const string TransformTransition = "transition:transform 220ms cubic-bezier(0.33,1,0.68,1);";

    /// <summary>Share of the reading screen the Study sheet takes under 600 CSS px (design ceiling 0.62).</summary>
    private const double StudySheetRatio = 0.62;

    /// <summary>Width of the selection bubble (design 220–280 px).</summary>
    private const double BubbleWidth = 276;

    /// <summary>Height of the bubble, lifted above the verse the selection sits in.</summary>
    private const double BubbleHeight = 86;

    /// <summary>Pointer travel in CSS px under which a press on a verse still counts as a tap.</summary>
    private const double TapSlop = 6;

    /// <summary>Side padding of a verse line on a wide window, matching .sb-line.</summary>
    private const double LinePadding = 48;

    /// <summary>Side padding of a verse line on a narrow window, matching .sb-line.narrow.</summary>
    private const double NarrowLinePadding = 16;

    /// <summary>Widest verse line, matching .sb-verse max-width: the interlinear is composed for it.</summary>
    private const double MaxLineWidth = 720;

    /// <summary>Height of the narrow-window interlinear switch row above the feed.</summary>
    private const double InterlinearBarHeight = 40;

    private readonly ScrollController _scroll = new();
    private readonly Ref<Element> _panelRef = new();
    private readonly Ref<Element> _screenRef = new();
    private readonly Ref<Element> _splitRef = new();
    private readonly Dictionary<ushort, Ref<Element>> _verseRefs = new();
    // Surface refs of the realized interlinear rows: the word selection no longer rides in the
    // row key (a key change re-realizes the row and drops keyboard focus mid-walk), so a tap
    // repaints the surface in place through these refs instead.
    private readonly Dictionary<ushort, Ref<Element>> _interlinearSurfaces = new();
    private readonly State<int> _wordIndex = new(-1);
    // Keyboard word cursor of the interlinear, kept outside any node closure: the verse rows
    // rebuild on every state change (the word card opening is one), so a closure-local cursor
    // would reset to -1 and the next arrow would jump back to the first word.
    private ushort _wordCursorVerse;
    private int _wordCursorBox = -1;
    private readonly State<ushort> _wordVerse = new((ushort)0);
    private readonly State<List<ReadingRow>> _rows = new(new List<ReadingRow>());
    private readonly State<string?> _error = new((string?)null);
    private readonly State<double> _swipeX = new(0);
    private readonly State<bool> _swipeAnimating = new(false);
    private readonly State<ushort> _studyVerse = new((ushort)0);
    private readonly State<int> _studyTab = new(ReadingStudyPanel.VerseTabIndex);
    private readonly State<ChapterData?> _studyData = new((ChapterData?)null);
    private readonly State<bool> _studyBusy = new(false);
    private readonly State<string> _studyNotice = new(string.Empty);
    private readonly State<bool> _popupOpen = new(false);
    private readonly State<int> _popupColor = new(0);
    // The Strong dictionary card (M4 part 2): request set by the Strong row of the word card.
    private readonly State<StrongCardReq?> _strongCard = new(default(StrongCardReq));
    private readonly PanGestureRecognizer _pan = new()
    {
        Axis = PanAxis.X,
        MaxDistance = (float)ChapterSwipe.StartDistance,
        // AwAUI honours AxisLockRatio only when both axes are allowed; with Axis = X the
        // recognizer rejects |dy| >= |dx| on its own and ChapterSwipe.CanStart holds the
        // 1.5 horizontal dominance of the design start zone.
        AxisLockRatio = (float)ChapterSwipe.StartRatio,
    };

    private Router? _router;
    private InputManager? _input;
    private TextSelection? _selection;
    private long _dividerPointer = -1;
    private double _dividerStartRatio;
    private double _dividerStartX;
    private List<ReadingRow>? _lastRows;
    private List<ReadingRow>? _cacheRows;
    private string _cacheKey = string.Empty;
    private Dictionary<ushort, StudyVerseNotes> _notes = new();
    private readonly ChapterSwipeSession _swipe = new();
    private double _panOriginY;
    private bool _panOriginSet;
    private bool _swipeSuppressed;
    private ushort _selectionVerse;
    private string _selectionText = string.Empty;
      // User records of the open chapter (Stage 4 M3): the hl/note/mark/tag rows of userdata.db
    // for this module and chapter, indexed per verse. _entriesKey tracks the chapter they
    // belong to; every mutation reloads them and bumps the tick so the feed repaints.
    private readonly State<int> _entriesTick = new(0);
    private string _entriesKey = string.Empty;
    private Dictionary<ushort, List<UserEntry>> _verseHighlights = new();
    private readonly Dictionary<ushort, List<UserEntry>> _verseNotes = new();
    private readonly Dictionary<ushort, UserEntry> _verseMarks = new();
    private readonly Dictionary<ushort, UserEntry> _verseTags = new();
    // Highlight record the bubble edits when it was opened from a painted fragment rather
    // than a fresh selection (oracle _fragMenu): colours recolor it, Delete drops its batch.
    private UserEntry? _fragEntry;
    // Note editor overlay state: the verse it writes to, the frag of a fragment note and the
    // three fields (oracle NoteDialog: title + body + the tags of the verse in one dialog).
    private bool _noteOpen;
    private ushort _noteVerse;
    private string _noteFrag = string.Empty;
    private string _noteTitle = string.Empty;
    private string _noteBody = string.Empty;
    private string _noteTags = string.Empty;
    // Whole-verse colour picker of the Study Verse tab (oracle verse menu "Выделить").
    private bool _colorPickOpen;
    // M6 touch selection: endpoint ranges snapshotted while the live selection is alive, so the
      // bubble actions can repaint the selection after the pointer press drops it.
    private readonly List<(Element Element, int Start, int End)> _selectionRanges = new();
    private int _selectedNoteIndex = -1;
    private double _downX;
    private double _downY;
    private bool _pressDown;
    private bool _pressMoved;
    private bool _tapDragged;
    private int _loadSeq;
    private int _studySeq;
    private string _studyKey = string.Empty;
    private int _savedVerse;
    private int _chapterCount;
    private int _chapter = AppSettings.ChapterDefault;
    private string _book = AppSettings.BookDefault;
    private string _translation = AppSettings.TranslationDefault;
    private string _moduleId = string.Empty;
    private readonly ReadingInterlinearFeeds _feeds = new();
    private readonly TtsReadAloud _tts = new();
    private readonly State<int> _interlinearTick = new(0);
    // Two logical reader panes (ADR 0034): the workspace owns both positions and the stack;
    // the second pane is its own virtualized chapter view (ReaderPaneView.cs), and the
    // mapped visible-verse synchronization runs through PaneSync.cs with the latest-request
    // gate below. The panels are only drawn in Reading mode.
    private readonly State<int> _wsTick = new(0);
    private readonly State<string> _paneNotice = new(string.Empty);
    private readonly ReaderPaneView _paneOne;
    private readonly PaneVerseMapper _paneMapper = new(ModuleVersification);
    private readonly PaneSyncGate _syncGate = new();
    private DateTime _syncSuppressUntil;
    private ushort _pendingMainVerse;
    private string _pendingMainBook = string.Empty;
    private int _pendingMainChapter;
    private bool _seekAfterLoad;
    private int _seekAttempts;
    // Main-panel verse seek (ADR 0037, oracle _seekVerseChapter): the same iterate-and-correct
    // loop the second pane runs — the tick state re-fires the step effect until the wanted
    // row is realized or the attempts run out. While the seek is active the scroll-end hook
    // stays silent, so intermediate jumps never overwrite the stored position nor the pane sync.
    private readonly State<int> _mainSeekTick = new(0);
    private bool _mainSeekCommitted;
    private bool _mainSeekSettling;
    private double _mainSeekSettleMaxY;
    private int _mainSeekSettleStable;
    private int _mainSeekSettleTicks;
#if DEBUG
    private int _mainSeekLagTicks;
#endif
    private bool _mainSeekActive;
    private int _mainSeekAttempts;
    private int _mainSeekCorrections;
    private int _mainSeekJumps;
    private ushort _mainWantVerse;
    // The live ItemsRepeater of the reading feed: AwAUI keeps the first-mounted instance alive
    // across rebuilds (later objects of a Build are prop carriers), so the field is refreshed
    // only when the stored one is unmounted — a remount after the empty rows of a chapter swap.
    private ItemsRepeater? _mainRepeater;
#if DEBUG
    // Seek-history evidence hook (STUDYBIBLE_SEEK_HISTORY_DEMO): stages fire one per completed
    // seek — go to the verse, go to verse 5, workspace back, workspace forward.
    private int _histDemoStage;
    private string _histDemoBook = string.Empty;
    private int _histDemoChapter;
    private int _histDemoVerse;
#endif
    private Chapter? _chapterData;
    private string _chapterDataKey = string.Empty;
    private string _interlinearNotice = string.Empty;
    private double _interlinearWidth;
    private WordBox _wordBox;
    private InterlinearWord? _word;
    private bool _narrowBar;

    public ReadingScreen()
    {
        _paneOne = new ReaderPaneView(OnPaneOneVisible);
        if (WorkspaceOrNull() is { } workspace)
        {
            workspace.Changed += OnWorkspaceChanged;
        }
#if DEBUG
        RunPaneDemoHooks();
#endif
        _pan.Started += OnPanStarted;
        _pan.Changed += OnPanChanged;
        _pan.Ended += OnPanEnded;
        _pan.Cancelled += OnPanCancelled;
        _scroll.ScrollEnd += OnVerseScrollEnd;
    }

    protected override void OnUnmount()
    {
        _scroll.ScrollEnd -= OnVerseScrollEnd;
        if (_input is not null) _input.PreviewKeyDown -= OnPreviewKeyDown;
        if (_selection is not null) _selection.SelectionChanged -= OnSelectionChanged;
        _input = null;
        _selection = null;
        DetachPan();
        CloseInterlinear();
        _tts.Dispose();
        _paneOne.Dispose();
        if (WorkspaceOrNull() is { } workspace)
        {
            workspace.Changed -= OnWorkspaceChanged;
        }
    }

    private static bool StudyMode => AppSettings.ReaderMode.Value == ReaderMode.Study;

    protected override Node Build()
    {
        Router router = this.UseRouter();
        _router = router;
        HookEscapeKeys();
        RouteParams route = this.UseRouteParams();
        string translation = this.UseQueryParams().GetString(StudyBibleRoutes.TranslationQuery,
            AppSettings.TranslationDefault) ?? AppSettings.TranslationDefault;
        string book = route.GetString("book", AppSettings.BookDefault) ?? AppSettings.BookDefault;
        if (!int.TryParse(route.GetString("chapter", "1"), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int chapter) || chapter < 1)
        {
            chapter = 1;
        }
        _book = book;
        _chapter = chapter;
        _translation = translation;

        UseEffect(() => BeginChapterLoad(book, chapter, translation), book, chapter, translation);
        // The swipe panel element is rebuilt when the mode switches (Study nests the feed in
        // the split container), so the recognizer is re-attached on every mode change.
        UseEffect(AttachPan, StudyMode);

        // Both viewport cells are read right here: the screen rebuilds on a resize and
        // recomputes the Study feed and panel sizes for the new width and height.
        double viewportWidth = AppSettings.WindowWidth.Value;
        if (viewportWidth <= 0 && Root is { } windowRoot)
        {
            viewportWidth = windowRoot.ViewportSize.Width;
        }
        double viewportHeight = AppSettings.WindowHeight.Value;
        bool narrow = viewportWidth > 0 && viewportWidth < AppSettings.NarrowWindowWidth;
        bool study = StudyMode;
        // Two logical panes (ADR 0034): side by side on a wide window, one visible pane plus
        // the pane selector on a narrow one; both positions live in the workspace.
        var workspace = WorkspaceOrNull();
        _ = _wsTick.Value;
        bool split = workspace is not null && workspace.Split && !study;
        int activePane = workspace?.ActivePane ?? 0;
        UseEffect(ApplyPaneOne, split, activePane,
            workspace?.Panes[ReaderPaneView.PaneIndex].Module ?? string.Empty,
            workspace?.Panes[ReaderPaneView.PaneIndex].Book ?? string.Empty,
            workspace?.Panes[ReaderPaneView.PaneIndex].Chapter ?? 0,
            workspace?.Panes[ReaderPaneView.PaneIndex].Verse ?? 0);
        UseEffect(PaneOneSeekStep, _paneOne.SeekTick.Value, split, activePane);
        UseEffect(SeekMainAfterLoad, _rows.Value);
        UseEffect(MainSeekStep, _mainSeekTick.Value);
        double bodyHeight = BodyHeight(viewportHeight, narrow);
        // The shell cells (AppSettings) mirror the stored settings and bump SettingsRevision on
        // every saved change, so a font scale or layer change on the Settings screen rebuilds a
        // mounted reading screen in place (docs/OPEN-QUESTIONS.md 107).
        _ = AppSettings.SettingsRevision.Value;
        // The interlinear bumps this tick when a read or layout fault appears on a scroll row,
        // so the notice and the plain-text fallback show without waiting for another rebuild.
        _ = _interlinearTick.Value;
        // The user records of the chapter (M3) repaint rows on every mutation.
        _ = _entriesTick.Value;
        if (ReaderSession.Failure is null)
        {
            EnsureChapterEntries();
        }
        double fontScale = ReaderSession.Failure is null
            ? Math.Clamp(AppSettings.FontScale.Value, ReaderSettings.MinFontScale, ReaderSettings.MaxFontScale)
            : ReaderSettings.DefaultFontScale;
        string bookName = book;
        if (ReaderSession.Failure is null)
        {
            bookName = ReaderShell.BookName(ReaderSession.State.ActiveModule, book, ReaderSession.Profile);
        }
        List<ReadingRow> rows = _rows.Value;
        if (rows.Count == 0 && ReaderSession.Failure is null)
        {
            rows = CachedRows(book, chapter, translation) ?? rows;
        }
        // The interlinear belongs to the reading flow: in Study the feed is the Study text
        // feed (footnote markers, the verse panel on a tap), so the switch is off there and
        // its feed is disposed until Reading comes back.
        bool interlinearAvailable = !study && ReaderSession.Failure is null
            && ReaderSession.Services.InterlinearModuleId is not null;
        _narrowBar = narrow && interlinearAvailable;
        if (interlinearAvailable && ReadingInterlinear.Enabled.Value && viewportWidth > 0)
        {
            EnsureInterlinear(book, chapter, translation, InterlinearWidth(viewportWidth, narrow), fontScale);
        }
        else
        {
            CloseInterlinear();
        }
        // Read-aloud (Stage 4 M5): the player bar is an absolute node of this screen, so the
        // feed and the Study split heights stay as they are when it appears.
        _tts.SetChapter(book, chapter, translation,
            bookName + " " + chapter.ToString(CultureInfo.InvariantCulture),
            ReaderSession.Failure is null ? ReaderSession.State.ActiveModule?.Language : null,
            _chapterData);
        var screen = new Div { Class = study ? "sb-reading study" : split ? "sb-reading split" : "sb-reading", Ref = _screenRef };
        screen.Children.Add(BuildHeader(router, book, chapter, translation, study, narrow, interlinearAvailable, split));
        if (split && _paneNotice.Value.Length > 0)
        {
            screen.Children.Add(new Div
            {
                Class = "sb-pane-notice",
                Children = new NodeList { new Text(_paneNotice.Value) },
            });
        }
        if (study)
        {
            screen.Children.Add(BuildStudyBody(narrow, fontScale, bookName, chapter, rows, bodyHeight));
        }
        else if (!split)
        {
            if (_narrowBar)
            {
                screen.Children.Add(BuildInterlinearBar());
            }
            screen.Children.Add(BuildBody(narrow, fontScale, bookName, chapter, rows, false));
            if (_wordVerse.Value > 0)
            {
                screen.Children.Add(BuildWordCard(bookName, chapter, fontScale));
            }
        }
        else if (narrow)
        {
            // Compact: one visible logical pane plus the pane selector; the hidden pane keeps
            // its stored position in the workspace (ADR 0034).
            screen.Children.Add(BuildPaneSelector(activePane));
            if (activePane == ReaderPaneView.PaneIndex)
            {
                screen.Children.Add(_paneOne.Build(true, fontScale, BuildPaneOneControls()));
            }
            else
            {
                if (_narrowBar)
                {
                    screen.Children.Add(BuildInterlinearBar());
                }
                screen.Children.Add(BuildMainPaneColumn(narrow, fontScale, bookName, chapter, translation, rows));
            }
        }
        else
        {
            screen.Children.Add(BuildWidePanes(narrow, fontScale, bookName, chapter, translation, rows, activePane));
        }
        // The selection bubble and the user-record overlays belong to both modes (M3): the
        // oracle shows the same actions on a selection in reading and in study.
        screen.Children.Add(BuildSelectionBubble(narrow, bookName, chapter));
        screen.Children.Add(BuildNoteEditor(bookName, chapter));
        screen.Children.Add(BuildColorPicker());
        screen.Children.Add(BuildStrongCardOverlay());
        // The player bar goes last so it paints above the verse feed it overlaps.
        screen.Children.Add(TtsPlayerChrome.Build(_tts));
        return screen;
    }

    private Node BuildHeader(Router router, string book, int chapter, string translation, bool study,
        bool narrow, bool interlinearAvailable, bool split = false)
    {
        string translationTitle = translation;
        if (ReaderSession.Failure is null)
        {
            translationTitle = ReaderShell.TranslationTitle(ReaderSession.Services.Catalog, ReaderSession.State.ModuleId);
        }
        string chapterText = chapter.ToString(CultureInfo.InvariantCulture);
        string bookName = book;
        if (ReaderSession.Failure is null)
        {
            bookName = ReaderShell.BookName(ReaderSession.State.ActiveModule, book, ReaderSession.Profile);
        }
        Node header = ScreenChrome.Header(
            ScreenChrome.UpButton(router, StudyBibleRoutes.ReadingName, book, translation, chapter,
                Localization.Tr("Назад", "Back")),
            bookName + " " + chapterText,
            translationTitle.Length > 0 ? translationTitle : Localization.Tr("Чтение", "Reading"));
        if (header is Div container)
        {
            container.Children.Add(BuildModeSwitch(study, narrow, interlinearAvailable, split));
            if (!study)
            {
                container.Children.Add(BuildWorkspaceHistory());
            }
        }
        return header;
    }

    // Reading / Study switch: the design keeps the mode in the reader settings, so the choice
    // survives a restart and both modes share the same feed. The interlinear switch rides on
    // the right of the header on a wide window and on its own 40 px row above the feed on a
    // narrow one: the header row has no room for a third pill at 360 CSS px.
    private Node BuildModeSwitch(bool study, bool narrow, bool interlinearAvailable, bool split = false)
    {
        var row = new Div { Class = narrow ? "sb-mode-switch narrow" : "sb-mode-switch" };
        row.Children.Add(new Div
        {
            Class = study ? "pill" : "pill active",
            Children = new NodeList { new Text(Localization.Tr("Чтение", "Reading")) },
            OnClick = _ => SetMode(ReaderMode.Reading),
        });
        row.Children.Add(new Div
        {
            Class = study ? "pill active" : "pill",
            Children = new NodeList { new Text(Localization.Tr("Изучение", "Study")) },
            OnClick = _ => SetMode(ReaderMode.Study),
        });
        if (interlinearAvailable && !narrow)
        {
            row.Children.Add(InterlinearPill());
        }
        if (!study)
        {
            row.Children.Add(SplitPill(split));
        }
        return row;
    }

    // Two panes switch (ADR 0034): opens the second logical pane (linked to the first by
    // default) and closes it again; the positions of both panes stay in the workspace.
    private Node SplitPill(bool split)
    {
        string label = Localization.Tr("Две панели", "Two panes");
        return new Div
        {
            Class = split ? "pill sb-split-toggle active" : "pill sb-split-toggle",
            AriaLabel = label,
            Children = new NodeList { new Text(label) },
            OnClick = ev =>
            {
                ev.StopPropagation();
                ev.PreventDefault();
                ToggleSplit();
            },
        };
    }

    // Workspace transition stack arrows (ADR 0019/0037 parity): back and forward over the
    // 250-entry stack. The hierarchical up arrow of the header stays the single hierarchy
    // exit (StudyBibleRoutes.UpLocation); no route is ever popped outside _stackBack/_popRoute.
    private Node BuildWorkspaceHistory()
    {
        var workspace = WorkspaceOrNull();
        bool canBack = workspace is not null && workspace.CanBack;
        bool canForward = workspace is not null && workspace.CanForward;
        var row = new Div { Class = "sb-history-nav" };
        var back = new Div
        {
            Class = canBack ? "pill sb-history-back" : "pill sb-history-back off",
            AriaLabel = Localization.Tr("Назад по переходам", "Back in history"),
            Children = new NodeList { new Text("\u2190") },
            OnClick = ev =>
            {
                ev.StopPropagation();
                ev.PreventDefault();
                if (canBack) WorkspaceStep(false);
            },
        };
        if (!canBack)
        {
            back.Attributes["aria-disabled"] = "true";
            back.TabIndex = -1;
        }
        row.Children.Add(back);
        var forward = new Div
        {
            Class = canForward ? "pill sb-history-forward" : "pill sb-history-forward off",
            AriaLabel = Localization.Tr("Вперёд по переходам", "Forward in history"),
            Children = new NodeList { new Text("\u2192") },
            OnClick = ev =>
            {
                ev.StopPropagation();
                ev.PreventDefault();
                if (canForward) WorkspaceStep(true);
            },
        };
        if (!canForward)
        {
            forward.Attributes["aria-disabled"] = "true";
            forward.TabIndex = -1;
        }
        row.Children.Add(forward);
        return row;
    }

    // The interlinear switch: process state, not a reader setting (docs/OPEN-QUESTIONS.md 106).
    private Node InterlinearPill()
    {
        bool on = ReadingInterlinear.Enabled.Value;
        string label = Localization.Tr("Подстрочник", "Interlinear");
        return new Div
        {
            Class = on ? "pill sb-interlinear-toggle active" : "pill sb-interlinear-toggle",
            AriaLabel = label,
            Children = new NodeList { new Text(label) },
            OnClick = _ => ToggleInterlinear(),
        };
    }

    private Node BuildInterlinearBar() => new Div
    {
        Class = "sb-int-bar",
        Children = { InterlinearPill() },
    };

    private void SetMode(ReaderMode mode)
    {
        _studyVerse.Value = 0;
        _popupOpen.Value = false;
        ClearSelection();
        ClearWordCard();
        ReaderSession.SetReaderMode(mode);
    }

    // The switch is a stored setting (OQ 109): the change goes through ReaderSession, whose
    // Mirror puts the saved value back into ReadingInterlinear.Enabled.
    private void ToggleInterlinear()
    {
        bool on = !ReadingInterlinear.Enabled.Value;
        ClearWordCard();
        ReaderSession.SetInterlinear(on);
        if (!on)
        {
            CloseInterlinear();
        }
    }

    // ------------------------------------------------------------ interlinear feed

    /// <summary>Width the interlinear is composed for: the verse line of the feed without its padding.</summary>
    private static double InterlinearWidth(double viewportWidth, bool narrow)
    {
        double pad = narrow ? NarrowLinePadding : LinePadding;
        return Math.Max(0, Math.Min(MaxLineWidth, viewportWidth - (2 * pad)));
    }

    // The feed follows the route and the loaded chapter: it is opened only with the Chapter of
    // this book, chapter and translation (the one the verse feed was built from), reopened when
    // that key changes and closed while the chapter is still on its way — never opened with the
    // text of the chapter before it. New layout knobs of the same chapter retune the feed
    // instead of reading it again.
    private void EnsureInterlinear(string book, int chapter, string translation, double width, double fontScale)
    {
        _interlinearWidth = width;
        if (width <= 0)
        {
            return;
        }
        var options = ReadingInterlinear.Options(width, fontScale);
        var style = ReadingInterlinear.Style();
        string moduleId = ReaderSession.Services.InterlinearModuleIdFor(book) ?? string.Empty;
        _feeds.Sync(ReaderSession.Services, moduleId, translation, book, chapter,
            _chapterData, _chapterDataKey, options, style, () => _interlinearTick.Value = _interlinearTick.Value + 1);
        _feeds.Source?.Prepare();
        _interlinearNotice = Notice(_feeds.Fault);
    }

    private static string Notice(string? fault) => string.IsNullOrEmpty(fault)
        ? string.Empty
        : Localization.Tr("Подстрочник недоступен: ", "Interlinear unavailable: ") + fault;

    private void CloseInterlinear()
    {
        _feeds.Close();
        _interlinearNotice = string.Empty;
    }

    // A word tap arrives as a click: AwAUI 0.2.26 raises OnTap for touch taps only, so the
    // desktop mouse click — and the click a touch tap ends in — is handled here, through the
    // same InterlinearPainter.TapFromRoot conversion the component's tap uses (docs/
    // OPEN-QUESTIONS.md 104b).
    // Keyboard word walk of one interlinear verse, returning the new cursor: ArrowRight/ArrowDown
    // step forward, ArrowLeft/ArrowUp back (wrapping), Enter/Space open the word card of the
    // cursor word — the same OnWordTap a pointer hit of the box runs. Keys not meant for the
    // surface itself (bubbling from a nested element) are ignored, as in KeyboardActivation.
    private int OnWordKey(InterlinearPainter painter, ushort verse, KeyEvent ev, int cursor)
    {
        if (!ReferenceEquals(ev.Target, ev.CurrentTarget)) return cursor;
        var boxes = painter.Verse.Layout.Boxes;
        var words = new List<int>();
        for (int i = 0; i < boxes.Count; i++)
        {
            if (boxes[i].Tier == Tier.Interlinear) words.Add(i);
        }
        if (words.Count == 0) return cursor;
        int pos = words.IndexOf(cursor);
        switch (ev.Key)
        {
            case "ArrowRight":
            case "ArrowDown":
                ev.PreventDefault();
                pos = pos < 0 ? 0 : (pos + 1) % words.Count;
                break;
            case "ArrowLeft":
            case "ArrowUp":
                ev.PreventDefault();
                pos = pos < 0 ? words.Count - 1 : (pos - 1 + words.Count) % words.Count;
                break;
            case "Enter":
            case " ":
                // a held key repeats: open/close toggling on autorepeat is noise, not input
                if (ev.IsRepeat) return cursor;
                ev.PreventDefault();
                if (pos >= 0) OnWordTap(verse, boxes[words[pos]]);
                return cursor;
            default:
                return cursor;
        }
        int next = words[pos];
        _wordCursorVerse = verse;
        _wordCursorBox = next;
        painter.Selected = next;
        // No rebuild happens on a bare cursor move, so the surface is dirtied directly —
        // the painter version bump alone only reaches the element through a re-diff.
        if (ev.CurrentTarget is DrawingSurfaceElement surfaceElement) surfaceElement.InvalidatePaint();
        return next;
    }

    private void OnWordClick(InterlinearPainter painter, PointerEvent e)
    {
        if (IsDragEnd(e) || (e.CurrentTarget ?? e.Target) is not { } target)
        {
            return;
        }
        // A tap that hits no word box — the verse number column, the gaps, the blank spot
        // under a short verse — is a tap beside the card and closes it.
        if (painter.TapFromRoot(e.Position, target.GetBoundingClientRect()) is { } box)
        {
            OnWordTap((ushort)box.Verse, box);
        }
        else
        {
            ClearWordCard();
        }
    }

    // A tap on an original word opens its word card and highlights the word; a second tap on
    // the same word, a tap on the translation line or the verse number closes the card. The
    // word card is the interlinear's own panel: verse taps do not open the Study panel here.
    private void OnWordTap(ushort verse, WordBox box)
    {
        if (ReaderSession.Failure is not null || _feeds.Source is not { } source)
        {
            return;
        }
        if (box.Tier != Tier.Interlinear || source.Layout(verse) is not { } layout)
        {
            ClearWordCard();
            return;
        }
        int index = ReadingInterlinearSource.IndexOf(layout, box);
        if (index < 0)
        {
            return;
        }
        if (_wordVerse.Value == verse && _wordIndex.Value == index)
        {
            ClearWordCard();
            return;
        }
        if (_wordVerse.Value != verse && _wordIndex.Value >= 0)
        {
            RepaintInterlinearSelection(_wordVerse.Value, null);
        }
        _wordBox = box;
        _word = source.Word(verse, box);
        _wordIndex.Value = index;
        _wordVerse.Value = verse;
        _wordCursorVerse = verse;
        _wordCursorBox = index;
        RepaintInterlinearSelection(verse, index);
        // the reading position follows a verse the reader is working in, as a text verse tap
        // does in Reading mode (M4)
        ReaderSession.SaveVerse(verse);
        _savedVerse = verse;
    }

    private void ClearWordCard()
    {
        if (_wordVerse.Value == 0 && _wordIndex.Value < 0)
        {
            return;
        }
        RepaintInterlinearSelection(_wordVerse.Value, null);
        _wordIndex.Value = -1;
        _wordVerse.Value = 0;
    }

    // Selection repaint without a row re-realization: the painters are cached per layout, so
    // the instance in the realized surface is the same one the next build would use — bumping
    // its selection and dirtying the surface element repaints the word in place and keeps the
    // keyboard focus the re-realization would have dropped.
    private void RepaintInterlinearSelection(ushort verse, int? boxIndex)
    {
        if (verse == 0 || _feeds.Source is not { } source || source.Layout(verse) is not { } layout)
        {
            return;
        }
        source.Painter(layout).Selected = boxIndex;
        if (_interlinearSurfaces.TryGetValue(verse, out var surfaceRef)
            && surfaceRef.Current is DrawingSurfaceElement surfaceElement)
        {
            surfaceElement.InvalidatePaint();
        }
    }

    private Node BuildWordCard(string bookName, int chapter, double fontScale)
    {
        ushort verse = _wordVerse.Value;
        string translation = _feeds.Source is { } source ? source.Translation(verse) : VerseText(verse);
        return new Div
        {
            Class = "sb-word-anchor",
            Children =
            {
                ReadingInterlinear.WordCard(VerseReference(bookName, chapter, verse), _wordBox, _word,
                    translation, fontScale, ClearWordCard, OpenStrongCardFromWord),
            },
        };
    }

    // ------------------------------------------------------------ Strong card (M4 part 2)

    // Oracle chapter_renderer._showStrong (536-561): the tap of a word with a Strong number
    // touches the dictionary history and opens the card with the step-lexicon sections and
    // the «All occurrences» button.
    private void OpenStrongCardFromWord()
    {
        if (_wordBox.Strong.Length == 0)
        {
            return;
        }
        bool hebrew = _word is not null ? _word.Lang == AlignLang.Heb : _wordBox.Rtl;
        string strong = ReadingInterlinear.StrongLabel(_wordBox.Strong, hebrew);
        string lemma = _word?.Lemma ?? _wordBox.Lemma;
        string morph = _word?.Morph ?? _wordBox.Morph;
        string attrs =
            (lemma.Length > 0 ? "lemma=\"" + lemma + "\"" : string.Empty)
            + (lemma.Length > 0 && morph.Length > 0 ? " " : string.Empty)
            + (morph.Length > 0 ? "morph=\"" + morph + "\"" : string.Empty);
        ReaderSession.Services?.TouchDictHistory(strong, _wordBox.Text);
        _strongCard.Value = new StrongCardReq(strong, _wordBox.Text, attrs);
    }

    private Node BuildStrongCardOverlay()
    {
        if (_strongCard.Value is not { } req)
        {
            return new Div { Class = "sb-strong-overlay closed" };
        }
        return new StrongCardOverlay
        {
            Strong = req.Strong,
            Word = req.Word,
            Attrs = req.Attrs,
            Extended = true,
            AllowFindVerses = true,
            OnClose = () => _strongCard.Value = null,
            Services = () => ReaderSession.Services,
        };
    }

    // ------------------------------------------------------------ study layout

    /// <summary>Whole px in the block sizes: fractional heights leave the feed and the sheet off by a subpixel.</summary>
    private static string WholePixels(double value) =>
        Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture) + "px";

    /// <summary>Height of the reading body under the 56 px header; 0 until the shell published the viewport.</summary>
    private double BodyHeight()
    {
        double height = AppSettings.WindowHeight.Value;
        if (height <= 0 && Root is { } root)
        {
            height = root.ViewportSize.Height;
        }
        return BodyHeight(height, AppSettings.IsNarrow);
    }

    /// <summary>Reading body height for a known viewport: whole px, never negative.</summary>
    private static double BodyHeight(double viewportHeight, bool narrow)
    {
        if (viewportHeight <= 0)
        {
            return 0;
        }
        double bar = narrow ? 40 : 0;
        return Math.Max(0, Math.Round(viewportHeight, MidpointRounding.AwayFromZero) - bar - 56);
    }

    /// <summary>Height of the narrow bottom sheet: 62 % of the body as whole px, so feed and sheet add up exactly.</summary>
    private static double SheetHeight(double bodyHeight) =>
        bodyHeight <= 0 ? 0 : Math.Round(bodyHeight * StudySheetRatio, MidpointRounding.AwayFromZero);

    private Node BuildStudyBody(bool narrow, double fontScale, string bookName, int chapter, List<ReadingRow> rows,
        double bodyHeight)
    {
        bool panelOpen = _studyVerse.Value > 0;
        var split = new Div { Class = narrow ? "sb-study-split column" : "sb-study-split", Ref = _splitRef };
        if (bodyHeight > 0)
        {
            split.Style = "height:" + WholePixels(bodyHeight) + ";";
        }
        Node feed = BuildBody(narrow, fontScale, bookName, chapter, rows, true);
        var feedWrap = new Div { Class = "sb-study-feed", Children = { feed } };
        if (bodyHeight > 0)
        {
            // Narrow: the feed and the sheet take whole-pixel heights of their own. The feed is
            // taken out of the flex flow (basis auto) so it keeps that height even when the split
            // itself has not been laid out yet, instead of collapsing to a zero flex basis and
            // letting the sheet ride to the top of the body.
            double feedHeight = narrow && panelOpen ? bodyHeight - SheetHeight(bodyHeight) : bodyHeight;
            feedWrap.Style = narrow
                ? "height:" + WholePixels(feedHeight) + ";flex:0 0 auto;"
                : "height:" + WholePixels(bodyHeight) + ";flex:1 1 auto;";
        }
        else if (narrow)
        {
            feedWrap.Style = "flex:1 1 auto;";
        }
        split.Children.Add(feedWrap);
        if (panelOpen)
        {
            if (!narrow)
            {
                split.Children.Add(BuildStudyDivider());
            }
            split.Children.Add(BuildStudyPanel(narrow, fontScale, bookName, chapter, bodyHeight));
        }
        return split;
    }

    // Divider between the feed and the Study pane on a wide window (OQ 98): the shell sizes both
    // children itself — AwAUI does not stretch flex children — so the grab strip carries its own
    // pointer capture and moves the pane share, which the drag writes to the settings on release.
    private Node BuildStudyDivider() => new Div
    {
        Class = "sb-study-divider",
        Children = new NodeList { new Div { Class = "sb-study-divider-bar" } },
        OnPointerDown = OnDividerPointerDown,
        OnPointerMove = OnDividerPointerMove,
        OnPointerUp = OnDividerPointerUp,
        OnPointerCancel = OnDividerPointerCancel,
    };

    // Share and height of the wide Study pane, re-evaluated on a drag and on a resize.
    private string PaneStyle()
    {
        double bodyHeight = BodyHeight();
        return "width:" + (AppSettings.StudyPaneRatio.Value * 100).ToString("0.##", CultureInfo.InvariantCulture)
            + "%;" + (bodyHeight > 0 ? "height:" + WholePixels(bodyHeight) + ";" : string.Empty);
    }

    private Node BuildStudyPanel(bool narrow, double fontScale, string bookName, int chapter, double bodyHeight)
    {
        ushort verse = _studyVerse.Value;
        string reference = VerseReference(bookName, chapter, verse);
        int tab = _studyTab.Value;
        var panel = new Div
        {
            Class = narrow ? "sb-study-panel narrow" : "sb-study-panel",
            Children =
            {
                ReadingStudyPanel.Handle(),
                ReadingStudyPanel.Head(reference, CloseStudyPanel),
                ReadingStudyPanel.Tabs(tab, OnStudyTabChanged),
            },
        };
        if (narrow && bodyHeight > 0)
        {
            panel.Style = "height:" + WholePixels(SheetHeight(bodyHeight)) + ";flex:0 0 auto;";
        }
        else if (narrow)
        {
            panel.Style = "flex:0 0 auto;";
        }
        else
        {
            // The share is a binding, not a build-time value: a drag rewrites the pane width in
            // place, so the grab strip that holds the pointer is never replaced under the drag.
            panel.BindStyle = PaneStyle;
        }
        panel.Children.Add(tab switch
        {
            ReadingStudyPanel.NotesTabIndex => ReadingStudyPanel.NotesTab(
                StudyChapterNotes.Of(_notes, verse).Notes, fontScale, _selectedNoteIndex, OpenInlineRef),
            ReadingStudyPanel.ParallelsTabIndex => BuildParallelsTab(verse),
            ReadingStudyPanel.CommentaryTabIndex => ReadingStudyPanel.CommentaryTab(),
            _ => ReadingStudyPanel.VerseTab(reference, VerseText(verse), fontScale,
                () => CopyText(VerseText(verse)),
                () => _studyNotice.Value = Localization.Tr(
                    "На десктопе поделиться нечем: копируйте стих в буфер", "Nothing to share on the desktop: copy the verse instead"),
                () => OpenNoteEditor(verse, string.Empty),
                  () =>
                {
                    _colorPickOpen = true;
                      _entriesTick.Value = _entriesTick.Value + 1;
                },
                _studyNotice.Value,
                () => ToggleBookmark(verse),
                _verseMarks.ContainsKey(verse)),
        });
        return panel;
    }

    private Node BuildParallelsTab(ushort verse)
    {
        var ids = new List<string>();
        var titles = new List<string>();
        int selected = -1;
        if (ReaderSession.Failure is null)
        {
            var catalog = ReaderSession.Services.Catalog;
            var candidates = StudyModules.ParallelCandidates(catalog, _moduleId);
            string? picked = StudyModules.ParallelModuleId(catalog, _moduleId, AppSettings.ParallelModule.Value);
            foreach (var module in candidates)
            {
                if (string.Equals(module.Id, picked, StringComparison.Ordinal))
                {
                    selected = ids.Count;
                }
                ids.Add(module.Id);
                titles.Add(module.Title.Length > 0 ? module.Title : module.Id);
            }
        }
        string language = selected >= 0 && ReaderSession.Failure is null
            ? ReaderSession.Services.Catalog.Find(ids[selected])?.Language ?? string.Empty
            : string.Empty;
        // The consensus layer labels its targets in the English profile; the panel shows them
        // with the abbreviations of the interface language.
        string xrefs = StudyParallels.XrefsOf(_studyData.Value, verse);
        if (xrefs.Length > 0 && ReaderSession.Failure is null)
        {
            xrefs = InlineRefs.LocalizeRefs(xrefs,
                code => ReaderShell.BookAbbr(null, code, ReaderSession.Profile));
        }
        return ReadingStudyPanel.ParallelsTab(ids, titles, selected, OnParallelModuleChanged,
            StudyParallels.VerseOf(_studyData.Value, verse), language, xrefs, _studyBusy.Value, OpenInlineRef);
    }

    private void OnStudyTabChanged(int index)
    {
        _studyTab.Value = index;
        if (index == ReadingStudyPanel.ParallelsTabIndex)
        {
            _ = EnsureStudyDataAsync();
        }
    }

    private void CloseStudyPanel()
    {
        _studyVerse.Value = 0;
        _selectedNoteIndex = -1;
        _popupOpen.Value = false;
    }

    // The grab strip between feed and pane holds the pointer for the length of one drag, so the
    // pane follows the pointer even when it leaves the strip. The share lives in the shell cell
    // while dragging (no settings write per move) and reaches the store once the pointer is up.
    private void OnDividerPointerDown(PointerEvent e)
    {
        if (!e.IsPrimary || e.Button != PointerButtons.Left)
        {
            return;
        }
        if (e.CurrentTarget is not { } divider || _splitRef.Current is null)
        {
            return;
        }
        e.PreventDefault();
        _dividerPointer = e.PointerId;
        _dividerStartRatio = AppSettings.StudyPaneRatio.Value;
        _dividerStartX = e.Position.X;
        divider.SetPointerCapture(e.PointerId);
    }

    private void OnDividerPointerMove(PointerEvent e)
    {
        if (_dividerPointer < 0 || e.PointerId != _dividerPointer || _splitRef.Current is not { } split)
        {
            return;
        }
        var rect = split.BoundingRect;
        if (!(rect.Width > 0))
        {
            return;
        }
        AppSettings.StudyPaneRatio.Value = StudyPaneSplit.DraggedRatio(
            _dividerStartRatio, e.Position.X, _dividerStartX, rect.Width);
    }

    private void OnDividerPointerUp(PointerEvent e)
    {
        if (_dividerPointer < 0 || e.PointerId != _dividerPointer)
        {
            return;
        }
        ReleaseDivider(e);
        ReaderSession.SetStudyPaneRatio(AppSettings.StudyPaneRatio.Value);
    }

    // A lost pointer leaves the pane where the drag started instead of where it happened to be.
    private void OnDividerPointerCancel(PointerEvent e)
    {
        if (_dividerPointer < 0 || e.PointerId != _dividerPointer)
        {
            return;
        }
        ReleaseDivider(e);
        AppSettings.StudyPaneRatio.Value = _dividerStartRatio;
    }

    private void ReleaseDivider(PointerEvent e)
    {
        _dividerPointer = -1;
        e.CurrentTarget?.ReleasePointerCapture(e.PointerId);
    }

    private void OnParallelModuleChanged(int index)
    {
        if (ReaderSession.Failure is not null)
        {
            return;
        }
        var candidates = StudyModules.ParallelCandidates(ReaderSession.Services.Catalog, _moduleId);
        if (index < 0 || index >= candidates.Count)
        {
            return;
        }
        ReaderSession.SetParallelModule(candidates[index].Id);
        _studyData.Value = null;
        _studyKey = string.Empty;
        _ = EnsureStudyDataAsync();
    }

    // A reference inside the Parallels card or a footnote body opens in the current translation.
    // Layer xrefs are already merged into that versification by the study batch; the verse is the
    // stored reading position, and a different chapter goes through the normal reading route.
    private void OpenInlineRef(InlineRef reference)
    {
        if (ReaderSession.Failure is not null || !StudyInteractionGuards.CanOpenInlineRef(reference))
        {
            return;
        }
        ReadingPosition position;
        try
        {
            position = ReaderSession.OpenChapter(reference.Book, reference.Chapter, reference.Verse);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException)
        {
            _studyNotice.Value = e.Message;
            return;
        }
        _savedVerse = position.Verse;
        _studyVerse.Value = 0;
        _selectedNoteIndex = -1;
        _popupOpen.Value = false;
        if (!string.Equals(position.Book, _book, StringComparison.Ordinal) || position.Chapter != _chapter)
        {
            if (_router is not null)
            {
#if DEBUG
                if (Environment.GetEnvironmentVariable("STUDYBIBLE_TRACE_INLINE_REF") == "1")
                {
                    Console.Error.WriteLine("inline-ref-nav " + position.Book + " " + position.Chapter + ":" + position.Verse);
                }
#endif
                _ = _router.GoAsync(StudyBibleRoutes.Reading(_translation, position.Book, position.Chapter));
            }
            return;
        }
        if (_verseRefs.TryGetValue((ushort)Math.Max(0, position.Verse), out var verseRef) && verseRef.Current is { } verseElement)
        {
            _ = _scroll.ScrollIntoView(verseElement, ScrollAlignment.Center);
        }
    }

    // One batched read of the Study layers (xrefs + compare-verses) per chapter and parallel
    // module; a pick in the Parallels tab or a chapter change re-reads.
    private async Task EnsureStudyDataAsync()
    {
        if (ReaderSession.Failure is not null)
        {
            return;
        }
        string parallel = AppSettings.ParallelModule.Value;
        string key = _moduleId + "/" + _book + "/" + _chapter + "/" + parallel;
        if (_studyData.Value is not null && string.Equals(_studyKey, key, StringComparison.Ordinal))
        {
            return;
        }
        int seq = Interlocked.Increment(ref _studySeq);
        _studyBusy.Value = true;
        try
        {
            var data = await ReaderSession.LoadStudyAsync(new ChapterRef(_book, _chapter), parallel)
                .ConfigureAwait(false);
            if (Volatile.Read(ref _studySeq) != seq)
            {
                return;
            }
            _studyKey = key;
            _studyData.Value = data;
        }
        catch (Exception)
        {
            if (Volatile.Read(ref _studySeq) == seq)
            {
                _studyKey = key;
                _studyData.Value = null;
            }
        }
        finally
        {
            if (Volatile.Read(ref _studySeq) == seq)
            {
                _studyBusy.Value = false;
            }
        }
    }

    private static string VerseReference(string bookName, int chapter, ushort verse) =>
        bookName + " " + chapter.ToString(CultureInfo.InvariantCulture) + ":"
        + verse.ToString(CultureInfo.InvariantCulture);

    private string VerseText(ushort verse)
    {
        foreach (var row in _rows.Value)
        {
            if (row.Kind == ReadingRowKind.Verse && row.Verse == verse)
            {
                return row.Text;
            }
        }
        return string.Empty;
    }

    // ------------------------------------------------------------ selection bubble

    // The bubble is a plain node over the reading screen, placed relative to the verse the
    // selection sits in: AwAUI.Controls.Popup 0.2.26 anchors to an element and renders into the
    // root overlay, which sits outside the --sb-* palette scope, so the bubble is positioned
    // here instead.
    private Node BuildSelectionBubble(bool narrow, string bookName, int chapter)
    {
        if (!_popupOpen.Value)
        {
            return new Div { Class = "sb-sel-anchor closed" };
        }
        ushort anchorVerse = _selectionVerse > 0
            ? _selectionVerse
            : _studyVerse.Value > 0 ? _studyVerse.Value : (ushort)Math.Max(0, _savedVerse);
        double left = 8;
        double top = 8;
        if (_screenRef.Current is { } screen && _verseRefs.TryGetValue(anchorVerse, out var anchor)
            && anchor.Current is { } verse)
        {
            var screenRect = screen.BoundingRect;
            var verseRect = verse.BoundingRect;
            double width = screenRect.Width;
            left = Math.Clamp(verseRect.Left - screenRect.Left + (verseRect.Width / 2) - (BubbleWidth / 2),
                8, Math.Max(8, width - BubbleWidth - 8));
            top = Math.Max(8, verseRect.Top - screenRect.Top - BubbleHeight);
        }
        return new Div
        {
            Class = "sb-sel-anchor",
            Style = "left:" + Pixels(left) + ";top:" + Pixels(top) + ";",
            Children =
            {
                ReadingStudyPanel.SelectionBubble(_popupColor.Value,
                      SaveSelectionHighlight,
                    () => OpenNoteEditor(BubbleVerse(), BubbleNoteFrag()),
                    CopySelection,
                      DeleteSelectionHighlight,
                    () => ToggleBookmark(BubbleVerse())),
              },
          };
      }

    // Root-level key capture of the reading screen: the selection bubble is a plain node, not an
    // AwAUI Popup, so it takes Escape itself — a bare Escape closes the bubble and leaves the
    // selection on screen (OQ 99). Anything else, or a press with no bubble open, is left alone.
    private void HookEscapeKeys()
    {
        if (Root is not { } root)
        {
            return;
        }
        if (_input is null)
        {
            _input = root.Input;
            _input.PreviewKeyDown += OnPreviewKeyDown;
        }
        if (!ReferenceEquals(_selection, root.Selection))
        {
            if (_selection is not null)
            {
                _selection.SelectionChanged -= OnSelectionChanged;
            }
            _selection = root.Selection;
            if (_selection is not null)
            {
                _selection.SelectionChanged += OnSelectionChanged;
            }
        }
    }

    private void OnPreviewKeyDown(KeyEvent e)
    {
        if (e.IsRepeat || !SelectionBubbleKeys.DismissesBubble(_popupOpen.Value, e.PhysicalKey, e.Modifiers))
        {
            return;
        }
        e.PreventDefault();
        _popupOpen.Value = false;
    }

    // SelectionChanged is the touch path: the long press selects a word before pointer-up and the
    // built-in handles keep changing the range after the panel pointer is gone. Desktop drags still
    // open the bubble only on pointer-up; an open bubble follows every later handle movement.
    private void OnSelectionChanged()
    {
        bool open = SnapshotSelection();
        if (open)
        {
            _popupOpen.Value = true;
        }
    }

    private bool SnapshotSelection()
    {
        var selection = _selection ?? Root?.Selection;
        bool selected = selection?.HasSelection == true;
        _selectionText = selected ? selection?.SelectedText?.Trim() ?? string.Empty : string.Empty;
        if (selected && selection is not null)
        {
            // The bubble press itself clears the live selection before the action click runs, so
            // the endpoint ranges are snapshotted while the selection is still alive.
            _selectionRanges.Clear();
            foreach (var element in SelectionEndpointElements(selection))
            {
                if (selection.TryGetSelectionRange(element, out int start, out int end) && end > start)
                {
                    _selectionRanges.Add((element, start, end));
                }
            }
            _selectionText = StudyInteractionGuards.SnapshotSelectedText(_selectionText, _selectionRanges);
            if (VerseOf(selection.AnchorElement) is { } anchorVerse)
            {
                _selectionVerse = anchorVerse;
            }
            else if (VerseOf(selection.FocusElement) is { } focusVerse)
            {
                _selectionVerse = focusVerse;
            }
        }
        return selected && (_selectionText.Length > 0 || _selectionRanges.Count > 0);
    }

    // The selected text is snapshotted when the drag ends: the pointer-down of the bubble
    // click runs AwAUI's selection pointer-down first and drops the live selection, so reading
    // SelectedText inside the click handler would find nothing.
    private void CopySelection()
    {
        CopyText(_selectionText);
        _popupOpen.Value = false;
    }

    private void CopyText(string text)
    {
        if (text.Length == 0 || Root?.Input.Clipboard is not { } clipboard)
        {
            return;
        }
        _ = WriteClipboardAsync(clipboard, text);
    }

    private static async Task WriteClipboardAsync(AwAUI.Platform.Clipboard clipboard, string text)
    {
        try
        {
            await clipboard.SetTextAsync(text).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // A host without a clipboard keeps the text in the field instead of failing the screen.
        }
    }

    // Ephemeral colour of the bubble: AwAUI maps the live selection onto the text elements it
    // touches, so the colour is painted through the 0.3.4 highlight spans of those elements. The
    // mark is intentionally session-local — persistent highlights belong to the notes milestone.
    private void ApplySelectionColor(int index)
    {
        _popupColor.Value = index;
        var selection = Root?.Selection;
        if (selection is null || (!selection.HasSelection && _selectionRanges.Count == 0)
            || index < 0 || index >= ReadingStudyPanel.SwatchColors.Count
            || !Color.TryParse(ReadingStudyPanel.SwatchColors[index], out var color))
        {
            return;
        }
        foreach (var (element, start, end) in HighlightableSelectionRanges(selection))
        {
            selection.SetHighlights(element, new[] { new TextHighlightSpan(start, end, color, null) });
        }
    }

    // Live endpoint ranges while the selection exists; the snapshot of its last alive state once
    // the bubble press has cleared it (see SnapshotSelection).
    private IEnumerable<(Element Element, int Start, int End)> HighlightableSelectionRanges(TextSelection selection)
    {
        return StudyInteractionGuards.EffectiveSelectionRanges(selection.HasSelection, LiveSelectionRanges(selection), _selectionRanges);
    }

    private static IEnumerable<(Element Element, int Start, int End)> LiveSelectionRanges(TextSelection selection)
    {
        foreach (var element in SelectionEndpointElements(selection))
        {
            if (selection.TryGetSelectionRange(element, out int start, out int end) && end > start)
            {
                yield return (element, start, end);
            }
        }
    }

    private static IEnumerable<Element> SelectionEndpointElements(TextSelection selection)
    {
        if (selection.AnchorElement is { } anchor)
        {
            yield return anchor;
        }
        if (selection.FocusElement is { } focus && !ReferenceEquals(focus, selection.AnchorElement))
        {
            yield return focus;
        }
    }

    // The Delete action drops the ephemeral colour and the selection itself; persistent marks are
    // not stored yet.
    private void DeleteSelection()
    {
        if (Root?.Selection is { } selection)
        {
            foreach (var (element, _, _) in HighlightableSelectionRanges(selection))
            {
                selection.ClearHighlights(element);
            }
        }
        _selectionRanges.Clear();
        ClearSelection();
        _selectionText = string.Empty;
        _popupOpen.Value = false;
    }

    private void ClearSelection()
    {
        try
        {
            Root?.Selection?.Clear();
        }
        catch (Exception)
        {
            // A selection the root no longer owns needs no clearing.
        }
    }

    // ------------------------------------------------------------ two panes (M9)

    /// <summary>Quiet window after a programmatic pane scroll: the echo ScrollEnd of the follower does not drive sync.</summary>
    private const int PaneSyncQuietMs = 700;

#if DEBUG
    // Debug-only evidence hooks (release builds ignore the variables):
    //  STUDYBIBLE_PANES_DEMO=1    opens the two-pane split on the parallel translation;
    //  STUDYBIBLE_PANES_STACK=N   seeds N transitions of the current book into the stack;
    //  STUDYBIBLE_PANES_TRACE=1   logs split/sync/stack events to stderr.
    private void RunPaneDemoHooks()
    {
        var workspace = WorkspaceOrNull();
        if (workspace is null || ReaderSession.Failure is not null)
        {
            return;
        }
        if (Environment.GetEnvironmentVariable("STUDYBIBLE_PANES_TRACE") == "1")
        {
            _paneTrace = true;
        }
        if (Environment.GetEnvironmentVariable("STUDYBIBLE_PANES_STACK") is { Length: > 0 } countText
            && int.TryParse(countText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) && count > 0)
        {
            var state = ReaderSession.State;
            var position = state.Position;
            string module = state.ModuleId;
            int chapters = Math.Max(1, state.ChapterCount(position.Book));
            for (int i = 1; i <= count; i++)
            {
                int chapter = (i % chapters) + 1;
                workspace.Go(WorkspaceLocation.OfVerse(module, position.Book, chapter, 1));
            }
            Console.Error.WriteLine("panes-stack-seed count=" + count.ToString(CultureInfo.InvariantCulture)
                + " depth=" + workspace.Depth.ToString(CultureInfo.InvariantCulture)
                + " index=" + workspace.Index.ToString(CultureInfo.InvariantCulture)
                + " current=" + workspace.Current);
        }
        // STUDYBIBLE_SEEK_DEMO=PSA:119:60 seeds the stored position before the chapter load,
        // so the reading screen opens on the saved verse — the restore path of OQ 95/150.
        if (Environment.GetEnvironmentVariable("STUDYBIBLE_SEEK_DEMO") is { Length: > 0 } seekDemo)
        {
            var parts = seekDemo.Split(':');
            if (parts.Length == 3
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seekChapter)
                && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int seekVerse))
            {
                try
                {
                    ReaderSession.OpenChapter(parts[0], seekChapter, seekVerse, record: false);
                    Console.Error.WriteLine("seek-demo position=" + parts[0] + " " + seekChapter.ToString(CultureInfo.InvariantCulture)
                        + ":" + seekVerse.ToString(CultureInfo.InvariantCulture));
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException)
                {
                    Console.Error.WriteLine("seek-demo rejected: " + e.Message);
                }
            }
        }
        // STUDYBIBLE_SEEK_HISTORY_DEMO=PSA:118:60 drives one stage per completed seek: forward
        // navigations to the verse and then to verse 5 of the same chapter (workspace.Go plus
        // the same application path the pills use), then the back/forward steps of
        // WorkspaceStep themselves — the exact pill handlers — so the trace is the end-to-end
        // proof that history back/forward restores the verse (OQ 95/150).
        if (Environment.GetEnvironmentVariable("STUDYBIBLE_SEEK_HISTORY_DEMO") is { Length: > 0 } histDemo)
        {
            // Armed only: the seeding itself navigates, which races the cold chapter load from
            // the constructor — the stages fire one per completed seek instead (evidence hook).
            var histParts = histDemo.Split(':');
            if (histParts.Length == 3
                && int.TryParse(histParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int histChapter)
                && int.TryParse(histParts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int histVerse))
            {
                _histDemoBook = histParts[0];
                _histDemoChapter = histChapter;
                _histDemoVerse = histVerse;
                _histDemoStage = 1;
                Console.Error.WriteLine("seek-history-demo armed " + histDemo);
            }
        }
        if (Environment.GetEnvironmentVariable("STUDYBIBLE_PANES_DEMO") == "1" && !workspace.Split)
        {
            var state = ReaderSession.State;
            var position = state.Position;
            string module = state.ModuleId;
            string? other = StudyModules.ParallelModuleId(ReaderSession.Services.Catalog, module,
                AppSettings.ParallelModule.Value);
            workspace.SetPaneLinkGroup(0, "main");
            workspace.SetPaneLinkGroup(ReaderPaneView.PaneIndex, "main");
            workspace.SetPanePosition(0, module, position.Book, position.Chapter, position.Verse);
            workspace.SetPanePosition(ReaderPaneView.PaneIndex, other ?? module, position.Book, position.Chapter, position.Verse);
            workspace.SetActivePane(0);
            workspace.SetSplit(true);
            Console.Error.WriteLine("panes-demo split=on pane0=" + module + " pane1=" + (other ?? module)
                + " passage=" + position.Book + " " + position.Chapter.ToString(CultureInfo.InvariantCulture));
        }
    }
#endif

#if DEBUG
    private static bool _paneTrace;
#endif

    private static void PaneTrace(string message)
    {
#if DEBUG
        if (_paneTrace)
        {
            Console.Error.WriteLine(message);
        }
#else
        _ = message;
#endif
    }

    private static ReaderWorkspace? WorkspaceOrNull()
    {
        try
        {
            return ReaderSession.Workspace;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    // Versification of one module for the mapped visible-verse sync: ADR 0034 keeps mapped
    // verse anchors, so the conversion goes through the built-in .vrs data of Core.
    private static Versification? ModuleVersification(string moduleId)
    {
        if (ReaderSession.Failure is not null || moduleId.Length == 0)
        {
            return null;
        }
        string name = ReaderSession.Services.Catalog.Find(moduleId)?.Versification ?? string.Empty;
        return name.Length == 0 ? null : Versification.Builtin(name);
    }

    private void OnWorkspaceChanged()
    {
        _wsTick.Value = _wsTick.Value + 1;
    }

    // --- layout

    private Node BuildPaneSelector(int activePane)
    {
        var row = new Div { Class = "sb-pane-selector" };
        var workspace = WorkspaceOrNull();
        for (int i = 0; i < ReaderWorkspace.PaneCount; i++)
        {
            int pane = i;
            string module = workspace is null ? string.Empty : workspace.Panes[i].Module;
            if (module.Length > 0 && ReaderSession.Failure is null)
            {
                module = ReaderShell.TranslationTitle(ReaderSession.Services.Catalog, module);
            }
            string label = Localization.Tr("Панель ", "Pane ") + (i + 1).ToString(CultureInfo.InvariantCulture)
                + (module.Length > 0 ? " · " + module : string.Empty);
            row.Children.Add(new Div
            {
                Class = activePane == i ? "pill active sb-pane-tab" : "pill sb-pane-tab",
                Children = new NodeList { new Text(label) },
                OnClick = ev =>
                {
                    ev.StopPropagation();
                    ev.PreventDefault();
                    SelectPane(pane);
                },
            });
        }
        return row;
    }

    // Wide header of one pane (ADR 0037): module id and passage identity stay visible on
    // both columns of the split.
    private Node BuildPaneHeader(bool narrow, string bookName, int chapter, bool active)
    {
        string title = string.Empty;
        if (ReaderSession.Failure is null)
        {
            title = ReaderShell.TranslationTitle(ReaderSession.Services.Catalog, ReaderSession.State.ModuleId);
        }
        var header = new Div
        {
            Class = (narrow ? "sb-pane-header compact" : "sb-pane-header") + (active ? " active" : string.Empty),
        };
        header.Children.Add(new Div
        {
            Class = "sb-pane-module",
            Children = new NodeList { new Text(title.Length > 0 ? title : Localization.Tr("Чтение", "Reading")) },
        });
        header.Children.Add(new Div
        {
            Class = "sb-pane-passage",
            Children = new NodeList { new Text(bookName + " " + chapter.ToString(CultureInfo.InvariantCulture)) },
        });
        return header;
    }

    private Node BuildMainPaneColumn(bool narrow, double fontScale, string bookName, int chapter, string translation,
        List<ReadingRow> rows)
    {
        var column = new Div { Class = narrow ? "sb-pane-column narrow" : "sb-pane-column" };
        var workspace = WorkspaceOrNull();
        if (workspace is not null && workspace.Split)
        {
            column.Children.Add(BuildPaneHeader(narrow, bookName, chapter, workspace.ActivePane == 0));
        }
        column.Children.Add(BuildBody(narrow, fontScale, bookName, chapter, rows, false));
        return column;
    }

    private Node BuildWidePanes(bool narrow, double fontScale, string bookName, int chapter, string translation,
        List<ReadingRow> rows, int activePane)
    {
        var workspace = WorkspaceOrNull();
        double ratio = workspace?.SplitRatio ?? 0.5;
        double left = Math.Clamp(ratio, ReaderWorkspace.MinSplitRatio, ReaderWorkspace.MaxSplitRatio);
        var row = new Div { Class = "sb-panes-row" };
        row.Children.Add(new Div
        {
            Class = "sb-pane-slot",
            Style = "flex:" + left.ToString("0.###", CultureInfo.InvariantCulture) + " 1 0%;",
            Children = new NodeList { BuildMainPaneColumn(narrow, fontScale, bookName, chapter, translation, rows) },
        });
        row.Children.Add(new Div { Class = "sb-split-divider" });
        row.Children.Add(new Div
        {
            Class = "sb-pane-slot",
            Style = "flex:" + (1 - left).ToString("0.###", CultureInfo.InvariantCulture) + " 1 0%;",
            Children = new NodeList { _paneOne.Build(false, fontScale, BuildPaneOneControls()) },
        });
        return row;
    }

    private Node BuildPaneOneControls()
    {
        var workspace = WorkspaceOrNull();
        bool linked = workspace is null || workspace.Linked;
        var row = new Div { Class = "sb-pane-controls" };
        row.Children.Add(new Div
        {
            Class = linked ? "pill sb-pane-link active" : "pill sb-pane-link",
            AriaLabel = Localization.Tr("Синхронная прокрутка", "Linked scrolling"),
            Children = new NodeList { new Text(Localization.Tr("Связь", "Link")) },
            OnClick = ev =>
            {
                ev.StopPropagation();
                ev.PreventDefault();
                TogglePaneLink();
            },
        });
        row.Children.Add(new Div
        {
            Class = "pill sb-pane-module-pick",
            AriaLabel = Localization.Tr("Перевод панели", "Pane translation"),
            Children = new NodeList { new Text(Localization.Tr("Перевод", "Translation")) },
            OnClick = ev =>
            {
                ev.StopPropagation();
                ev.PreventDefault();
                CyclePaneModule();
            },
        });
        return row;
    }

    // --- actions

    private void ToggleSplit()
    {
        var workspace = WorkspaceOrNull();
        if (workspace is null)
        {
            return;
        }
        if (!workspace.Split)
        {
            string module = _moduleId.Length > 0 || ReaderSession.Failure is not null
                ? _moduleId
                : ReaderSession.State.ModuleId;
            workspace.SetPanePosition(0, module, _book, _chapter, _savedVerse);
            var pane = workspace.Panes[ReaderPaneView.PaneIndex];
            if (pane.Module.Length == 0)
            {
                string? other = null;
                if (ReaderSession.Failure is null)
                {
                    other = StudyModules.ParallelModuleId(ReaderSession.Services.Catalog, module,
                        AppSettings.ParallelModule.Value);
                }
                workspace.SetPaneLinkGroup(0, "main");
                workspace.SetPaneLinkGroup(ReaderPaneView.PaneIndex, "main");
                workspace.SetPanePosition(ReaderPaneView.PaneIndex, other ?? module, _book, _chapter, _savedVerse);
            }
            workspace.SetActivePane(0);
            workspace.SetSplit(true);
            PaneTrace("panes-split on pane0=" + workspace.Panes[0] + " pane1=" + workspace.Panes[1]);
        }
        else
        {
            workspace.SetSplit(false);
            PaneTrace("panes-split off pane0=" + workspace.Panes[0] + " pane1=" + workspace.Panes[1]);
        }
    }

    private void SelectPane(int pane)
    {
        WorkspaceOrNull()?.SetActivePane(pane);
    }

    private void TogglePaneLink()
    {
        var workspace = WorkspaceOrNull();
        if (workspace is null)
        {
            return;
        }
        bool linked = !workspace.Linked;
        workspace.SetPaneLinkGroup(0, linked ? "main" : string.Empty);
        workspace.SetPaneLinkGroup(ReaderPaneView.PaneIndex, linked ? "main" : string.Empty);
    }

    private void CyclePaneModule()
    {
        var workspace = WorkspaceOrNull();
        if (workspace is null || ReaderSession.Failure is not null)
        {
            return;
        }
        var translations = ReaderShell.Translations(ReaderSession.Services.Catalog);
        if (translations.Count == 0)
        {
            return;
        }
        var pane = workspace.Panes[ReaderPaneView.PaneIndex];
        int index = -1;
        for (int i = 0; i < translations.Count; i++)
        {
            if (string.Equals(translations[i].Id, pane.Module, StringComparison.Ordinal))
            {
                index = i;
                break;
            }
        }
        var next = translations[(index + 1) % translations.Count];
        string book = pane.Book;
        int chapter = pane.Chapter;
        var info = ReaderSession.Services.Catalog.Find(next.Id);
        if (info is not null && info.Books.Count > 0)
        {
            bool has = false;
            int chapters = 0;
            foreach (var entry in info.Books)
            {
                if (string.Equals(entry.Code, book, StringComparison.Ordinal))
                {
                    has = true;
                    chapters = entry.ChapterCount;
                    break;
                }
            }
            if (!has)
            {
                book = info.Books[0].Code;
                chapter = 1;
            }
            else if (chapters > 0 && chapter > chapters)
            {
                chapter = chapters;
            }
        }
        workspace.SetPanePosition(ReaderPaneView.PaneIndex, next.Id, book, chapter, pane.Verse);
    }

    private void WorkspaceStep(bool forward)
    {
        var workspace = WorkspaceOrNull();
        if (workspace is null)
        {
            return;
        }
        var location = forward ? workspace.Forward() : workspace.Back();
        PaneTrace("panes-stack step=" + (forward ? "forward" : "back") + " current=" + (location?.ToString() ?? "end")
            + " index=" + workspace.Index.ToString(CultureInfo.InvariantCulture)
            + " depth=" + workspace.Depth.ToString(CultureInfo.InvariantCulture));
        if (location is null)
        {
            return;
        }
        NavigateWorkspaceLocation(location);
    }

    private void NavigateWorkspaceLocation(WorkspaceLocation location)
    {
        if (location.Module.Length == 0 || location.Book.Length == 0 || ReaderSession.Failure is not null)
        {
            return;
        }
        // Back/forward only move the cursor (ADR 0019/0037, oracle _stackBack/_applyLocation):
        // the entry is applied through the non-recording restore - a recording switch here
        // appended a spurious stack entry after the cursor had moved and looped the next step.
        WorkspaceRestore.Location(ReaderSession.State, location);
        _syncSuppressUntil = DateTime.UtcNow.AddMilliseconds(PaneSyncQuietMs);
        // A back/forward into the chapter already on screen does not change the route, so
        // BeginChapterLoad never re-runs and a pending verse would stay armed — clobbering
        // the saved verse of the NEXT unrelated load. Apply it right here instead.
        // The module must match too: switching translation keeps book+chapter, so a shortcut
        // without this guard left the OLD module rows on screen while the workspace state
        // already pointed at the new one.
        if (string.Equals(location.Module, _moduleId, StringComparison.Ordinal)
            && string.Equals(location.Book, _book, StringComparison.Ordinal) && location.Chapter == _chapter
            && _rows.Peek().Count > 0)
        {
            _pendingMainVerse = 0;
            _pendingMainBook = string.Empty;
            _pendingMainChapter = 0;
            _savedVerse = Math.Max(0, location.Verse);
            if (!SeekMainToVerse((ushort)Math.Max(1, location.Verse)))
            {
                StartMainSeek(location.Verse);
            }
            return;
        }
        _pendingMainVerse = (ushort)Math.Max(0, location.Verse);
        _pendingMainBook = location.Book;
        _pendingMainChapter = location.Chapter;
        if (_router is null)
        {
            return;
        }
        _ = _router.GoAsync(StudyBibleRoutes.Reading(location.Module, location.Book, location.Chapter));
    }

    // --- synchronization effects

    // The pane position lives in the workspace: when it changes (toggle, translation pick,
    // follow of the other pane, restored stack entry) the second pane shows it.
    private Action? ApplyPaneOne()
    {
        var workspace = WorkspaceOrNull();
        if (workspace is null || !workspace.Split)
        {
            return null;
        }
        var pane = workspace.Panes[ReaderPaneView.PaneIndex];
        if (pane.Module.Length == 0)
        {
            return null;
        }
        _seekAttempts = 0;
        _syncSuppressUntil = DateTime.UtcNow.AddMilliseconds(PaneSyncQuietMs);
        _syncGate.Begin();
        PaneTrace("panes-apply pane1=" + pane);
        _paneOne.Apply(pane.Module, pane.Book, pane.Chapter, pane.Verse);
        return null;
    }

    // One seek step per tick on the UI thread: the feed jumps toward the wanted verse and
    // requests the next tick until the row is realized or the attempts run out.
    private Action? PaneOneSeekStep()
    {
        var workspace = WorkspaceOrNull();
        if (workspace is null || !workspace.Split || _paneOne.Rows.Peek().Count == 0)
        {
            return null;
        }
        if (_seekAttempts++ > 16)
        {
            return null;
        }
        if (!_paneOne.SeekStep())
        {
            _paneOne.SeekTick.Value = _paneOne.SeekTick.Value + 1;
        }
        else
        {
            _seekAttempts = 0;
        }
        return null;
    }

    // An incoming position wins over the saved focus (ADR 0037): after the chapter lands,
    // the verse the navigation asked for is revealed instead of the stored scroll spot.
    private Action? SeekMainAfterLoad()
    {
        if (!_seekAfterLoad)
        {
            return null;
        }
        if (_rows.Peek().Count == 0)
        {
            // Rows arrive in two steps on a cold load (cleared, then filled): keep the flag
            // until the real feed is on screen, or the seek would die on the empty one.
            return null;
        }
        _seekAfterLoad = false;
        if (_savedVerse > 0)
        {
            StartMainSeek(_savedVerse);
        }
        return null;
    }

    // Start the iterate-and-correct seek of the reading pane (oracle _seekVerseChapter): one
    // step per tick, each a JumpTo measured on the realized rows as the ruler, until the
    // wanted row itself is realized and lands exactly through ScrollIntoView. Covers every
    // path that funnels into _savedVerse — the Continue card of Home, an xref into another
    // chapter, the back/forward of the workspace stack.
    private void StartMainSeek(int verse)
    {
        if (verse <= 0)
        {
            return;
        }
        _mainWantVerse = (ushort)verse;
        _mainSeekActive = true;
        _mainSeekAttempts = 0;
        _mainSeekCorrections = 0;
        _mainSeekJumps = 0;
        _mainSeekCommitted = false;
        _mainSeekSettling = false;
        _mainSeekSettleStable = 0;
        _mainSeekSettleTicks = 0;
#if DEBUG
        _mainSeekLagTicks = 0;
        if (Environment.GetEnvironmentVariable("STUDYBIBLE_SEEK_LAG_DEMO") is { Length: > 0 } lagText
            && int.TryParse(lagText, NumberStyles.Integer, CultureInfo.InvariantCulture, out int lagTicks)
            && lagTicks > 0)
        {
            // Proof hook of the budget rule: a cold load whose rows/viewport lag N ticks
            // burns N retries before the first real step, so the verse is reached at the
            // AttemptCap edge and the settle still has to finalize with the restored verse.
            _mainSeekLagTicks = lagTicks;
            Console.Error.WriteLine("main-seek lag-ticks=" + lagTicks.ToString(CultureInfo.InvariantCulture));
        }
        if (Environment.GetEnvironmentVariable("STUDYBIBLE_SEEK_TRACE") == "1")
        {
            var rows = _rows.Peek();
            Console.Error.WriteLine("main-seek start verse=" + verse.ToString(CultureInfo.InvariantCulture)
                + " ctx=" + _moduleId + "/" + _book + "/" + _chapter.ToString(CultureInfo.InvariantCulture)
                + " rows=" + rows.Count.ToString(CultureInfo.InvariantCulture)
                + " lastrow-verse=" + (rows.Count > 0 ? rows[rows.Count - 1].Verse : 0).ToString(CultureInfo.InvariantCulture));
        }
#endif
        _mainSeekTick.Value = _mainSeekTick.Value + 1;
    }

    // One seek step per tick on the UI thread, the port of ReaderPaneView.SeekStep with the
    // oracle jump sizes (MainSeekPlanner): the pane-1 step crawls one row per tick, fine for
    // the short follow hops of a linked pane but never reaching verse 60+ of a fresh chapter
    // inside the attempt cap.
    private Action? MainSeekStep()
    {
        if (!_mainSeekActive)
        {
            return null;
        }
        // AttemptCap guards only the ticks before the verse is in the zone. Once it is,
        // the seek is committed to the restored verse and the settle ticks run on their
        // own cap — a slow tick budget must never turn a reached verse into a give-up
        // that writes the top row instead.
        if (_mainSeekCommitted)
        {
            if (++_mainSeekSettleTicks > MainSeekPlanner.SettleCap)
            {
                FinishMainSeek();
                return null;
            }
        }
        else if (_mainSeekAttempts >= MainSeekPlanner.AttemptCap)
        {
#if DEBUG
            if (Environment.GetEnvironmentVariable("STUDYBIBLE_SEEK_TRACE") == "1")
            {
                Console.Error.WriteLine("main-seek gave up verse=" + _mainWantVerse.ToString(CultureInfo.InvariantCulture));
            }
#endif
            _mainSeekActive = false;
            // The invariant of the completed seek holds here too: the resting position is
            // recorded once — the jumps ran under the scroll-end silence. The target was
            // never reached here, so the visible position is the honest record.
            OnVerseScrollEnd();
            return null;
        }
        else
        {
            _mainSeekAttempts++;
        }
#if DEBUG
        if (_mainSeekLagTicks > 0)
        {
            // Cold-load lag of the proof hook: a retry tick that consumes the attempt
            // budget without moving the feed, exactly like rows/viewport not ready yet.
            _mainSeekLagTicks--;
            _mainSeekTick.Value = _mainSeekTick.Value + 1;
            return null;
        }
#endif
        var seekRows = _rows.Peek();
        if (seekRows.Count > 0)
        {
            // A verse beyond the chapter end (a xref of another versification, a stale stack
            // entry) can never be realized: clamp to the last verse of the chapter, which the
            // comfort zone then settles in one step, instead of burning every attempt.
            int maxVerse = seekRows[seekRows.Count - 1].Verse;
            if (maxVerse > 0 && _mainWantVerse > maxVerse)
            {
                _mainWantVerse = (ushort)maxVerse;
            }
        }
        // Rows or the scroll viewport can lag the first ticks of a cold load: both are a
        // retry, not the end of the seek — the attempt cap above is the only give-up.
#if DEBUG
        if (Environment.GetEnvironmentVariable("STUDYBIBLE_SEEK_TRACE") == "1")
        {
            Console.Error.WriteLine("main-seek tick attempt=" + _mainSeekAttempts.ToString(CultureInfo.InvariantCulture)
                + " rows=" + _rows.Peek().Count.ToString(CultureInfo.InvariantCulture)
                + " element=" + (_scroll.Element is null ? "null" : "ok")
                + " vpheight=" + (_scroll.Element is null ? -1 : _scroll.Element.BoundingRect.Height).ToString("0.#", CultureInfo.InvariantCulture)
                + " maxy=" + _scroll.MaxOffset.Y.ToString("0.#", CultureInfo.InvariantCulture)
                + " offy=" + _scroll.OffsetY.ToString("0.#", CultureInfo.InvariantCulture)
                + " settleTick=" + _mainSeekSettleTicks.ToString(CultureInfo.InvariantCulture));
        }
#endif
        if (_rows.Peek().Count > 0 && MainSeekStepCore())
        {
            // The verse rests in the zone, but the jumps priced the rows above the viewport
            // only as those measured: the anchoring tail of the re-pricing still shifts the
            // offset for a few frames and every shift ends a scroll. The seek ends when the
            // content height stops moving across two ticks — until then the scroll-end
            // silence of the active seek swallows the tail, so the position below is written
            // once and stays the restored verse instead of being overwritten by the top row.
            double settleMaxY = _scroll.MaxOffset.Y;
            if (!_mainSeekSettling)
            {
                _mainSeekCommitted = true;
                _mainSeekSettling = true;
                _mainSeekSettleMaxY = settleMaxY;
                _mainSeekSettleStable = 0;
                _mainSeekTick.Value = _mainSeekTick.Value + 1;
                return null;
            }
            if (Math.Abs(settleMaxY - _mainSeekSettleMaxY) > 0.5)
            {
#if DEBUG
                if (Environment.GetEnvironmentVariable("STUDYBIBLE_SEEK_TRACE") == "1")
                {
                    Console.Error.WriteLine("main-seek settle maxy=" + settleMaxY.ToString("0.#", CultureInfo.InvariantCulture));
                }
#endif
                _mainSeekSettleMaxY = settleMaxY;
                _mainSeekSettleStable = 0;
                _mainSeekTick.Value = _mainSeekTick.Value + 1;
                return null;
            }
            if (++_mainSeekSettleStable < 2)
            {
                _mainSeekTick.Value = _mainSeekTick.Value + 1;
                return null;
            }
            FinishMainSeek();
        }
        else
        {
            // A jump or a correction moved the feed: its anchoring tail has to settle again,
            // and the committed flag keeps the attempt budget out of the settle phase.
            _mainSeekSettling = false;
            _mainSeekSettleStable = 0;
            _mainSeekTick.Value = _mainSeekTick.Value + 1;
        }
        return null;
    }

    // End of a seek whose verse reached the zone (stable, or the settle cap ran out on a
    // feed that never stops moving): the position is recorded exactly once as the restored
    // target. The jumps ran under the scroll-end silence, so the resting position was never
    // recorded; writing the top row instead drifted the position up on every cold restore.
    private void FinishMainSeek()
    {
        _mainSeekActive = false;
        _mainSeekCommitted = false;
        _mainSeekSettling = false;
        _mainSeekAttempts = 0;
        _mainSeekCorrections = 0;
        _mainSeekJumps = 0;
        _mainSeekSettleTicks = 0;
        RecordScrollEndPosition(_mainWantVerse);
#if DEBUG
        AdvanceSeekHistoryDemo();
#endif
    }

#if DEBUG
    // One stage per completed seek: the forward Go navigations and the back/forward steps of
    // WorkspaceStep are the exact handlers of the history pills, so the trace of the demo is
    // the end-to-end proof of the workspace restore funnel without any input automation.
    private void AdvanceSeekHistoryDemo()
    {
        if (_histDemoStage == 0)
        {
            return;
        }
        var workspace = WorkspaceOrNull();
        if (workspace is null)
        {
            _histDemoStage = 0;
            return;
        }
        int stage = _histDemoStage++;
        string module = ReaderSession.State.ModuleId;
        switch (stage)
        {
            case 1:
                // Go only records the transition; the screen follows through the same
                // application path the back/forward steps use.
                Console.Error.WriteLine("seek-history-demo go verse=" + _histDemoVerse.ToString(CultureInfo.InvariantCulture));
                workspace.Go(WorkspaceLocation.OfVerse(module, _histDemoBook, _histDemoChapter, _histDemoVerse));
                NavigateWorkspaceLocation(workspace.Current!);
                break;
            case 2:
                Console.Error.WriteLine("seek-history-demo go verse=5");
                workspace.Go(WorkspaceLocation.OfVerse(module, _histDemoBook, _histDemoChapter, 5));
                NavigateWorkspaceLocation(workspace.Current!);
                break;
            case 3:
                Console.Error.WriteLine("seek-history-demo back");
                WorkspaceStep(false);
                break;
            case 4:
                Console.Error.WriteLine("seek-history-demo forward");
                WorkspaceStep(true);
                break;
            default:
                Console.Error.WriteLine("seek-history-demo done");
                _histDemoStage = 0;
                break;
        }
    }
#endif

    private bool MainSeekStepCore()
    {
        if (_scroll.Element is null || _scroll.Element.BoundingRect.Height <= 0)
        {
            return false;
        }
        if (_verseRefs.TryGetValue(_mainWantVerse, out var wanted)
            && wanted.Current is { IsRendered: true } element)
        {
            // The row is realized, the oracle comfort-zone rule: a verse already inside the
            // top 10–60 % band of the viewport is left exactly where it is — a chapter opened
            // at verse 1 keeps its heading, a shallow restore does not jump. Outside the band
            // the correction puts the row on the reading line (15 %) with exact instant
            // jumps: the rows above re-measure while the feed settles and an animated scroll
            // lands off the verse, so the loop corrects until the row rests inside the zone.
            double viewportHeightNow = _scroll.Element.BoundingRect.Height;
            double rowY = element.BoundingRect.Top - _scroll.Element.BoundingRect.Top;
            double? correction = MainSeekPlanner.CorrectionTarget(_scroll.OffsetY, rowY, viewportHeightNow, _scroll.MaxOffset.Y);
            if (correction is null)
            {
#if DEBUG
                if (Environment.GetEnvironmentVariable("STUDYBIBLE_SEEK_TRACE") == "1")
                {
                    Console.Error.WriteLine("main-seek realized verse=" + _mainWantVerse.ToString(CultureInfo.InvariantCulture)
                        + " attempts=" + _mainSeekAttempts.ToString(CultureInfo.InvariantCulture)
                        + " rowy=" + rowY.ToString("0.#", CultureInfo.InvariantCulture)
                        + " zone=in");
                }
#endif
                return true;
            }
            if (Math.Abs(correction.Value - _scroll.OffsetY) < 1)
            {
                // End of the feed: the verse cannot reach the reading line but it is on screen.
                return true;
            }
            if (_mainSeekCorrections >= MainSeekPlanner.CorrectionCap)
            {
                // The estimate missed by more than two corrections: the verse is realized and
                // on screen, so the seek settles here instead of chasing the exact line.
                return true;
            }
            _mainSeekCorrections++;
#if DEBUG
            if (Environment.GetEnvironmentVariable("STUDYBIBLE_SEEK_TRACE") == "1")
            {
                Console.Error.WriteLine("main-seek correct rowy=" + rowY.ToString("0.#", CultureInfo.InvariantCulture)
                    + " offy=" + _scroll.OffsetY.ToString("0.#", CultureInfo.InvariantCulture)
                    + " -> " + correction.Value.ToString("0.#", CultureInfo.InvariantCulture));
            }
#endif
            _scroll.JumpTo(_scroll.OffsetX, correction.Value);
            return false;
        }
        if (_scroll.MaxOffset.Y <= 0)
        {
            // Content not measured yet (first layout): a jump would clamp to zero — retry.
            return false;
        }
        // The verse row is not realized. AwAUI 0.3.11 prices every row of the feed (measured
        // where realized, EstimateItemSize elsewhere), so GetOffsetForIndex answers what the
        // manual scaled/proportional jumps of the oracle port only approximated: one jump puts
        // the row on the reading line, and the rows realized around it reprice the answer —
        // a re-jump then converges in a step or two instead of the 5–16 estimate ticks.
        var repeater = _mainRepeater;
        if (repeater is null || !repeater.IsMounted || _mainSeekJumps >= MainSeekPlanner.JumpCap)
        {
            // No live repeater yet, or the feed cannot settle the row: keep retrying — the
            // attempt cap above ends the seek with the visible position honestly recorded.
            return false;
        }
        double viewportHeight = _scroll.Element.BoundingRect.Height;
        double maxOffsetY = _scroll.MaxOffset.Y;
        var rows = _rows.Peek();
        int index = rows.Count - 1;
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].Verse >= _mainWantVerse)
            {
                index = i;
                break;
            }
        }
        double rowStart = repeater.GetOffsetForIndex(index, ScrollAlignment.Start);
        double next = MainSeekPlanner.ReadingLineTarget(rowStart, viewportHeight, maxOffsetY);
        if (Math.Abs(next - _scroll.OffsetY) < 1)
        {
            // Already at the estimated offset: the rows around it realize this frame and
            // refine the estimate, so the next tick reprices the jump — nothing to do now.
            return false;
        }
#if DEBUG
        if (Environment.GetEnvironmentVariable("STUDYBIBLE_SEEK_TRACE") == "1")
        {
            Console.Error.WriteLine("main-seek jump api " + _scroll.OffsetY.ToString("0.#", CultureInfo.InvariantCulture)
                + " -> " + next.ToString("0.#", CultureInfo.InvariantCulture)
                + " index=" + index.ToString(CultureInfo.InvariantCulture)
                + " rowstart=" + rowStart.ToString("0.#", CultureInfo.InvariantCulture)
                + " jump=" + (_mainSeekJumps + 1).ToString(CultureInfo.InvariantCulture)
                + " max=" + maxOffsetY.ToString("0.#", CultureInfo.InvariantCulture));
        }
#endif
        _mainSeekJumps++;
        _scroll.JumpTo(_scroll.OffsetX, next);
        return false;
    }

    private bool SeekMainToVerse(ushort verse)
    {
        if (verse == 0)
        {
            return false;
        }
        if (_verseRefs.TryGetValue(verse, out var reference) && reference.Current is { IsRendered: true } element)
        {
            _ = _scroll.ScrollIntoView(element, ScrollAlignment.Start);
            return true;
        }
        return false;
    }

    // The active pane scrolled: record its visible verse and move the linked follower to the
    // MAPPED verse (ADR 0034 — never a percentage). An unmappable verse shows the explicit
    // no-match notice and leaves the follower where it is (oracle _noCorrespondence).
    private void FollowFromMain(ushort verse)
    {
        var workspace = WorkspaceOrNull();
        if (workspace is null || !workspace.Split || DateTime.UtcNow < _syncSuppressUntil)
        {
            return;
        }
        if (workspace.ActivePane != 0)
        {
            workspace.SetActivePane(0);
        }
        string module = _moduleId.Length > 0 ? _moduleId : workspace.Panes[0].Module;
        workspace.SetPanePosition(0, module, _book, _chapter, verse);
        if (!workspace.Linked || module.Length == 0)
        {
            return;
        }
        var pane = workspace.Panes[ReaderPaneView.PaneIndex];
        int token = _syncGate.Begin();
        var decision = PaneSync.Decide(_paneMapper, module, pane.Module, _book, _chapter, verse,
            pane.Book, pane.Chapter, pane.Verse);
        if (!_syncGate.Valid(token))
        {
            return;
        }
        if (decision.Action == PaneSync.FollowAction.NoMatch)
        {
            PaneTrace("panes-sync from=0 verse=" + _book + " " + _chapter + ":" + verse.ToString(CultureInfo.InvariantCulture) + " no-match");
            _paneNotice.Value = Localization.Tr("В другом переводе нет соответствующего места",
                "No corresponding passage in the other translation");
            return;
        }
        if (decision.Action != PaneSync.FollowAction.Follow)
        {
            return;
        }
        _paneNotice.Value = string.Empty;
        _syncSuppressUntil = DateTime.UtcNow.AddMilliseconds(PaneSyncQuietMs);
        var target = decision.Target;
        PaneTrace("panes-sync from=0 verse=" + _book + " " + _chapter + ":" + verse.ToString(CultureInfo.InvariantCulture)
            + " -> pane1 " + target);
        workspace.SetPanePosition(ReaderPaneView.PaneIndex, pane.Module, target.Book, target.Chapter, target.Verse);
    }

    // The second pane scrolled: record its visible verse and, when it is the active pane of
    // a linked pair, move the reading pane to the mapped verse.
    private void OnPaneOneVisible(PaneVerse verse)
    {
        var workspace = WorkspaceOrNull();
        if (workspace is null || !workspace.Split || DateTime.UtcNow < _syncSuppressUntil)
        {
            return;
        }
        var pane = workspace.Panes[ReaderPaneView.PaneIndex];
        if (workspace.ActivePane != ReaderPaneView.PaneIndex)
        {
            workspace.SetActivePane(ReaderPaneView.PaneIndex);
        }
        workspace.SetPanePosition(ReaderPaneView.PaneIndex, pane.Module, verse.Book, verse.Chapter, verse.Verse);
        if (!workspace.Linked || pane.Module.Length == 0 || ReaderSession.Failure is not null)
        {
            return;
        }
        int token = _syncGate.Begin();
        var decision = PaneSync.Decide(_paneMapper, pane.Module, _moduleId, verse.Book, verse.Chapter, verse.Verse,
            _book, _chapter, _savedVerse);
        if (!_syncGate.Valid(token))
        {
            return;
        }
        if (decision.Action == PaneSync.FollowAction.NoMatch)
        {
            _paneNotice.Value = Localization.Tr("В другом переводе нет соответствующего места",
                "No corresponding passage in the other translation");
            return;
        }
        if (decision.Action != PaneSync.FollowAction.Follow)
        {
            return;
        }
        _paneNotice.Value = string.Empty;
        _syncSuppressUntil = DateTime.UtcNow.AddMilliseconds(PaneSyncQuietMs);
        var target = decision.Target;
        PaneTrace("panes-sync from=1 verse=" + verse + " -> pane0 " + target);
        if (string.Equals(target.Book, _book, StringComparison.Ordinal) && target.Chapter == _chapter)
        {
            _savedVerse = target.Verse;
            ReaderSession.SaveVerse(target.Verse);
            if (!SeekMainToVerse((ushort)Math.Max(1, target.Verse)))
            {
                StartMainSeek(target.Verse);
            }
            return;
        }
        _pendingMainVerse = (ushort)Math.Max(0, target.Verse);
        _pendingMainBook = target.Book;
        _pendingMainChapter = target.Chapter;
        ReaderSession.OpenChapter(target.Book, target.Chapter, Math.Max(1, target.Verse), record: false);
        if (_router is not null)
        {
            _ = _router.GoAsync(StudyBibleRoutes.Reading(_translation, target.Book, target.Chapter));
        }
    }

    // ------------------------------------------------------------ verse feed

    private Node BuildBody(bool narrow, double fontScale, string bookName, int chapter, List<ReadingRow> rows, bool study)
    {
        string lineClass = narrow ? "sb-line narrow" : "sb-line";
        var panel = new Div
        {
            Class = "sb-swipe",
            Ref = _panelRef,
            BindStyle = SwipeStyle,
            OnPointerDown = OnPanelPointerDown,
            OnPointerUp = OnPanelPointerUp,
            OnClick = OnPanelClick,
            OnTransitionEnd = OnPanelTransitionEnd,
            // Backdrop of the chapter feed, not a control: taps on blank space close the word
            // card / study selection, but the panel itself must not be a tab stop (its AT name
            // would be the whole chapter text). Verse rows inside are focusable on their own.
            TabIndex = -1,
        };
        if (ReaderSession.Failure is { } failure)
        {
            panel.Children.Add(Message(failure, lineClass));
            return panel;
        }
        if (_error.Value is { } error)
        {
            panel.Children.Add(Message(Localization.Tr("Не удалось открыть главу: ", "Could not open the chapter: ") + error,
                lineClass));
            return panel;
        }
        if (!ReferenceEquals(rows, _lastRows))
        {
            _lastRows = rows;
            _verseRefs.Clear();
        _interlinearSurfaces.Clear();
        }
        if (_interlinearNotice.Length > 0)
        {
            panel.Children.Add(Message(_interlinearNotice, lineClass));
        }
        if (rows.Count == 0)
        {
            return panel;
        }
        bool interlinearFeed = !study && _feeds.Source is not null;
        var verseRepeater = new ItemsRepeater
        {
            Class = "sb-verses",
            AriaLabel = Localization.Tr("Стихи главы", "Chapter verses"),
            Plain = true,
            ItemsSource = rows,
            ItemTemplate = item => BuildRow((ReadingRow)item!, lineClass, fontScale, bookName, chapter, study),
            ItemKey = item => RowKey((ReadingRow)item!, study),
            ItemHeight = null,
            EstimatedItemHeight = interlinearFeed
                ? ReadingInterlinear.EstimatedItemHeight(_interlinearWidth)
                : ChapterReadingFeed.EstimatedRowHeight,
            EstimateItemSize = item => item is ReadingRow verseRow
                ? ChapterReadingFeed.EstimateRowHeight(verseRow, MainFeedWidth(), fontScale, interlinearFeed)
                : ChapterReadingFeed.EstimatedRowHeight,
            Overscan = 2,
            ScrollController = _scroll,
        };
        // The first-mounted instance stays the live one across rebuilds (later objects are prop
        // carriers adopted into it); refresh the field only when it is unmounted — the remount
        // after the empty rows of a chapter swap.
        if (_mainRepeater is not { IsMounted: true })
        {
            _mainRepeater = verseRepeater;
        }
        panel.Children.Add(verseRepeater);
        return panel;
    }

    private static Node Message(string text, string lineClass) => new Div
    {
        Class = lineClass,
        Children = new NodeList { new Text(text) { Class = "sb-muted" } },
    };

    // A batch preloaded by the chapter grid or a committed swipe is already in the loader
    // when this screen builds for the first time; the feed is built from it right here so
    // the chapter's first frame carries the verses instead of an empty body.
    private List<ReadingRow>? CachedRows(string book, int chapter, string translation)
    {
        var state = ReaderSession.State;
        if (translation.Length > 0 && !string.Equals(translation, state.ModuleId, StringComparison.Ordinal))
        {
            return null;
        }
        int count = state.ChapterCount(book);
        int target = count > 0 ? Math.Clamp(chapter, 1, count) : chapter;
        var loaded = state.LoadedChapter(new ChapterRef(book, target));
        return loaded is null ? null : CachedRowsFor(state.ModuleId, book, target, loaded);
    }

    private List<ReadingRow> CachedRowsFor(string moduleId, string book, int chapterNumber, Chapter chapter)
    {
        string key = moduleId + "/" + book + "/" + chapterNumber;
        if (_cacheRows is null || !string.Equals(_cacheKey, key, StringComparison.Ordinal))
        {
            _cacheKey = key;
            _cacheRows = ChapterReadingFeed.Build(chapter);
            _notes = StudyChapterNotes.Map(chapter);
            _chapterData = chapter;
            _chapterDataKey = ReadingInterlinear.ChapterDataKey(moduleId, book, chapterNumber);
        }
        return _cacheRows;
    }

    // Verse text with the stored highlights of the chapter painted in (M3): every hl record of
    // the verse becomes one or more tinted fragments — the whole verse when the record carries
    // no frag selector, the ranges of its selector otherwise. A tap on a painted fragment opens
    // the bubble on that record (oracle _fragMenu). Without records the row is the plain text
    // it always was.
    private Text BuildVerseTextNode(ReadingRow row, double fontScale, ushort verse)
    {
        string verseText = row.Text;
        if (!_verseHighlights.TryGetValue(verse, out var entries) || entries.Count == 0
            || verseText.Trim().Length == 0)
        {
            return new Text(row.Text)
            {
                Class = "sb-verse-text",
                Style = VerseTextStyle(fontScale),
            };
        }
        string trimmed = verseText.Trim();
        int lead = verseText.Length - verseText.TrimStart().Length;
        var spans = new List<(int Start, int End, string Hex, UserEntry Entry)>();
        bool dark = AppSettings.IsDark.Value;
        foreach (var entry in entries)
        {
            string hex = UserEntries.HighlightTint(UserEntries.HighlightHex(entry.Text), dark);
            if (entry.Frag.Length == 0)
            {
                spans.Add((0, trimmed.Length, hex, entry));
                continue;
            }
            foreach (var range in UserEntries.FragRanges(trimmed, entry.Frag))
            {
                spans.Add((range.Start, range.End, hex, entry));
            }
        }
        spans.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        var node = new Text(string.Empty)
        {
            Class = "sb-verse-text",
            Style = VerseTextStyle(fontScale),
        };
        int pos = 0;
        foreach (var span in spans)
        {
            if (span.Start < pos || span.End <= span.Start)
            {
                continue; // overlapping fragments keep the first colour, as the clash test promises
            }
            if (span.Start > pos)
            {
                node.Children.Add(new Text(trimmed.Substring(pos, span.Start - pos)));
            }
            var entry = span.Entry;
            node.Children.Add(KeyboardActivation.Enable(new Text(trimmed.Substring(span.Start, span.End - span.Start))
            {
                Class = "sb-hl-frag",
                Style = "background-color:" + span.Hex + ";",
                AriaLabel = Localization.Tr("Выделение", "Highlight"),
                OnClick = ev => OpenFragMenu(entry, ev),
            }));
            pos = span.End;
        }
        if (pos < trimmed.Length)
        {
            node.Children.Add(new Text(trimmed.Substring(pos)));
        }
        // Rows of the feed are trimmed already, so the lead the trim dropped is empty in
        // practice and the fragments keep the line shape on their own.
        _ = lead;
        return node;
    }

    // User-record flags of the verse (oracle chapter_renderer icons): a note marker opens the
    // note editor, the bookmark flag shows the verse carries a mark. Nothing — an empty shell
    // of a node, so the row shape never depends on the records.
    private Node VerseFlags(ushort verse)
    {
        var flags = new Div { Class = "sb-verse-flags" };
        if (verse > 0 && _verseNotes.TryGetValue(verse, out var notes) && notes.Count > 0)
        {
            ushort v = verse;
            flags.Children.Add(KeyboardActivation.Enable(new Text("✎")
            {
                Class = "sb-verse-flag note",
                AriaLabel = Localization.Tr("Заметка стиха", "Verse note"),
                OnClick = ev =>
                {
                    ev.StopPropagation();
                    OpenNoteEditor(v, notes[0].Frag);
                },
            }));
        }
        if (verse > 0 && _verseMarks.ContainsKey(verse))
        {
            flags.Children.Add(new Text("⚑") { Class = "sb-verse-flag mark" });
        }
        return flags;
    }

    private Node BuildRow(ReadingRow row, string lineClass, double fontScale, string bookName, int chapter, bool study)
    {
        if (row.Kind == ReadingRowKind.ChapterHeading)
        {
            return new Div
            {
                Class = lineClass,
                Children =
                {
                    new Div
                    {
                        Class = "sb-reading-heading",
                        Children =
                        {
                            new Text(bookName)
                            {
                                Class = "sb-reading-title",
                                Style = "font-size:" + Pixels(19 * fontScale) + ";",
                            },
                            new Text(Localization.Tr("Глава", "Chapter") + " "
                                + chapter.ToString(CultureInfo.InvariantCulture))
                            {
                                Class = "sb-reading-chapter",
                            },
                        },
                    },
                },
            };
        }
        var reference = new Ref<Element>();
        _verseRefs[row.Verse] = reference;
        ushort verse = row.Verse;
        if (!study && row.Verse > 0 && _feeds.Source is not null
            && BuildInterlinearRow(row, lineClass, reference) is { } interlinearRow)
        {
            return interlinearRow;
        }
        Text text;
        if (study)
        {
            // Study mode owns the whole verse line: the note spans carry the plain text plus
            // the markers, so the node starts empty (a pre-filled Content would draw twice).
            text = new Text(string.Empty)
            {
                Class = "sb-verse-text",
                Style = VerseTextStyle(fontScale),
            };
            PopulateStudyVerseText(text, row, verse);
        }
        else
        {
            text = BuildVerseTextNode(row, fontScale, verse);
        }
        string verseClass = "sb-verse";
        if (study)
        {
            verseClass += _studyVerse.Value == verse ? " study active" : " study";
        }
        return new Div
        {
            Class = lineClass,
            Children =
            {
                new Div
                {
                    Class = verseClass,
                    Ref = reference,
                    OnPointerDown = TrackPressStart,
                    OnPointerMove = TrackPressMove,
                    OnPointerUp = TrackPressEnd,
                    OnClick = ev => OnVerseTap(verse, ev),
                    Children =
                    {
                        new Text(verse == 0 ? string.Empty : verse.ToString(CultureInfo.InvariantCulture))
                        {
                            Class = "sb-verse-num",
                        },
                        VerseFlags(verse),
                        text,
                    },
                },
            },
        };
    }

    // Study verse text as inline spans: the words keep the positions of the note spans of the
    // chapter model, and every marker is its own hit-tested superscript span. If a module shape
    // does not reproduce the feed's plain row exactly, the row falls back to plain text rather
    // than risking a paraphrase.
    private void PopulateStudyVerseText(Text text, ReadingRow row, ushort verse)
    {
        var notes = StudyChapterNotes.Of(_notes, verse);
        if (_chapterData is null)
        {
            text.Content = row.Text;
            return;
        }
        var parts = StudyChapterNotes.InlineParts(_chapterData, verse);
        var plain = new System.Text.StringBuilder();
        foreach (var part in parts)
        {
            if (!part.IsNote)
            {
                plain.Append(part.Text);
            }
        }
        if (!string.Equals(plain.ToString(), row.Text, StringComparison.Ordinal))
        {
            text.Content = row.Text;
            return;
        }
        foreach (var part in parts)
        {
            if (!part.IsNote)
            {
                if (part.Text.Length > 0)
                {
                    text.Children.Add(new AwAUI.UI.Span(part.Text));
                }
                continue;
            }
            if (!StudyInteractionGuards.IsValidNoteIndex(part.NoteIndex, notes.Notes.Count))
            {
                continue;
            }
            int noteIndex = part.NoteIndex;
            var note = notes.Notes[noteIndex];
            string marker = StudyNoteMarkers.Of(note, noteIndex);
            string markerLabel = note.IsXref
                ? Localization.Tr("Параллельное место", "Cross-reference")
                : Localization.Tr("Сноска", "Footnote") + " " + marker;
            text.Children.Add(KeyboardActivation.Enable(new AwAUI.UI.Span(marker)
            {
                Class = "sb-note-mark",
                AriaLabel = markerLabel,
                OnClick = ev => OpenNoteMarker(verse, noteIndex, ev),
            }));
        }
    }

    private void OpenNoteMarker(ushort verse, int noteIndex, PointerEvent e)
    {
        e.StopPropagation();
        e.PreventDefault();
        OpenNoteMarker(verse, noteIndex);
    }

    private void OpenNoteMarker(ushort verse, int noteIndex)
    {
        if (verse == 0 || ReaderSession.Failure is not null)
        {
            return;
        }
        ReaderSession.SaveVerse(verse);
        _savedVerse = verse;
        _studyVerse.Value = verse;
        _studyTab.Value = ReadingStudyPanel.NotesTabIndex;
        _selectedNoteIndex = noteIndex;
        _studyNotice.Value = string.Empty;
    }

    // One verse of the interlinear in a feed row: the surface of the laid out verse at the
    // width the composer used, inside the same line box the text rows sit in. The surface
    // carries no padding of its own and the row no CSS transform, so the painter's content box
    // origin is the surface origin and a tap converts with the surface rect alone.
    private Node? BuildInterlinearRow(ReadingRow row, string lineClass, Ref<Element> reference)
    {
        if (_feeds.Source is not { } source || source.Layout(row.Verse) is not { } layout)
        {
            return null;
        }
        var painter = source.Painter(layout);
        int? selected = _wordVerse.Value == row.Verse && _wordIndex.Value >= 0 ? _wordIndex.Value : null;
        painter.Highlights = InterlinearHighlightsOf(source, row.Verse, layout);
        Node surface = InterlinearVerseView.Build(painter, selected);
        if (surface is DrawingSurface drawn)
        {
            drawn.OnClick = ev => OnWordClick(painter, ev);
            // Keyboard access to the words (review of the a11y Tab fix): the surface is one tab
            // stop per verse — arrows walk the original words in box order (the highlight follows
            // the cursor), Enter opens the word card of the cursor word. Word-per-stop would put
            // hundreds of stops into the chapter, so the surface groups them instead.
            drawn.TabIndex = 0;
            drawn.AriaLabel = Localization.Tr("Слова подстрочника", "Interlinear words");
            var surfaceRef = new Ref<Element>();
            drawn.Ref = surfaceRef;
            _interlinearSurfaces[row.Verse] = surfaceRef;
            // the cursor seeds from the screen-level position, not a fresh -1: both the open
            // word card (_wordIndex) and the last arrow step (_wordCursorBox) survive the rebuild
            int cursor = _wordCursorVerse == row.Verse && _wordCursorBox >= 0
                ? _wordCursorBox
                : selected ?? -1;
            drawn.OnKeyDown = ev => cursor = OnWordKey(painter, row.Verse, ev, cursor);
        }
        return new Div
        {
            Class = lineClass,
            Children =
            {
                new Div
                {
                    Class = "sb-interlinear",
                    Ref = reference,
                    Style = "width:" + Pixels(layout.Width) + ";height:" + Pixels(layout.Height) + ";",
                    Children = { surface },
                },
            },
        };
    }

    // Stored highlights of one verse as the interlinear paints them (OQ 36, owner decision
    // 2026-12-22): the fragment resolves in the translation row of the laid out verse — in a
    // gloss pairing exact-only, because the stored pre/post context is written from the
    // reading translation, whose wording and word order are not the gloss row's — every
    // translation word it touches by any edge paints its whole pair — the original word and
    // its translation together, in both rows, every word whole. A pair without alignment
    // paints what exists. Overlapping fragments keep the first colour, exactly as in the text rows: sorted by the start, a fragment that opens inside an earlier one drops whole — its tail never paints.
    private Dictionary<int, Color>? InterlinearHighlightsOf(ReadingInterlinearSource source, ushort verse,
        InterlinearVerseLayout layout)
    {
        if (!_verseHighlights.TryGetValue(verse, out var entries) || entries.Count == 0)
        {
            return null;
        }
        var map = InterlinearHighlights.Build(layout, source.Translation(verse));
        if (map.IsEmpty || map.Text.Length == 0)
        {
            return null;
        }
        bool dark = AppSettings.IsDark.Value;
        var spans = new List<(Utf16Range Range, Color Color)>();
        foreach (var entry in entries)
        {
            var ranges = entry.Frag.Length == 0
                ? new List<Utf16Range> { new(0, map.Text.Length) }
                : InterlinearHighlights.Resolve(map, entry.Frag);
            if (ranges.Count == 0)
            {
                continue;
            }
            var color = Color.Parse(UserEntries.HighlightTint(UserEntries.HighlightHex(entry.Text), dark));
            foreach (var range in ranges)
            {
                spans.Add((range, color));
            }
        }
        // the rule of the text rows: sorted by the start, a fragment that opens inside an
        // earlier one drops whole — its tail never paints — and the first colour keeps the overlap
        var painted = new Dictionary<int, Color>();
        foreach (var (range, color) in InterlinearHighlights.FirstColourSpans(spans))
        {
            foreach (int box in InterlinearHighlights.PaintedBoxes(layout, map, new[] { range }))
            {
                if (!painted.ContainsKey(box))
                {
                    painted[box] = color;
                }
            }
        }
        return painted.Count > 0 ? painted : null;
    }

    // Row identity of the feed carries the Study state the row paints (mode, footnote markers,
    // the active verse), so switching the mode or arriving notes make the repeater realize the
    // rows again instead of keeping the ones it built before. The interlinear rows carry the
    // layout generation (a retune re-realizes them) but NOT the selected word: a key change
    // re-realizes the row, the focused surface element is destroyed and the keyboard word walk
    // loses focus mid-gesture — the selection repaints in place instead (RepaintInterlinearSelection).
    private object RowKey(ReadingRow row, bool study)
    {
        int key = ChapterReadingFeed.KeyOf(row);
        // The user records of the verse (M3) repaint with the row: the entries tick joins every
        // key, so a write in any verse re-realizes the feed instead of keeping the old tint.
        string entriesKey = ":u" + _entriesTick.Value.ToString(CultureInfo.InvariantCulture);
        if (study)
        {
            var notes = StudyChapterNotes.Of(_notes, row.Verse);
            return "study:" + key.ToString(CultureInfo.InvariantCulture)
                + ":" + notes.Notes.Count.ToString(CultureInfo.InvariantCulture)
                + (_studyVerse.Value == row.Verse ? ":active" : string.Empty)
                + entriesKey;
        }
        if (_feeds.Source is not { } source)
        {
            return key.ToString(CultureInfo.InvariantCulture) + entriesKey;
        }
        return "interlinear:" + source.Generation.ToString(CultureInfo.InvariantCulture)
            + ":" + key.ToString(CultureInfo.InvariantCulture)
            + entriesKey;
    }

    // Tap or drag: the pointer path is measured from the raw pointer events of the verse row
    // and the swipe panel between down and up, so a drag longer than TapSlop is known at the
    // pointer-up regardless of the coordinates the click event carries.
    private void TrackPressStart(PointerEvent e)
    {
        if (!e.IsPrimary)
        {
            return;
        }
        _downX = e.Position.X;
        _downY = e.Position.Y;
        _pressDown = true;
        _pressMoved = false;
        _tapDragged = false;
    }

    private void TrackPressMove(PointerEvent e)
    {
        if (!e.IsPrimary || !_pressDown)
        {
            return;
        }
        if (Math.Abs(e.Position.X - _downX) > TapSlop || Math.Abs(e.Position.Y - _downY) > TapSlop)
        {
            _pressMoved = true;
        }
    }

    private void TrackPressEnd(PointerEvent e)
    {
        if (!e.IsPrimary)
        {
            return;
        }
        if (_pressDown)
        {
            TrackPressMove(e);
        }
        _pressDown = false;
        _tapDragged = _pressMoved;
    }

    // True when the click is the tail of a drag and must not toggle the panel or close it: the
    // pointer travelled more than TapSlop between down and up. A click synthesized by the
    // keyboard carries no pointer path and stays a tap.
    private bool IsDragEnd(PointerEvent e)
    {
        if (e.IsSynthetic)
        {
            return false;
        }
        if (_tapDragged || _pressMoved)
        {
            return true;
        }
        return Math.Abs(e.Position.X - _downX) > TapSlop || Math.Abs(e.Position.Y - _downY) > TapSlop;
    }

    // A tap on a verse still remembers the reading position (M4). In Study mode it also opens
    // the verse panel on that verse and closes it on a second tap; a click that ends a
    // drag-selection keeps the selection instead of toggling the panel.
    private void OnVerseTap(ushort verse, PointerEvent e)
    {
        if (verse == 0 || ReaderSession.Failure is not null)
        {
            return;
        }
        if (!StudyMode)
        {
            ReaderSession.SaveVerse(verse);
            _savedVerse = verse;
            return;
        }
        if (ClickIn(e.Target, "sb-note-mark"))
        {
            return;
        }
        // A long-press touch selection can still end in a click on Android: that click belongs
        // to the selection gesture and must not also open the verse panel.
        if ((_selection ?? Root?.Selection)?.HasSelection == true)
        {
            return;
        }
        // A pointer that travelled is a drag (a text selection on the desktop, a swipe), not a
        // tap on the verse: the click that ends it stores no position and must not toggle the
        // panel.
        if (IsDragEnd(e))
        {
            return;
        }
        ReaderSession.SaveVerse(verse);
        _savedVerse = verse;
        if (_studyVerse.Value == verse)
        {
            _studyVerse.Value = 0;
            _selectedNoteIndex = -1;
            return;
        }
        _studyVerse.Value = verse;
        _selectedNoteIndex = -1;
        _studyNotice.Value = string.Empty;
        _ = EnsureStudyDataAsync();
    }

    // A click anywhere outside the verse rows of the feed closes the panel: the margins, the
    // chapter heading and the empty space under the last verse are all outside. The word card
    // of the interlinear closes the same way, except for the interlinear surface itself: a
    // click there is a word tap, handled by the surface, and must not close the card it opened.
    private void OnPanelClick(PointerEvent e)
    {
        if (IsDragEnd(e))
        {
            return;
        }
        if (_wordVerse.Value > 0 && !ClickIn(e.Target, "sb-word-card")
            && !ClickIn(e.Target, "sb-interlinear"))
        {
            ClearWordCard();
        }
        if (!StudyMode || _studyVerse.Value == 0)
        {
            return;
        }
        if (ClickIn(e.Target, SelectionHitTest.VerseClass))
        {
            return;
        }
        _studyVerse.Value = 0;
        _selectedNoteIndex = -1;
        _popupOpen.Value = false;
    }

    // True when the clicked element is the class or sits inside one, before the swipe panel.
    private static bool ClickIn(Element? target, string className)
    {
        for (var element = target; element is not null; element = element.Parent)
        {
            if (element.HasClass(className))
            {
                return true;
            }
            if (element.HasClass(SelectionHitTest.SwipePanelClass))
            {
                break;
            }
        }
        return false;
    }

    private static string Pixels(double value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture) + "px";

    // Verse text takes the stored reading family (OQ 96) with the serif fallback of the shell;
    // the interlinear keeps its own composed faces, which are picked by font id, not by CSS.
    private static string VerseTextStyle(double fontScale) =>
        "font-family:\"" + AppSettings.ReadingFont.Value + "\",serif;font-size:"
        + Pixels(19 * fontScale) + ";line-height:1.5;";

    // ------------------------------------------------------------ chapter load

    private Action? BeginChapterLoad(string book, int chapter, string translation)
    {
        int seq = Interlocked.Increment(ref _loadSeq);
        if (ReaderSession.Failure is not null)
        {
            return Invalidate(seq);
        }
        var state = ReaderSession.State;
        if (translation.Length > 0 && !string.Equals(translation, state.ModuleId, StringComparison.Ordinal))
        {
            ReaderSession.SelectTranslation(translation);
            state = ReaderSession.State;
        }
        _moduleId = state.ModuleId;
        int chapterCount = state.ChapterCount(book);
        _chapterCount = chapterCount;
        int targetChapter = chapterCount > 0 ? Math.Clamp(chapter, 1, chapterCount) : chapter;
        var stored = state.Position;
        bool sameSpot = string.Equals(stored.Module, state.ModuleId, StringComparison.Ordinal)
            && string.Equals(stored.Book, book, StringComparison.Ordinal)
            && stored.Chapter == targetChapter;
        if (sameSpot)
        {
            _savedVerse = stored.Verse;
        }
        else
        {
            _savedVerse = 0;
            ReaderSession.OpenChapter(book, targetChapter, 1);
        }
        // An incoming position wins over the saved focus (ADR 0037): a verse the navigation
        // asked for is revealed after the chapter lands.
        if (_pendingMainVerse > 0 && string.Equals(_pendingMainBook, book, StringComparison.Ordinal)
            && _pendingMainChapter == targetChapter)
        {
            _savedVerse = _pendingMainVerse;
            _seekAfterLoad = true;
        }
        else if (_savedVerse > 0)
        {
            _seekAfterLoad = true;
        }
        // Armed or not, the pending dies with this load: a stale one belongs to the location
        // that never arrived and must not win over the saved verse of an unrelated chapter.
        _pendingMainVerse = 0;
        _pendingMainBook = string.Empty;
        _pendingMainChapter = 0;
        var reference = new ChapterRef(book, targetChapter);
        _error.Value = null;
        _studyVerse.Value = 0;
        _popupOpen.Value = false;
        _studyData.Value = null;
        _studyKey = string.Empty;
        ClearWordCard();
        _mainSeekActive = false;
        _scroll.JumpTo(0, 0);
        var loaded = state.LoadedChapter(reference);
        if (loaded is not null)
        {
            _rows.Value = CachedRowsFor(state.ModuleId, book, targetChapter, loaded);
            return Invalidate(seq);
        }
        if (_rows.Peek().Count > 0)
        {
            _rows.Value = new List<ReadingRow>();
        }
        _ = LoadChapterAsync(state, reference, seq);
        return Invalidate(seq);
    }

    private Action Invalidate(int seq) => () =>
    {
        if (Volatile.Read(ref _loadSeq) == seq)
        {
            Interlocked.Increment(ref _loadSeq);
        }
    };

    private async Task LoadChapterAsync(ReaderShellState state, ChapterRef reference, int seq)
    {
        try
        {
            await state.NavigateToAsync(reference).ConfigureAwait(false);
        }
        catch (Exception e)
        {
            if (Volatile.Read(ref _loadSeq) == seq)
            {
                _error.Value = e.Message;
            }
            return;
        }
        if (Volatile.Read(ref _loadSeq) != seq)
        {
            return;
        }
        var chapter = state.LoadedChapter(reference);
        if (chapter is null)
        {
            return;
        }
        _notes = StudyChapterNotes.Map(chapter);
        _chapterData = chapter;
        _chapterDataKey = ReadingInterlinear.ChapterDataKey(_moduleId, reference.Book, reference.Chapter);
        _cacheKey = _moduleId + "/" + reference.Book + "/" + reference.Chapter;
        _cacheRows = null;
        _rows.Value = ChapterReadingFeed.Build(chapter);
    }

    // ------------------------------------------------------------ verse position

    private void OnVerseScrollEnd() => RecordScrollEndPosition(0);

    // positionOverride: a completed seek records the verse it restored — that is where the
    // reader is, while the reading line leaves one or two verses visible above it. Writing
    // the top row instead drifted the stored verse up on every cold restore (the oracle
    // keeps the restored verse too: it never rewrites the position from a scroll).
    private void RecordScrollEndPosition(ushort positionOverride)
    {
        if (ReaderSession.Failure is not null || _panelRef.Current is not { } panel)
        {
            return;
        }
        if (_mainSeekActive)
        {
            // Intermediate seek jumps are not the reader's position: recording them would
            // overwrite the stored verse and drag the linked pane along (ADR 0034/0037).
            return;
        }
        double viewportTop = panel.BoundingRect.Top;
        ushort top = 0;
        double best = double.MaxValue;
        foreach (var pair in _verseRefs)
        {
            if (pair.Key == 0 || pair.Value.Current is not { } element || !element.IsRendered)
            {
                continue;
            }
            var rect = element.BoundingRect;
            if (rect.Height <= 0 || rect.Bottom <= viewportTop)
            {
                continue;
            }
            if (rect.Top < best)
            {
                best = rect.Top;
                top = pair.Key;
            }
        }
        ushort position = positionOverride > 0 ? positionOverride : top;
#if DEBUG
        if (positionOverride > 0 && Environment.GetEnvironmentVariable("STUDYBIBLE_SEEK_TRACE") == "1")
        {
            // Seek completion: the resting record is traceable even when the stored verse
            // already matches and no rewrite is needed.
            Console.Error.WriteLine("main-scroll-end top=" + top.ToString(CultureInfo.InvariantCulture)
                + " pos=" + position.ToString(CultureInfo.InvariantCulture)
                + (position == _savedVerse ? " unchanged" : " written"));
        }
#endif
        if (position > 0 && position != _savedVerse)
        {
            _savedVerse = position;
            ReaderSession.SaveVerse(position);
#if DEBUG
            if (positionOverride == 0 && Environment.GetEnvironmentVariable("STUDYBIBLE_SEEK_TRACE") == "1")
            {
                Console.Error.WriteLine("main-scroll-end top=" + top.ToString(CultureInfo.InvariantCulture));
            }
#endif
        }
        if (top > 0)
        {
            FollowFromMain(top);
        }
    }

    // ------------------------------------------------------------ user records (Stage 4 M3)

    // The records of the open chapter load lazily inside Build: key = module/book/chapter of
    // the feed on screen. ChapterEntries is one indexed SQLite read, so a build-time probe is
    // cheap and never leaves the chapter without its highlights after navigation.
    private void EnsureChapterEntries()
    {
        string moduleId = EntriesModuleId();
        string key = moduleId + "/" + _book + "/" + _chapter.ToString(CultureInfo.InvariantCulture);
        if (string.Equals(_entriesKey, key, StringComparison.Ordinal))
        {
            return;
        }
        _entriesKey = key;
        ReloadEntries();
    }

    private string EntriesModuleId() =>
        _moduleId.Length > 0 ? _moduleId
        : ReaderSession.Failure is null ? ReaderSession.State.ModuleId : string.Empty;

    // Re-read the chapter records and rebuild the per-verse index; the tick bump repaints the feed.
    private void ReloadEntries()
    {
        _verseHighlights = new Dictionary<ushort, List<UserEntry>>();
        _verseNotes.Clear();
        _verseMarks.Clear();
        _verseTags.Clear();
        if (ReaderSession.Failure is null)
        {
            foreach (var entry in ReaderSession.Services.ChapterEntries(EntriesModuleId(), _book, _chapter))
            {
                switch (entry.Kind)
                {
                    case UserKind.Highlight:
                        if (!_verseHighlights.TryGetValue(entry.Verse, out var hls))
                        {
                            hls = new List<UserEntry>();
                            _verseHighlights[entry.Verse] = hls;
                        }
                        hls.Add(entry);
                        break;
                    case UserKind.Note:
                        if (!_verseNotes.TryGetValue(entry.Verse, out var notes))
                        {
                            notes = new List<UserEntry>();
                            _verseNotes[entry.Verse] = notes;
                        }
                        notes.Add(entry);
                        break;
                    case UserKind.Mark:
                        if (!_verseMarks.ContainsKey(entry.Verse))
                        {
                            _verseMarks[entry.Verse] = entry;
                        }
                        break;
                    case UserKind.Tag:
                        if (!_verseTags.ContainsKey(entry.Verse))
                        {
                            _verseTags[entry.Verse] = entry;
                        }
                        break;
                }
            }
        }
        _entriesTick.Value = _entriesTick.Value + 1;
    }

    private string ContextOfVerse(ushort verse) => UserEntries.ContextOf(VerseText(verse));

    // Persisted highlight of the selection (oracle chapter_renderer highlight): the colour name
    // is the record text, the frag selector pins the fragment inside the verse; a selection that
    // covers the verse (or cannot be told apart) writes a whole-verse record. A fragment the
    // verse does not carry writes nothing — silently painting the wrong verse whole is worse.
    private void SaveSelectionHighlight(int colorIndex)
    {
        if (_fragEntry is not null)
        {
            // Recolour of an existing record opened from its painted fragment (oracle _fragMenu).
            ReaderSession.Services.UpdateUserEntry(_fragEntry.Id, UserEntries.HighlightColors[colorIndex].Name);
            _fragEntry = null;
            _popupOpen.Value = false;
            ReloadEntries();
            return;
        }
        ushort verse = BubbleVerse();
        if (verse == 0 || colorIndex < 0 || colorIndex >= UserEntries.HighlightColors.Count)
        {
            return;
        }
        string verseText = VerseText(verse);
        string? frag = UserEntries.PlanHighlightFrag(verseText, _selectionText, out _);
        if (frag is null)
        {
            _studyNotice.Value = Localization.Tr(
                "Не удалось найти выделенный текст в стихе", "Could not locate the selected text in the verse");
            _popupOpen.Value = false;
            ClearSelection();
            return;
        }
        if (_verseHighlights.TryGetValue(verse, out var existingHighlights)
            && UserEntries.HighlightClashes(verseText, existingHighlights, frag))
        {
            _studyNotice.Value = Localization.Tr(
                "Часть текста уже выделена — сначала снимите выделение", "Part of the text is already highlighted");
            _popupOpen.Value = false;
            ClearSelection();
            return;
        }
        ReaderSession.Services.AddUserEntry(UserKind.Highlight, EntriesModuleId(), _book, _chapter, verse,
            UserEntries.HighlightColors[colorIndex].Name, ContextOfVerse(verse), frag);
        _popupOpen.Value = false;
        _selectionText = string.Empty;
        ClearSelection();
        ReloadEntries();
    }

    // The verse the bubble acts on: the verse the selection started in, else the panel verse.
    private ushort BubbleVerse() => _selectionVerse > 0
        ? _selectionVerse
        : _studyVerse.Value > 0 ? _studyVerse.Value : (ushort)Math.Max(0, _savedVerse);

    // Frag the note of this bubble writes to: the selector of the fragment record the bubble
    // edits, the planned selector of the fresh selection, or empty for a whole-verse note.
    private string BubbleNoteFrag()
    {
        if (_fragEntry is not null)
        {
            return _fragEntry.Frag;
        }
        ushort verse = BubbleVerse();
        if (verse == 0 || _selectionText.Length == 0)
        {
            return string.Empty;
        }
        return UserEntries.PlanHighlightFrag(VerseText(verse), _selectionText, out _) ?? string.Empty;
    }

    // Delete of the bubble: an opened fragment record drops its whole gesture batch (oracle
    // _fragMenu: same created + colour + module); a fresh selection drops every record of the
    // verse it overlaps, then the selection itself.
    private void DeleteSelectionHighlight()
    {
        bool removed = false;
        if (_fragEntry is { } fragEntry)
        {
            foreach (var list in _verseHighlights.Values)
            {
                foreach (var entry in list)
                {
                    if (entry.Created == fragEntry.Created
                        && string.Equals(entry.Text, fragEntry.Text, StringComparison.Ordinal)
                        && string.Equals(entry.Module, fragEntry.Module, StringComparison.Ordinal))
                    {
                        ReaderSession.Services.RemoveUserEntry(entry.Id);
                        removed = true;
                    }
                }
            }
            if (!removed)
            {
                ReaderSession.Services.RemoveUserEntry(fragEntry.Id);
            }
            _fragEntry = null;
        }
        else
        {
            ushort verse = BubbleVerse();
            if (verse > 0 && _verseHighlights.TryGetValue(verse, out var entries))
            {
                string verseText = VerseText(verse).Trim();
                string? frag = UserEntries.PlanHighlightFrag(verseText, _selectionText, out bool whole);
                int s = 0, e = verseText.Length;
                if (!whole && frag is { Length: > 0 })
                {
                    var ranges = UserEntries.FragRanges(verseText, frag);
                    if (ranges.Count > 0)
                    {
                        s = ranges[0].Start;
                        e = ranges[0].End;
                    }
                }
                foreach (var entry in entries)
                {
                    bool overlap = entry.Frag.Length == 0 || whole;
                    if (!overlap)
                    {
                        foreach (var r in UserEntries.FragRanges(verseText, entry.Frag))
                        {
                            if (r.Start < e && r.End > s)
                            {
                                overlap = true;
                                break;
                            }
                        }
                    }
                    if (overlap)
                    {
                        ReaderSession.Services.RemoveUserEntry(entry.Id);
                    }
                }
            }
        }
        _selectionText = string.Empty;
        _popupOpen.Value = false;
        ClearSelection();
        ReloadEntries();
    }

    // Bookmark of the bubble/verse actions (oracle _toggleMark): kind mark, empty caption, the
    // control fragment of the verse in context; a second action removes the record.
    private void ToggleBookmark(ushort verse)
    {
        if (verse == 0 || ReaderSession.Failure is not null)
        {
            return;
        }
        if (_verseMarks.TryGetValue(verse, out var existing))
        {
            ReaderSession.Services.RemoveUserEntry(existing.Id);
        }
        else
        {
            ReaderSession.Services.AddUserEntry(UserKind.Mark, EntriesModuleId(), _book, _chapter, verse,
                string.Empty, ContextOfVerse(verse));
        }
        ReloadEntries();
    }

    // A tap on a painted highlight fragment opens the bubble on that record: colours recolor
    // it, Delete drops the batch, Note writes the fragment note of the same selector.
    private void OpenFragMenu(UserEntry entry, PointerEvent e)
    {
        e.StopPropagation();
        _fragEntry = entry;
        _selectionVerse = entry.Verse;
        for (int i = 0; i < UserEntries.HighlightColors.Count; i++)
        {
            if (string.Equals(UserEntries.HighlightColors[i].Name, entry.Text, StringComparison.Ordinal))
            {
                _popupColor.Value = i;
                break;
            }
        }
        _popupOpen.Value = true;
    }

    // ------------------------------------------------------------ note editor (oracle NoteDialog)

    // Open the editor for a verse: an existing note of the same frag is edited, otherwise the
    // fields start empty; the tags of the verse ride in the same dialog, as in the oracle.
    private void OpenNoteEditor(ushort verse, string frag)
    {
        if (verse == 0 || ReaderSession.Failure is not null)
        {
            return;
        }
        UserEntry? existing = null;
        if (_verseNotes.TryGetValue(verse, out var notes))
        {
            foreach (var note in notes)
            {
                if (string.Equals(note.Frag, frag, StringComparison.Ordinal))
                {
                    existing = note;
                    break;
                }
            }
            if (existing is null && frag.Length == 0 && notes.Count > 0)
            {
                existing = notes[0];
            }
        }
        var (title, body) = UserEntries.SplitNote(existing?.Text);
        _noteTitle = title;
        _noteBody = body;
        _noteTags = _verseTags.TryGetValue(verse, out var tagEntry)
            ? string.Join(", ", UserEntries.TagNames(tagEntry.Text))
            : string.Empty;
        _noteVerse = verse;
        _noteFrag = existing?.Frag ?? frag;
        _noteOpen = true;
        _popupOpen.Value = false;
        _fragEntry = null;
        ClearSelection();
        _entriesTick.Value = _entriesTick.Value + 1;
    }

    private void CloseNoteEditor()
    {
        _noteOpen = false;
        _entriesTick.Value = _entriesTick.Value + 1;
    }

    private UserEntry? NoteEntryOf(ushort verse, string frag)
    {
        if (_verseNotes.TryGetValue(verse, out var notes))
        {
            foreach (var note in notes)
            {
                if (string.Equals(note.Frag, frag, StringComparison.Ordinal))
                {
                    return note;
                }
            }
        }
        return null;
    }

    // Save of the dialog (oracle NoteDialog save): title and body pack into the record text;
    // both empty means no note — an existing record is deleted. The tags write back to the one
    // tag record of the verse (created, updated or removed).
    private void SaveNoteEditor()
    {
        if (ReaderSession.Failure is not null)
        {
            CloseNoteEditor();
            return;
        }
        string title = _noteTitle.Trim();
        string body = _noteBody.Trim();
        ushort verse = _noteVerse;
        var existing = NoteEntryOf(verse, _noteFrag);
        var services = ReaderSession.Services;
        if (title.Length == 0 && body.Length == 0)
        {
            if (existing is not null)
            {
                services.RemoveUserEntry(existing.Id);
            }
        }
        else if (existing is not null)
        {
            services.UpdateUserEntry(existing.Id, UserEntries.JoinNote(title, body));
        }
        else
        {
            services.AddUserEntry(UserKind.Note, EntriesModuleId(), _book, _chapter, verse,
                UserEntries.JoinNote(title, body), ContextOfVerse(verse), _noteFrag);
        }
        string tags = UserEntries.JoinTags(_noteTags);
        if (_verseTags.TryGetValue(verse, out var tagEntry))
        {
            if (tags.Length == 0)
            {
                services.RemoveUserEntry(tagEntry.Id);
            }
            else
            {
                services.UpdateUserEntry(tagEntry.Id, tags);
            }
        }
        else if (tags.Length > 0)
        {
            services.AddUserEntry(UserKind.Tag, EntriesModuleId(), _book, _chapter, verse,
                tags, ContextOfVerse(verse));
        }
        CloseNoteEditor();
        ReloadEntries();
    }

    private void DeleteNoteEditor()
    {
        if (NoteEntryOf(_noteVerse, _noteFrag) is { } existing && ReaderSession.Failure is null)
        {
            ReaderSession.Services.RemoveUserEntry(existing.Id);
        }
        CloseNoteEditor();
        ReloadEntries();
    }

    private Node BuildNoteEditor(string bookName, int chapter)
    {
        if (!_noteOpen)
        {
            return new Div { Class = "sb-note-overlay closed" };
        }
        string reference = VerseReference(bookName, chapter, _noteVerse);
        bool existing = NoteEntryOf(_noteVerse, _noteFrag) is not null;
        var card = new Div
        {
            Class = "sb-note-card",
            OnClick = ev => ev.StopPropagation(),
            TabIndex = -1,
        };
        card.Children.Add(new Div
        {
            Class = "sb-study-head",
            Children =
            {
                new Text(Localization.Tr("Заметка", "Note") + " — " + reference) { Class = "sb-study-ref" },
                new Div
                {
                    Class = "sb-study-close",
                    AriaLabel = Localization.Tr("Закрыть", "Close"),
                    Children = new NodeList { new Text("×") },
                    OnClick = _ => CloseNoteEditor(),
                },
            },
        });
        card.Children.Add(new TextBox
        {
            Text = _noteTitle,
            Watermark = Localization.Tr("Заголовок", "Title"),
            AriaLabel = Localization.Tr("Заголовок заметки", "Note title"),
            Class = "sb-note-title",
            TextChanged = value => _noteTitle = value ?? string.Empty,
        });
        card.Children.Add(new TextBox
        {
            Text = _noteBody,
            Watermark = Localization.Tr("Текст заметки…", "Note text…"),
            AriaLabel = Localization.Tr("Текст заметки", "Note text"),
            Class = "sb-note-body",
            AcceptsReturn = true,
            TextChanged = value => _noteBody = value ?? string.Empty,
        });
        card.Children.Add(new TextBox
        {
            Text = _noteTags,
            Watermark = Localization.Tr("теги через запятую…", "tags, comma-separated…"),
            AriaLabel = Localization.Tr("Теги стиха", "Verse tags"),
            Class = "sb-note-tags",
            TextChanged = value => _noteTags = value ?? string.Empty,
        });
        var actions = new Div { Class = "sb-note-actions" };
        actions.Children.Add(NoteAction(Localization.Tr("Отмена", "Cancel"), CloseNoteEditor));
        if (existing)
        {
            actions.Children.Add(NoteAction(Localization.Tr("Удалить", "Delete"), DeleteNoteEditor));
        }
        actions.Children.Add(NoteAction(Localization.Tr("Сохранить", "Save"), SaveNoteEditor, primary: true));
        card.Children.Add(actions);
        return new Div
        {
            Class = "sb-note-overlay",
            Children = { card },
            TabIndex = -1,
            OnClick = ev =>
            {
                // A tap on the dimmed ring around the card closes the dialog; taps inside the
                // card are stopped by the card's own handler below.
                CloseNoteEditor();
            },
        };
        static Node NoteAction(string label, Action action, bool primary = false) => new Div
        {
            Class = primary ? "sb-study-action primary" : "sb-study-action",
            Children = new NodeList { new Text(label) },
            OnClick = ev =>
            {
                ev.StopPropagation();
                action();
            },
        };
    }

    // ------------------------------------------------------------ whole-verse colour picker

    // The "Цвет" action of the Study Verse tab: the oracle colours the whole verse (all its
    // highlight records are replaced by one), a second pick of the same colour recolours and
    // "Убрать" drops every record of the verse.
    private void SetWholeVerseHighlight(ushort verse, int colorIndex)
    {
        if (verse == 0 || ReaderSession.Failure is not null)
        {
            return;
        }
        var services = ReaderSession.Services;
        if (_verseHighlights.TryGetValue(verse, out var existing))
        {
            foreach (var entry in existing)
            {
                services.RemoveUserEntry(entry.Id);
            }
        }
        if (colorIndex >= 0 && colorIndex < UserEntries.HighlightColors.Count)
        {
            services.AddUserEntry(UserKind.Highlight, EntriesModuleId(), _book, _chapter, verse,
                UserEntries.HighlightColors[colorIndex].Name, ContextOfVerse(verse));
        }
        _colorPickOpen = false;
        ReloadEntries();
    }

    private Node BuildColorPicker()
    {
        if (!_colorPickOpen || _studyVerse.Value == 0)
        {
            return new Div { Class = "sb-colorpick closed" };
        }
        ushort verse = _studyVerse.Value;
        var row = new Div { Class = "sb-sel-colors" };
        for (int i = 0; i < UserEntries.HighlightColors.Count; i++)
        {
            int index = i;
            row.Children.Add(new Div
            {
                Class = "sb-sel-swatch",
                Style = "background-color:" + UserEntries.HighlightColors[i].Hex + ";",
                AriaLabel = UserEntries.HighlightColors[i].Name,
                OnClick = ev =>
                {
                    ev.StopPropagation();
                    SetWholeVerseHighlight(verse, index);
                },
            });
        }
        var card = new Div { Class = "sb-colorpick-card" };
        card.Children.Add(row);
        if (_verseHighlights.ContainsKey(verse))
        {
            card.Children.Add(new Div
            {
                Class = "sb-study-action",
                Children = new NodeList { new Text(Localization.Tr("Убрать", "Remove")) },
                OnClick = ev =>
                {
                    ev.StopPropagation();
                    SetWholeVerseHighlight(verse, -1);
                },
            });
        }
        card.Children.Add(new Div
        {
            Class = "sb-study-action",
            Children = new NodeList { new Text(Localization.Tr("Отмена", "Cancel")) },
            OnClick = ev =>
            {
                ev.StopPropagation();
                _colorPickOpen = false;
                _entriesTick.Value = _entriesTick.Value + 1;
            },
        });
        return new Div
        {
            Class = "sb-colorpick",
            Children = { card },
            TabIndex = -1,
            OnClick = _ =>
            {
                _colorPickOpen = false;
                _entriesTick.Value = _entriesTick.Value + 1;
            },
        };
    }

    // ------------------------------------------------------------ swipe between chapters

    // One recognizer travels with the screen while the panel element changes with the mode:
    // AwAUI throws when a recognizer is added to a second element, so it is taken off the
    // element it still belongs to before the new panel takes it.
    private Action? AttachPan()
    {
        if (_panelRef.Current is { } element && !ReferenceEquals(_pan.Target, element))
        {
            _pan.Target?.RemoveGestureRecognizer(_pan);
            element.AddGestureRecognizer(_pan);
        }
        return DetachPan;
    }

    private void DetachPan()
    {
        _pan.Target?.RemoveGestureRecognizer(_pan);
    }

    private string SwipeStyle()
    {
        string transform = "transform:translateX(" + _swipeX.Value.ToString("0.##", CultureInfo.InvariantCulture) + "px);";
        string style = _swipeAnimating.Value
            ? transform + TransformTransition
            : transform + "transition:none;";
        return style + SwipeSize();
    }

    // Study mode sizes the feed itself: the shell publishes the viewport, and the sheet or the
    // pane under it takes an explicit share of it (a percentage height chain does not resolve
    // through the split container). A narrow reading screen with the interlinear switch row
    // above the feed sizes it the same way, one row shorter.
    private string SwipeSize()
    {
        double height = BodyHeight();
        if (StudyMode)
        {
            if (height <= 0)
            {
                return string.Empty;
            }
            double feed = AppSettings.IsNarrow && _studyVerse.Value > 0 ? height - SheetHeight(height) : height;
            return "height:" + WholePixels(feed) + ";";
        }
        if (!_narrowBar)
        {
            return string.Empty;
        }
        return height > 0 ? "height:" + WholePixels(Math.Max(0, height - InterlinearBarHeight)) + ";" : string.Empty;
    }

    // AwAUI's X-only pan recognizer zeroes the vertical component of PanEvent.Total, so the
    // swipe start zone needs the raw vertical travel since pointer down for its 1.5 ratio.
    // The same handler is the pointer-down half of the pan/selection gate: a mouse or pen drag
    // that starts on verse text belongs to the text selection, not to the chapter swipe.
    private void OnPanelPointerDown(PointerEvent e)
    {
        if (!e.IsPrimary)
        {
            return;
        }
        _panOriginY = e.Position.Y;
        _panOriginSet = true;
        TrackPressStart(e);
        bool onVerseText = SelectionHitTest.IsVerseText(e.Target);
        _swipeSuppressed = SelectionPanGate.SuppressesSwipe(e.PointerType, onVerseText, StudyMode);
        if (onVerseText && VerseOf(e.Target) is { } verse)
        {
            _selectionVerse = verse;
        }
        if (_popupOpen.Value)
        {
            _popupOpen.Value = false;
            _selectionText = string.Empty;
        }
    }

    // A finished pointer gesture is the moment the desktop selection is either there or not:
    // the bubble follows it, and a drag that only moved the caret leaves no bubble behind.
    private void OnPanelPointerUp(PointerEvent e)
    {
        if (!e.IsPrimary)
        {
            return;
        }
        TrackPressEnd(e);
        if (ReaderSession.Failure is not null)
        {
            return;
        }
        bool open = SnapshotSelection();
        if (open)
        {
            // A fresh selection opens the bubble in write mode; the frag editing of a painted
            // fragment only comes from the fragment's own click.
            _fragEntry = null;
        }
        if (open != _popupOpen.Value)
        {
            _popupOpen.Value = open;
        }
    }

    // The verse row a hint of the text belongs to: the bubble is placed above that row.
    private ushort? VerseOf(Element? target)
    {
        for (var element = target; element is not null; element = element.Parent)
        {
            foreach (var pair in _verseRefs)
            {
                if (ReferenceEquals(pair.Value.Current, element))
                {
                    return pair.Key;
                }
            }
            if (element.HasClass(SelectionHitTest.SwipePanelClass))
            {
                break;
            }
        }
        return null;
    }

    private double PanVertical(PanEvent e) => _panOriginSet ? e.Position.Y - _panOriginY : 0;

    private void OnPanStarted(PanEvent e)
    {
        if (_swipeSuppressed)
        {
            return;
        }
        _swipe.Started();
        _swipeAnimating.Value = false;
        _swipeX.Value = 0;
    }

    private void OnPanChanged(PanEvent e)
    {
        if (_pressDown && (Math.Abs(e.Position.X - _downX) > TapSlop || Math.Abs(e.Position.Y - _downY) > TapSlop))
        {
            _pressMoved = true;
        }
        if (_swipeSuppressed || !_swipe.Changed(e.Total.X, PanVertical(e)))
        {
            return;
        }
        _swipeX.Value = _swipe.Offset;
    }

    private void OnPanEnded(PanEvent e)
    {
        if (_swipeSuppressed)
        {
            return;
        }
        bool animating = _swipe.Ended(e.Total.X, e.Velocity.X, PanelWidth(), _chapter > 1,
            _chapterCount <= 0 || _chapter < _chapterCount);
        ApplySwipe(animating);
    }

    private void OnPanCancelled(PanEvent e)
    {
        if (_swipeSuppressed)
        {
            return;
        }
        ApplySwipe(_swipe.Cancelled());
    }

    // Arm the transition while the offset still sits under the finger, then move the offset:
    // the CSS transition interpolates that jump over 220 ms. A release with nothing visible
    // to animate resets at once, so no transitionend is awaited.
    private void ApplySwipe(bool animating)
    {
        _swipeAnimating.Value = animating;
        _swipeX.Value = _swipe.Offset;
    }

    // The estimate feeds on the viewport width, but a mounted-not-yet-laid-out element
    // reports 0 — worse than the fallback (a zero measure collapses the estimate to the
    // minimum line count and inflates every row), so only a positive width wins.
    private double MainFeedWidth()
    {
        double width = _scroll.Element?.BoundingRect.Width ?? 0;
        return width > 0 && !double.IsNaN(width) && !double.IsInfinity(width) ? width : 800;
    }

    private double PanelWidth()
    {
        double width = _panelRef.Current?.BoundingRect.Width ?? 0;
        if (width > 0 && !double.IsNaN(width) && !double.IsInfinity(width))
        {
            return width;
        }
        double viewport = Root?.ViewportSize.Width ?? 0;
        return viewport > 0 ? viewport : 360;
    }

    private void OnPanelTransitionEnd(TransitionEvent e)
    {
        if (string.Equals(e.PropertyName, "transform", StringComparison.Ordinal) && _swipeAnimating.Value)
        {
            int commit = _swipe.TransitionEnded();
            _swipeAnimating.Value = false;
            _swipeX.Value = 0;
            if (commit != 0 && _router is not null && ReaderSession.Failure is null)
            {
                string moduleId = _moduleId.Length > 0 ? _moduleId : _translation;
                int targetChapter = _chapter + (commit > 0 ? -1 : 1);
                ReaderSession.PreloadChapter(_book, targetChapter);
                var opened = ReaderSession.OpenChapter(_book, targetChapter);
                _ = _router.GoAsync(StudyBibleRoutes.Reading(moduleId, opened.Book, opened.Chapter));
            }
        }
    }
}
