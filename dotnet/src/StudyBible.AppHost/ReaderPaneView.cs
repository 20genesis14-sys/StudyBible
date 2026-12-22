using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwAUI;
using AwAUI.Controls;
using AwAUI.UI;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

/// <summary>Position one logical reader pane shows: module, book, chapter and the verse to reveal.</summary>
internal readonly record struct PanePosition(string Module, string Book, int Chapter, int Verse)
{
    public static PanePosition None { get; } = new(string.Empty, string.Empty, 1, 0);

    public bool SameChapter(PanePosition other) =>
        string.Equals(Module, other.Module, StringComparison.Ordinal)
        && string.Equals(Book, other.Book, StringComparison.Ordinal)
        && Chapter == other.Chapter;

    public override string ToString() => Module + ":" + Book + " " + Chapter + ":" + Verse;
}

/// <summary>
/// Second logical reader pane (ADR 0034, the oracle's ReaderPaneController + ReaderPane at the
/// second index): an independent chapter view — own module, own chapter, own scroll — with an
/// own header carrying the module and passage identity (ADR 0037 wide/compact headers). The
/// pane holds no history and no services (ADR "Reader navigation intent": the stack and the
/// panel list belong to <see cref="ReaderWorkspace"/>); it reports the verse it shows so the
/// reading screen can run the mapped visible-verse synchronization (PaneSync.cs).
/// </summary>
internal sealed class ReaderPaneView : IDisposable
{
    /// <summary>Index of this pane in the workspace pane list.</summary>
    public const int PaneIndex = 1;

    private readonly ScrollController _scroll = new();
    private readonly Ref<Element> _panel = new();
    private readonly Dictionary<ushort, Ref<Element>> _verseRefs = new();
    private readonly State<string?> _error = new((string?)null);
    private readonly State<int> _seekTick = new(0);
    private readonly Action<PaneVerse>? _onVisibleVerse;
    private int _loadSeq;
    private string _loadedKey = string.Empty;
    private bool _pendingSeek;
    private ushort _wantVerse;
    private ushort _topVerse;

    public ReaderPaneView(Action<PaneVerse>? onVisibleVerse = null)
    {
        _onVisibleVerse = onVisibleVerse;
        _scroll.ScrollEnd += OnScrollEnd;
    }

    /// <summary>Position the pane shows; set through <see cref="Apply"/>.</summary>
    public State<PanePosition> Position { get; } = new(PanePosition.None);

    /// <summary>Feed rows of the loaded chapter (heading + verses).</summary>
    public State<List<ReadingRow>> Rows { get; } = new(new List<ReadingRow>());

    /// <summary>Load error of the pane, null while healthy.</summary>
    public State<string?> Error => _error;

    /// <summary>Bumped whenever the pane wants the parent to run one seek step on the UI thread.</summary>
    public State<int> SeekTick => _seekTick;

    /// <summary>The verse the pane currently shows at its top (0 before the first layout).</summary>
    public ushort TopVerse => _topVerse;

    /// <summary>
    /// Show [module] [book] [chapter] starting at [verse]: a different chapter loads at once,
    /// the same chapter only seeks. The module and book fall back to the first installed
    /// translation / the book carried by the model when empty, so a stored pane can never
    /// point at an uninstalled module.
    /// </summary>
    public void Apply(string module, string book, int chapter, int verse)
    {
        if (ReaderSession.Failure is not null)
        {
            return;
        }
        if (module.Length == 0 || ReaderSession.Services.Catalog.Find(module) is null)
        {
            module = ReaderSession.Services.ReadingModuleId ?? string.Empty;
        }
        if (module.Length == 0)
        {
            return;
        }
        var catalog = ReaderSession.Services.Catalog;
        var info = catalog.Find(module);
        if (book.Length == 0 || info is null || !info.Books.Any(b => string.Equals(b.Code, book, StringComparison.Ordinal)))
        {
            book = info is not null && info.Books.Count > 0 ? info.Books[0].Code : book;
        }
        if (book.Length == 0)
        {
            return;
        }
        int chapters = 0;
        if (info is not null)
        {
            foreach (var entry in info.Books)
            {
                if (string.Equals(entry.Code, book, StringComparison.Ordinal))
                {
                    chapters = entry.ChapterCount;
                    break;
                }
            }
        }
        if (chapter < 1)
        {
            chapter = 1;
        }
        if (chapters > 0 && chapter > chapters)
        {
            chapter = chapters;
        }
        var next = new PanePosition(module, book, chapter, Math.Max(0, verse));
        var current = Position.Peek();
        bool sameChapter = current.SameChapter(next);
        Position.Value = next;
        _wantVerse = (ushort)Math.Min(ushort.MaxValue, Math.Max(0, verse));
        _pendingSeek = _wantVerse > 0;
        if (sameChapter && Rows.Peek().Count > 0)
        {
            SeekTick.Value = SeekTick.Value + 1;
            return;
        }
        StartLoad(next);
    }

