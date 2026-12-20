using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Controls;
using AwAUI.Router;
using AwAUI.UI;
using StudyBible.App;
using StudyBible.Core;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Reading (Stage 3 M4): the chapter of the route in the Reading mode. The chapter is read
// through ReaderSession (the one AppServices in the process) and painted as a virtualized
// verse feed — an ItemsRepeater over the verses of the "chapter" layer, so only the rows on
// screen are laid out. Verse numbers sit left of the text; the chapter heading scrolls with
// the feed. A horizontal pan on the panel switches to the neighbouring chapter of the same
// book and cancels a chapter still on its way (ChapterNavigationLoader). The Study mode and
// verse notes are M5: this screen always renders the plain verse texts.
internal sealed class ReadingScreen : Component
{
    private const string TransformTransition = "transition:transform 220ms cubic-bezier(0.33,1,0.68,1);";

    private readonly ScrollController _scroll = new();
    private readonly Ref<Element> _panelRef = new();
    private readonly Dictionary<ushort, Ref<Element>> _verseRefs = new();
    private readonly State<List<ReadingRow>> _rows = new(new List<ReadingRow>());
    private readonly State<string?> _error = new((string?)null);
    private readonly State<double> _swipeX = new(0);
    private readonly State<bool> _swipeAnimating = new(false);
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
    private List<ReadingRow>? _lastRows;
    private List<ReadingRow>? _cacheRows;
    private string _cacheKey = string.Empty;
    private readonly ChapterSwipeSession _swipe = new();
    private double _panOriginY;
    private bool _panOriginSet;
    private int _loadSeq;
    private int _savedVerse;
    private int _chapterCount;
    private int _chapter = AppSettings.ChapterDefault;
    private string _book = AppSettings.BookDefault;
    private string _translation = AppSettings.TranslationDefault;
    private string _moduleId = string.Empty;

    public ReadingScreen()
    {
        _pan.Started += OnPanStarted;
        _pan.Changed += OnPanChanged;
        _pan.Ended += OnPanEnded;
        _pan.Cancelled += OnPanCancelled;
        _scroll.ScrollEnd += OnVerseScrollEnd;
    }

    protected override void OnUnmount()
    {
        _scroll.ScrollEnd -= OnVerseScrollEnd;
        DetachPan();
    }

    protected override Node Build()
    {
        Router router = this.UseRouter();
        _router = router;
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
        UseEffect(AttachPan, Array.Empty<object?>());

        bool narrow = AppSettings.IsNarrow;
        double fontScale = ReaderSession.Failure is null
            ? Math.Clamp(ReaderSession.Services.Settings.FontScale, ReaderSettings.MinFontScale, ReaderSettings.MaxFontScale)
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
        return new Div
        {
            Class = "sb-reading",
            Children = new NodeList
            {
                BuildHeader(router, book, chapter, translation),
                BuildBody(narrow, fontScale, bookName, chapter, rows),
            },
        };
    }