    private void StartLoad(PanePosition position)
    {
        int seq = Interlocked.Increment(ref _loadSeq);
        string key = position.Module + "/" + position.Book + "/" + position.Chapter;
        _loadedKey = key;
        _error.Value = null;
        var empty = new List<ReadingRow>();
        Rows.Value = empty;
        _verseRefs.Clear();
        _ = LoadAsync(position, seq);
    }

    private async Task LoadAsync(PanePosition position, int seq)
    {
        try
        {
            var chapter = await Task.Run(() => ReadChapter(position)).ConfigureAwait(false);
            if (Volatile.Read(ref _loadSeq) != seq)
            {
                return;
            }
            if (chapter is null)
            {
                _error.Value = Localization.Tr("Глава недоступна в этом переводе", "Chapter unavailable in this translation");
                return;
            }
            Rows.Value = ChapterReadingFeed.Build(chapter);
            SeekTick.Value = SeekTick.Value + 1;
        }
        catch (Exception e) when (e is ModuleException or System.IO.IOException or System.IO.InvalidDataException or UnauthorizedAccessException)
        {
            if (Volatile.Read(ref _loadSeq) == seq)
            {
                _error.Value = e.Message;
            }
        }
    }

    // One chapter of an arbitrary installed module: the reader opens the module file itself
    // (the reading pipeline of the shell serves the primary module only).
    private static Chapter? ReadChapter(PanePosition position)
    {
        var services = ReaderSession.Services;
        var module = services.Catalog.Find(position.Module);
        if (module is null)
        {
            return null;
        }
        using var reader = ModuleReader.Open(module.Path, services.CacheDirectory);
        return reader.ReadChapter(position.Book, checked((ushort)position.Chapter));
    }

    /// <summary>
    /// One seek step, called by the reading screen from an effect on the UI thread: jump the
    /// virtualized feed toward the wanted verse using the rendered rows as the ruler, then
    /// bring the row into view once it is realized. Returns true while the seek is done.
    /// </summary>
    public bool SeekStep()
    {
        if (!_pendingSeek || _scroll.Element is null)
        {
            return true;
        }
        if (_verseRefs.TryGetValue(_wantVerse, out var wanted)
            && wanted.Current is { IsRendered: true } element)
        {
            _pendingSeek = false;
            _ = _scroll.ScrollIntoView(element, ScrollAlignment.Start);
            return true;
        }
        if (!TryNearestVisible(out ushort nearest, out double deltaY))
        {
            // Nothing rendered yet (first layout) — try again on the next tick.
            return false;
        }
        if (nearest == _wantVerse)
        {
            _pendingSeek = false;
            return true;
        }
        double step = Math.Abs(deltaY);
        if (step < 1)
        {
            step = ChapterReadingFeed.EstimatedRowHeight;
        }
        double next = Math.Max(0, _scroll.OffsetY + (_wantVerse > nearest ? step : -step));
        _scroll.JumpTo(_scroll.OffsetX, next);
        return false;
    }