    private Node BuildHeader(Router router, string book, int chapter, string translation)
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
        return ScreenChrome.Header(
            ScreenChrome.UpButton(router, StudyBibleRoutes.ReadingName, book, translation, chapter,
                Localization.Tr("Назад", "Back")),
            bookName + " " + chapterText,
            translationTitle.Length > 0 ? translationTitle : Localization.Tr("Чтение", "Reading"));
    }

    private Node BuildBody(bool narrow, double fontScale, string bookName, int chapter, List<ReadingRow> rows)
    {
        string lineClass = narrow ? "sb-line narrow" : "sb-line";
        var panel = new Div
        {
            Class = "sb-swipe",
            Ref = _panelRef,
            BindStyle = SwipeStyle,
            OnPointerDown = OnPanelPointerDown,
            OnTransitionEnd = OnPanelTransitionEnd,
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
        }
        if (rows.Count == 0)
        {
            return panel;
        }
        panel.Children.Add(new ItemsRepeater
        {
            Class = "sb-verses",
            ItemsSource = rows,
            ItemTemplate = item => BuildRow((ReadingRow)item!, lineClass, fontScale, bookName, chapter),
            ItemKey = item => ChapterReadingFeed.KeyOf((ReadingRow)item!),
            ItemHeight = null,
            EstimatedItemHeight = ChapterReadingFeed.EstimatedRowHeight,
            Overscan = 2,
            ScrollController = _scroll,
        });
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
        }
        return _cacheRows;
    }

    private Node BuildRow(ReadingRow row, string lineClass, double fontScale, string bookName, int chapter)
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
        return new Div
        {
            Class = lineClass,
            Children =
            {
                new Div
                {
                    Class = "sb-verse",
                    Ref = reference,
                    // M4 only remembers the tapped verse in the reading position; the verse
                    // actions (Study mode, notes, cross references) arrive with M5.
                    OnClick = ev =>
                    {
                        if (verse > 0 && ReaderSession.Failure is null)
                        {
                            ReaderSession.SaveVerse(verse);
                        }
                    },
                    Children =
                    {
                        new Text(verse == 0 ? string.Empty : verse.ToString(CultureInfo.InvariantCulture))
                        {
                            Class = "sb-verse-num",
                        },
                        new Text(row.Text)
                        {
                            Class = "sb-verse-text",
                            Style = "font-size:" + Pixels(19 * fontScale) + ";line-height:1.5;",
                        },
                    },
                },
            },
        };
    }

    private static string Pixels(double value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture) + "px";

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
        var reference = new ChapterRef(book, targetChapter);
        _error.Value = null;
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
        _rows.Value = ChapterReadingFeed.Build(chapter);
    }

    // ------------------------------------------------------------ verse position

    private void OnVerseScrollEnd()
    {
        if (ReaderSession.Failure is not null || _panelRef.Current is not { } panel)
        {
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
        if (top > 0 && top != _savedVerse)
        {
            _savedVerse = top;
            ReaderSession.SaveVerse(top);
        }
    }

    // ------------------------------------------------------------ swipe between chapters

    private Action? AttachPan()
    {
        if (_panelRef.Current is { } element)
        {
            bool attached = false;
            foreach (var recognizer in element.GestureRecognizers)
            {
                if (ReferenceEquals(recognizer, _pan))
                {
                    attached = true;
                    break;
                }
            }
            if (!attached)
            {
                element.AddGestureRecognizer(_pan);
            }
        }
        return DetachPan;
    }

    private void DetachPan()
    {
        if (_panelRef.Current is { } element)
        {
            element.RemoveGestureRecognizer(_pan);
        }
    }

    private string SwipeStyle()
    {
        string transform = "transform:translateX(" + _swipeX.Value.ToString("0.##", CultureInfo.InvariantCulture) + "px);";
        return _swipeAnimating.Value
            ? transform + TransformTransition
            : transform + "transition:none;";
    }

    // AwAUI's X-only pan recognizer zeroes the vertical component of PanEvent.Total, so the
    // swipe start zone needs the raw vertical travel since pointer down for its 1.5 ratio.
    private void OnPanelPointerDown(PointerEvent e)
    {
        if (e.IsPrimary)
        {
            _panOriginY = e.Position.Y;
            _panOriginSet = true;
        }
    }

    private double PanVertical(PanEvent e) => _panOriginSet ? e.Position.Y - _panOriginY : 0;

    private void OnPanStarted(PanEvent e)
    {
        _swipe.Started();
        _swipeAnimating.Value = false;
        _swipeX.Value = 0;
    }

    private void OnPanChanged(PanEvent e)
    {
        if (!_swipe.Changed(e.Total.X, PanVertical(e)))
        {
            return;
        }
        _swipeX.Value = _swipe.Offset;
    }

    private void OnPanEnded(PanEvent e)
    {
        bool animating = _swipe.Ended(e.Total.X, e.Velocity.X, PanelWidth(), _chapter > 1,
            _chapterCount <= 0 || _chapter < _chapterCount);
        ApplySwipe(animating);
    }

    private void OnPanCancelled(PanEvent e)
    {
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
        if (!string.Equals(e.PropertyName, "transform", StringComparison.Ordinal) || !_swipeAnimating.Value)
        {
            return;
        }
        int commit = _swipe.TransitionEnded();
        _swipeAnimating.Value = false;
        _swipeX.Value = 0;
        if (commit == 0 || _router is null || ReaderSession.Failure is not null)
        {
            return;
        }
        string moduleId = _moduleId.Length > 0 ? _moduleId : _translation;
        int targetChapter = _chapter + (commit > 0 ? -1 : 1);
        ReaderSession.PreloadChapter(_book, targetChapter);
        var opened = ReaderSession.OpenChapter(_book, targetChapter);
        _ = _router.GoAsync(StudyBibleRoutes.Reading(moduleId, opened.Book, opened.Chapter));
    }
}