    private bool TryNearestVisible(out ushort nearest, out double deltaY)
    {
        nearest = 0;
        deltaY = 0;
        double bestDistance = double.MaxValue;
        if (_scroll.Element is not { } viewport)
        {
            return false;
        }
        double top = viewport.GetBoundingClientRect().Top;
        double height = viewport.GetBoundingClientRect().Height;
        if (height <= 0)
        {
            return false;
        }
        foreach (var pair in _verseRefs)
        {
            if (pair.Key == 0 || pair.Value.Current is not { IsRendered: true } row)
            {
                continue;
            }
            var rect = row.GetBoundingClientRect();
            if (rect.Height <= 0)
            {
                continue;
            }
            double distance = Math.Abs(rect.Top - top);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                nearest = pair.Key;
                deltaY = Math.Max(1, rect.Height);
            }
        }
        return nearest > 0;
    }

    private void OnScrollEnd()
    {
        if (ReaderSession.Failure is not null || _panel.Current is not { } panel)
        {
            return;
        }
        double viewportTop = panel.GetBoundingClientRect().Top;
        ushort top = 0;
        double best = double.MaxValue;
        foreach (var pair in _verseRefs)
        {
            if (pair.Key == 0 || pair.Value.Current is not { IsRendered: true } element)
            {
                continue;
            }
            var rect = element.GetBoundingClientRect();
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
        if (top == 0 || top == _topVerse)
        {
            return;
        }
        _topVerse = top;
        var position = Position.Peek();
        if (position.Module.Length == 0)
        {
            return;
        }
        _onVisibleVerse?.Invoke(new PaneVerse(position.Book, position.Chapter, top));
    }

    /// <summary>
    /// Feed node of the pane: header (module title + passage, ADR 0037 identity) and the
    /// virtualized verse rows. The feed is built from the pane's own rows; the verse rows
    /// carry the same sb-line/sb-verse classes as the reading feed.
    /// </summary>
    public Node Build(bool narrow, double fontScale, Node? headerControls = null)
    {
        var position = Position.Value;
        var rows = Rows.Value;
        string bookName = position.Book;
        string moduleTitle = position.Module;
        if (ReaderSession.Failure is null)
        {
            var catalog = ReaderSession.Services.Catalog;
            var info = catalog.Find(position.Module);
            if (info is not null)
            {
                moduleTitle = info.Title.Length > 0 ? info.Title : info.Id;
                bookName = ReaderShell.BookName(info, position.Book, ReaderSession.Profile);
            }
        }
        var column = new Div { Class = narrow ? "sb-pane-column narrow" : "sb-pane-column" };
        var header = new Div { Class = narrow ? "sb-pane-header compact" : "sb-pane-header" };
        header.Children.Add(new Div
        {
            Class = "sb-pane-module",
            Children = new NodeList { new Text(moduleTitle.Length > 0 ? moduleTitle : position.Module) },
        });
        header.Children.Add(new Div
        {
            Class = "sb-pane-passage",
            Children = new NodeList
            {
                new Text(bookName + " " + position.Chapter.ToString(CultureInfo.InvariantCulture)),
            },
        });
        if (headerControls is not null)
        {
            header.Children.Add(headerControls);
        }
        column.Children.Add(header);
        var panel = new Div { Class = "sb-swipe sb-pane-body", Ref = _panel };
        column.Children.Add(panel);
        if (_error.Value is { } error)
        {
            panel.Children.Add(new Div
            {
                Class = narrow ? "sb-line narrow" : "sb-line",
                Children = new NodeList { new Text(error) { Class = "sb-muted" } },
            });
            return column;
        }
        if (rows.Count == 0)
        {
            return column;
        }
        _verseRefs.Clear();
        string lineClass = narrow ? "sb-line narrow" : "sb-line";
        double linePad = narrow ? 16 : 32;
        panel.Children.Add(new ItemsRepeater
        {
            Class = "sb-verses",
            ItemsSource = rows,
            ItemTemplate = item => BuildRow((ReadingRow)item!, lineClass, fontScale, bookName, position.Chapter, linePad),
            ItemKey = item => ChapterReadingFeed.KeyOf((ReadingRow)item!),
            ItemHeight = null,
            EstimatedItemHeight = ChapterReadingFeed.EstimatedRowHeight,
            Overscan = 2,
            ScrollController = _scroll,
        });
        return column;
    }

    private Node BuildRow(ReadingRow row, string lineClass, double fontScale, string bookName, int chapter, double pad)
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
                                Style = "font-size:" + (19 * fontScale).ToString("0.##", CultureInfo.InvariantCulture) + "px;",
                            },
                            new Text(Localization.Tr("Глава", "Chapter") + " " + chapter.ToString(CultureInfo.InvariantCulture))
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
                    Children =
                    {
                        new Text(verse == 0 ? string.Empty : verse.ToString(CultureInfo.InvariantCulture))
                        {
                            Class = "sb-verse-num",
                        },
                        new Text
                        {
                            Class = "sb-verse-text",
                            Style = "font-family:\"" + AppSettings.ReadingFont.Value + "\",serif;font-size:"
                                + (19 * fontScale).ToString("0.##", CultureInfo.InvariantCulture) + "px;line-height:1.5;",
                            Content = row.Text,
                        },
                    },
                },
            },
        };
    }

    public void Dispose()
    {
        _scroll.ScrollEnd -= OnScrollEnd;
        Interlocked.Increment(ref _loadSeq);
    }
}
