using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Controls;
using AwAUI.Router;
using AwAUI.UI;
using StudyBible.Core;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Search (Stage 4 M2): the lexical module search over the FTS5 engine, ported behaviorally
// from apps/studybible-flutter/lib/screens/search_screen.dart. One omnibox field understands
// a reference («Ин 3:16», «JHN 3:16» — the card below the field offers the jump), a Strong
// number («G3056» — reverse search over the module markup or the fitting «{id}-strongs»
// overlay layer, auto-searched 350 ms after the typing stops) and a plain query in the engine
// language (OQ 112, closed 22 Dec): whitespace-ANDed words, AND/OR/NOT operators, a leading
// '-' negating a term or group, parentheses, "quoted phrases", trailing-star prefixes,
// * / ? globs — one shared SearchQuery.ParseBoolean of FtsSearch/SearchUiService over both
// the FTS5-index path and the scan fallback. Scope chips (All/OT/NT/This book) filter the fetched page exactly
// like the oracle and recompute the empty notice with them; the notes chip switches the scan
// to footnote/cross-reference spans. Results render as a flat list or the by-books accordion
// of the oracle (canon-ordered groups with count pills). The Strong-article tap of the
// oracle's omnibox card is deferred — the .NET shell has no Strong dictionary surface yet
// (OPEN-QUESTIONS 115).
internal sealed class SearchScreen : Component
{
    private const string PillBase =
        "min-height:32px;padding:5px 12px;display:flex;align-items:center;justify-content:center;"
        + "font-size:12px;border-radius:8px;box-sizing:border-box;cursor:pointer;";
    private const string PillIdle =
        "background:var(--sb-surface);border:1px solid var(--sb-border);color:var(--sb-text);";
    private const string PillActive =
        "background:var(--sb-accent);border:1px solid var(--sb-accent);color:var(--sb-accent-text);font-weight:600;";

    private const int ViewList = 0;
    private const int ViewBooks = 1;

    private readonly State<string> _query = new(string.Empty);
    private readonly State<bool> _busy = new(false);
    private readonly State<int> _scope = new((int)SearchScope.All);
    private readonly State<bool> _notes = new(false);
    private readonly State<List<SearchUiHit>> _hits = new(new List<SearchUiHit>());
    private readonly State<bool> _strongResults = new(false);
    private readonly State<bool> _strongMore = new(false);
    private readonly State<int> _view = new(ViewList);
    private readonly State<int> _runRevision = new(0);
    private readonly State<bool> _searched = new(false);
    private readonly State<bool> _topicMode = new(false);
    private readonly TopicSearchScreen _topicScreen = new();

    // Transient notice slots of one search run — the empty-result notice itself is computed in
    // Build against the scoped hits (oracle _emptyNotice reads _hits, not _allHits), so a scope
    // chip flip recomputes it without touching any state.
    private readonly State<string> _error = new(string.Empty);
    private readonly State<string> _runNotice = new(string.Empty);
    private readonly State<bool> _layerMismatch = new(false);

    private readonly object _gate = new();
    private readonly HashSet<string> _expanded = new(StringComparer.Ordinal);
    private int _runSeq;
    private int _strongOffset;
    private Timer? _strongAuto;
    private Router? _router;
    // The Strong dictionary card the omnibox card opens (M4 part 2) and the query the ?q=
    // route parameter last applied, so a repeated navigation with the same query re-runs once.
    private readonly State<StrongCardReq?> _strongCard = new(default(StrongCardReq));
    private string? _appliedQuery;
    private volatile bool _disposed;

    // Hit-tile node cache (F15): the tiles are the expensive part of Build (several nodes per
    // hit, up to 500 rows), while the hits themselves change only when a run lands. Tiles are
    // rebuilt only for hits the cache has not seen; the list wrapper is cheap.
    private readonly Dictionary<SearchUiHit, Node> _tileCache = new();

    // The cache is a UI-thread structure: it is written by TileOf inside Build and pruned inside
    // Build, so no lock exists and none is needed — a background completion never touches it
    // (the F15 regression: pruning there raced the per-keystroke Build enumeration).
    private List<SearchUiHit>? _cacheHits;
    private string _cacheContext = string.Empty;

    protected override void OnMount()
    {
        base.OnMount();
        _disposed = false;
#if DEBUG
        // Debug-only evidence hook (never compiled into Release): prefill the omnibox and run
        // the search once, so headless screenshot runs can capture the populated states.
        string demo = Environment.GetEnvironmentVariable("STUDYBIBLE_SEARCH_DEMO") ?? string.Empty;
        if (demo.Length > 0 && _query.Value.Length == 0)
        {
            _query.Value = demo;
            RunSearch(this.UseRouter(), fromSubmit: false);
        }
#endif
    }

    protected override void OnUnmount()
    {
        _disposed = true;
        _strongAuto?.Dispose();
        _strongAuto = null;
    }

    protected override Node Build()
    {
        Router router = this.UseRouter();
        _router = router;
        string queryParam = this.UseQueryParams().GetString("q", string.Empty) ?? string.Empty;
        UseEffect(() => ApplyQueryParam(queryParam), queryParam);
        string query = _query.Value;
        bool busy = _busy.Value;
        var scope = (SearchScope)_scope.Value;
        bool notes = _notes.Value;
        var allHits = _hits.Value;
        bool strongResults = _strongResults.Value;
        bool strongMore = _strongMore.Value;
        int view = _view.Value;
        string error = _error.Value;
        string runNotice = _runNotice.Value;
        bool layerMismatch = _layerMismatch.Value;
        _ = _runRevision.Value;
        _ = AppSettings.SettingsRevision.Value;

        string translation = AppSettings.Translation.Value;
        string currentBook = AppSettings.Book.Value;

        // The failure path is checked BEFORE touching ReaderSession.Services: Services throws
        // when Start failed (ReaderSession), and the failure page must render instead — the
        // same order the other screens follow.
        if (ReaderSession.Failure is { } failure)
        {
            var failurePage = new Div { Class = "sb-page" };
            failurePage.Children.Add(ScreenChrome.Header(
                ScreenChrome.UpButton(router, StudyBibleRoutes.SearchName, currentBook, translation,
                    AppSettings.Chapter.Value, Localization.Tr("Назад", "Back")),
                Localization.Tr("Поиск", "Search"),
                translation));
            failurePage.Children.Add(new Div
            {
                Class = "sb-card",
                Children = { new Text(failure) { Class = "sb-muted" } },
            });
            return failurePage;
        }

        var services = ReaderSession.Services;
        var module = services?.Catalog.Find(translation);
        bool hasBook = currentBook.Length > 0;

        var scoped = allHits.Where(h => SearchUiService.MatchesScope(h.Book, scope, currentBook)).ToList();
        var hits = strongResults ? scoped : scoped.Take(SearchUiService.SearchLimit).ToList();
        bool truncated = strongResults ? strongMore : scoped.Count >= SearchUiService.SearchLimit;
        var directRef = QueryRefParser.Parse(query);
        var directStrong = SearchUiService.DirectStrong(query);

        // Tile-cache housekeeping on the UI thread: prune against the hit list that replaced
        // the previous one, and drop everything when the tile content inputs (translation /
        // name profile) change — a cached tile bakes the abbreviation of its build time.
        string cacheContext = translation + "|" + AppSettings.Language.Value;
        if (!string.Equals(cacheContext, _cacheContext, StringComparison.Ordinal))
        {
            _cacheContext = cacheContext;
            _cacheHits = allHits;
            _tileCache.Clear();
        }
        else if (!ReferenceEquals(allHits, _cacheHits))
        {
            _cacheHits = allHits;
            PruneTileCache(allHits);
        }

        var page = new Div { Class = "sb-page", Style = "position:relative;" };
        page.Children.Add(ScreenChrome.Header(
            ScreenChrome.UpButton(router, StudyBibleRoutes.SearchName, currentBook, translation,
                AppSettings.Chapter.Value, Localization.Tr("Назад", "Back")),
            Localization.Tr("Поиск", "Search"),
            ReaderShell.TranslationTitle(services!.Catalog, translation)));

        // Mode toggle of the oracle: «Текст / По теме» (TopicSearchScreen, M11 part 2).
        var modeToggle = new Div
        {
            Class = "row",
            Style = "flex-direction:row;align-items:center;gap:6px;margin-bottom:8px;",
            Children = new NodeList
            {
                new Text(Localization.Tr("Режим", "Mode")) { Style = "font-size:12px;color:var(--sb-muted);min-width:44px;" },
                new Div
                {
                    Class = "pill",
                    Style = PillBase + (!_topicMode.Value ? PillActive : PillIdle),
                    AriaLabel = Localization.Tr("Текст", "Text"),
                    Children = new NodeList
                    {
                        new Text(Localization.Tr("Текст", "Text"))
                        { Style = "font-size:12px;color:" + (!_topicMode.Value ? "var(--sb-accent-text)" : "var(--sb-text)") + ";" },
                    },
                    OnClick = _ => { _topicMode.Value = false; },
                },
                new Div
                {
                    Class = "pill",
                    Style = PillBase + (_topicMode.Value ? PillActive : PillIdle),
                    AriaLabel = Localization.Tr("По теме", "Topic"),
                    Children = new NodeList
                    {
                        new Text(Localization.Tr("По теме", "Topic"))
                        { Style = "font-size:12px;color:" + (_topicMode.Value ? "var(--sb-accent-text)" : "var(--sb-text)") + ";" },
                    },
                    OnClick = _ => { _topicMode.Value = true; },
                },
            },
        };
        page.Children.Add(modeToggle);

        if (_topicMode.Value)
        {
            page.Children.Add(_topicScreen.Render(router));
            return page;
        }

        // The omnibox row: the query field (reference / Strong / words) and the Search button.
        var box = new TextBox
        {
            Text = query,
            AriaLabel = Localization.Tr("Поисковый запрос", "Search query"),
            Watermark = Localization.Tr(
                "Слово, ссылка (Ин 3:16) или Стронг (G3056)…",
                "Word, ref (Jn 3:16) or Strong’s (G3056)…"),
            Style = "flex:1;min-width:200px;width:480px;",
        };
        box.TextChanged = text => OnQueryChanged(text ?? string.Empty);
        box.OnSubmit = _ => RunSearch(router, fromSubmit: true);
        var queryRow = new Div
        {
            Class = "row",
            Style = "flex-direction:row;align-items:center;gap:8px;",
            Children = new NodeList { box },
        };
        queryRow.Children.Add(new AwAUI.Controls.Button
        {
            IsAccent = true,
            IsEnabled = !busy,
            OnClick = _ => RunSearch(router, fromSubmit: false),
            Children = new NodeList { new Text(Localization.Tr("Найти", "Search")) },
        });
        page.Children.Add(queryRow);

        // Filter chips: canon sections, the current book and the notes toggle of the oracle.
        // A scope flip only re-filters (the empty notice recomputes in Build); the notes toggle
        // re-runs the search like the oracle because it changes what the engine scans.
        var chips = new Div
        {
            Class = "row",
            Style = "flex-direction:row;flex-wrap:wrap;align-items:center;gap:6px;",
        };
        chips.Children.Add(Chip(Localization.Tr("Все", "All"), scope == SearchScope.All,
            () => _scope.Value = (int)SearchScope.All));
        chips.Children.Add(Chip(Localization.Tr("ВЗ", "OT"), scope == SearchScope.OldTestament,
            () => _scope.Value = (int)SearchScope.OldTestament));
        chips.Children.Add(Chip(Localization.Tr("НЗ", "NT"), scope == SearchScope.NewTestament,
            () => _scope.Value = (int)SearchScope.NewTestament));
        if (hasBook)
        {
            chips.Children.Add(Chip(
                Localization.Tr("Эта книга", "This book") + " (" + ReaderShell.BookAbbr(module, currentBook, ReaderSession.Profile) + ")",
                scope == SearchScope.ThisBook,
                () => _scope.Value = (int)SearchScope.ThisBook));
        }
        chips.Children.Add(Chip(Localization.Tr("В сносках", "In notes"), notes, () =>
        {
            _notes.Value = !notes;
            if (_hits.Value.Count > 0)
            {
                RunSearch(router, fromSubmit: false);
            }
        }));
        // View toggle of the oracle (list / by books) — visible once there is anything to show.
        if (hits.Count > 0)
        {
            chips.Children.Add(Chip(Localization.Tr("Список", "List"), view == ViewList,
                () => _view.Value = ViewList));
            chips.Children.Add(Chip(Localization.Tr("По книгам", "By books"), view == ViewBooks,
                () => _view.Value = ViewBooks));
        }
        page.Children.Add(chips);

        // Omnibox cards of the oracle: a pure reference offers the direct jump, a Strong number
        // the dictionary entry (the article surface itself is deferred, OPEN-QUESTIONS 115).
        if (directRef is { } jumpRef)
        {
            var label = ReaderShell.BookAbbr(module, jumpRef.Book, ReaderSession.Profile)
                + " " + jumpRef.Chapter.ToString(CultureInfo.InvariantCulture)
                + ":" + jumpRef.Verse.ToString(CultureInfo.InvariantCulture);
            page.Children.Add(new Div
            {
                Class = "sb-omnibox-card",
                Children =
                {
                    new Icon { Document = ScreenChrome.BookIconDocument, Size = "18" },
                    new Text(Localization.Tr("Перейти к ", "Go to ") + label)
                    {
                        Style = "flex:1;font-weight:600;color:var(--sb-text);font-size:14px;",
                    },
                    new Text("→") { Style = "color:var(--sb-accent);font-size:15px;" },
                },
                OnClick = _ => OpenRef(router, jumpRef),
            });
        }
        else if (directStrong is { } strongNumber)
        {
            var card = new Div
            {
                Class = "sb-omnibox-card",
                Children =
                {
                    new Text("⇄") { Style = "color:var(--sb-accent);font-size:15px;" },
                    new Text(Localization.Tr("Открыть статью Стронга ", "Open Strong’s entry ") + strongNumber)
                    {
                        Style = "flex:1;font-weight:600;color:var(--sb-text);font-size:14px;",
                    },
                },
                // Oracle _openStrong (search_screen.dart:191): the tap touches the dictionary
                // history and opens the card; the occurrences stay in the list, so no
                // «All occurrences» button is offered here.
                OnClick = _ => OpenStrongCard(strongNumber, strongNumber),
            };
            if (allHits.Count > 0)
            {
                card.Children.Add(new Text(
                    Localization.Tr("Стихи с этим номером — в списке ниже", "Verses with this number are listed below"))
                {
                    Style = "font-size:12px;color:var(--sb-muted);",
                });
            }
            page.Children.Add(card);
        }

        if (busy)
        {
            page.Children.Add(new ProgressBar { IsIndeterminate = true, Style = "min-height:2px;max-height:2px;" });
        }

        // Counter line of the oracle: «Found: N», «100+» when the page limit truncates,
        // «Shown: N (more available)» for a paged Strong result.
        if (!busy && hits.Count > 0)
        {
            string counter;
            if (strongResults && strongMore)
            {
                counter = Localization.Tr("Показано: ", "Shown: ") + hits.Count.ToString(CultureInfo.InvariantCulture)
                    + Localization.Tr(" (есть ещё)", " (more available)");
            }
            else if (!strongResults && truncated)
            {
                counter = Localization.Tr("Найдено: ", "Found: ") + SearchUiService.SearchLimit.ToString(CultureInfo.InvariantCulture)
                    + Localization.Tr("+ (показаны первые)", "+ (first shown)");
            }
            else
            {
                counter = Localization.Tr("Найдено: ", "Found: ") + hits.Count.ToString(CultureInfo.InvariantCulture);
            }
            page.Children.Add(new Text(counter) { Class = "sb-muted" });
        }

        // Notice line: a run error first, then the explicit run notice (no-module / fetch cap /
        // load-more failure), then the computed empty notice of the oracle — against the SCOPED
        // hits, so a scope chip that empties the visible list explains itself.
        if (error.Length > 0)
        {
            page.Children.Add(new Text(error) { Class = "sb-muted" });
        }
        else if (runNotice.Length > 0)
        {
            page.Children.Add(new Text(runNotice) { Class = "sb-muted" });
        }
        else if (!busy && _searched.Value)
        {
            var emptyKind = SearchUiService.EmptyNoticeOf(scoped.Count, directStrong is not null, directRef is not null);
            if (emptyKind != SearchUiService.EmptyNotice.None)
            {
                page.Children.Add(new Text(emptyKind == SearchUiService.EmptyNotice.Strong
                    ? Localization.Tr(
                        "Стихов с " + directStrong + " не найдено — похоже, в этом переводе нет разметки Стронга.",
                        "No verses tagged " + directStrong + " — this translation may lack Strong’s markup.")
                    : Localization.Tr("Ничего не найдено.", "Nothing found."))
                { Class = "sb-muted" });
            }
        }
        if (layerMismatch)
        {
            page.Children.Add(new Text(Localization.Tr(
                "Слой Стронга найден, но собран для другой редакции перевода — используется разметка самого модуля.",
                "A Strong’s layer was found but built for another revision of this translation — the module’s own markup is used."))
            { Class = "sb-muted" });
        }

        // Hit list: flat like the oracle's ListView or the by-books accordion.
        var list = view == ViewBooks && hits.Count > 0
            ? BooksView(router, module, hits, strongMore)
            : FlatView(router, module, hits, strongMore);
        page.Children.Add(list);
        if (_strongCard.Value is { } cardReq)
        {
            page.Children.Add(new StrongCardOverlay
            {
                Strong = cardReq.Strong,
                Word = cardReq.Word,
                Extended = true,
                AllowFindVerses = false,
                OnClose = () => _strongCard.Value = null,
                Services = () => ReaderSession.Services,
            });
        }
        return page;
    }

    // Oracle _openStrong (search_screen.dart:191-198): touch the dictionary history, then
    // open the card. The card offers no occurrences button from here — the list below the
    // omnibox already shows the verses of this number.
    private void OpenStrongCard(string strong, string word)
    {
        ReaderSession.Services?.TouchDictHistory(strong, word);
        _strongCard.Value = new StrongCardReq(strong, word, string.Empty);
    }

    // Oracle initialQuery: a navigation to /search?q=… (a history row, the card of the
    // dictionary) prefills the omnibox and runs the search once per distinct value.
    private Action? ApplyQueryParam(string q)
    {
        if (q.Length == 0 || string.Equals(q, _appliedQuery, StringComparison.Ordinal))
        {
            return null;
        }
        _appliedQuery = q;
        if (!string.Equals(_query.Value, q, StringComparison.Ordinal))
        {
            _query.Value = q;
        }
        if (_router is { } router)
        {
            RunSearch(router, fromSubmit: false);
        }
        return null;
    }

    // TextChanged of the oracle's onChanged: the rebuild happens through the state write; the
    // 350 ms debounce auto-runs the search while the query is a Strong number.
    private void OnQueryChanged(string text)
    {
        _query.Value = text;
        _strongAuto?.Dispose();
        _strongAuto = null;
        if (SearchUiService.DirectStrong(text) is not null)
        {
            _strongAuto = new Timer(_ =>
            {
                // The callback fires on a threadpool thread and can run already queued after
                // the component unmounted — the oracle's mounted guard (search_screen.dart:503).
                if (_disposed)
                {
                    return;
                }
                if (SearchUiService.DirectStrong(_query.Value) is not null && _router is { } router)
                {
                    RunSearch(router, fromSubmit: false);
                }
            }, null, 350, Timeout.Infinite);
        }
    }

    private static Node Chip(string label, bool active, Action toggle) => new Div
    {
        Class = active ? "pill active" : "pill",
        Style = PillBase + (active ? PillActive : PillIdle),
        AriaLabel = label,
        Children = new NodeList
        {
            new Text(label) { Style = "font-size:12px;color:" + (active ? "var(--sb-accent-text)" : "var(--sb-text)") + ";" },
        },
        OnClick = _ => toggle(),
    };

    private Node FlatView(Router router, CatalogModule? module, List<SearchUiHit> hits, bool strongMore)
    {
        var list = new Div { Class = "sb-search-list" };
        foreach (var hit in hits)
        {
            list.Children.Add(TileOf(router, module, hit));
        }
        if (strongMore)
        {
            list.Children.Add(ShowMoreButton(router));
        }
        return list;
    }

    // Books view of the oracle (_booksView): canon-ordered groups «Title · N» the reader
    // expands one by one; hits inside a group sorted by chapter and verse.
    private Node BooksView(Router router, CatalogModule? module, List<SearchUiHit> hits, bool strongMore)
    {
        var list = new Div { Class = "sb-search-list" };
        foreach (var (book, bookHits) in SearchUiService.GroupByBooks(hits))
        {
            bool open = _expanded.Contains(book);
            var title = module?.Books.FirstOrDefault(b => b.Code == book)?.Title;
            if (string.IsNullOrEmpty(title))
            {
                title = ReaderShell.BookAbbr(module, book, ReaderSession.Profile);
            }
            var bookCode = book;
            var header = new Div
            {
                Class = "sb-search-bookhead",
                Style = "display:flex;flex-direction:row;align-items:center;gap:8px;padding:8px 4px;cursor:pointer;",
                Children =
                {
                    new Text(open ? "▾" : "▸") { Style = "color:var(--sb-muted);font-size:12px;" },
                    new Text(title) { Style = "flex:1;font-size:14px;font-weight:600;color:var(--sb-text);" },
                    new Text(bookHits.Count.ToString(CultureInfo.InvariantCulture))
                    {
                        Style = "font-size:12px;font-weight:700;color:var(--sb-accent);background:var(--sb-surface);"
                            + "border-radius:10px;padding:1px 7px;",
                    },
                },
                OnClick = _ => ToggleBook(bookCode),
            };
            list.Children.Add(header);
            if (open)
            {
                foreach (var hit in bookHits)
                {
                    list.Children.Add(TileOf(router, module, hit));
                }
            }
        }
        if (strongMore)
        {
            list.Children.Add(ShowMoreButton(router));
        }
        return list;
    }

    private void ToggleBook(string book)
    {
        if (!_expanded.Remove(book))
        {
            _expanded.Add(book);
        }
        _runRevision.Value++;
    }

    private Node ShowMoreButton(Router router) => new Div
    {
        Class = "pill",
        Style = PillBase + PillIdle + "align-self:center;margin:8px;",
        Children = new NodeList
        {
            new Text(Localization.Tr("Показать ещё", "Show more")) { Style = "font-size:13px;color:var(--sb-text);" },
        },
        OnClick = _ => LoadMoreStrong(router),
    };

    private Node TileOf(Router router, CatalogModule? module, SearchUiHit hit)
    {
        if (_tileCache.TryGetValue(hit, out var cached))
        {
            return cached;
        }
        var tile = BuildTile(router, module, hit);
        if (_tileCache.Count < 4096)
        {
            _tileCache[hit] = tile;
        }
        return tile;
    }

    private Node BuildTile(Router router, CatalogModule? module, SearchUiHit hit)
    {
        var reference = ReaderShell.BookAbbr(module, hit.Book, ReaderSession.Profile)
            + " " + hit.Chapter.ToString(CultureInfo.InvariantCulture)
            + ":" + hit.Verse.ToString(CultureInfo.InvariantCulture);
        var snippetRow = new Div
        {
            Class = "row",
            Style = "flex-direction:row;flex-wrap:wrap;align-items:baseline;",
        };
        foreach (var (text, matched) in SearchUiService.SnippetRuns(hit.Snippet))
        {
            if (text.Length == 0)
            {
                continue;
            }
            snippetRow.Children.Add(new Text(text)
            {
                Style = matched
                    ? "font-size:13px;font-weight:700;color:var(--sb-accent);"
                    : "font-size:13px;color:var(--sb-text);",
            });
        }
        return new Div
        {
            Class = "sb-search-hit",
            Children =
            {
                new Text(reference) { Style = "font-weight:600;color:var(--sb-accent);font-size:13px;" },
                snippetRow,
            },
            OnClick = _ => OpenHit(router, hit),
        };
    }

    private void OpenRef(Router router, QueryRef r)
    {
        // Oracle search_screen.dart:173 — the query is touched into history when the jump happens.
        ReaderSession.Services?.TouchSearchHistory(_query.Value);
        ReaderSession.OpenChapter(r.Book, r.Chapter, r.Verse);
        _ = router.GoAsync(StudyBibleRoutes.Reading(AppSettings.Translation.Value, r.Book, r.Chapter));
    }

    private void OpenHit(Router router, SearchUiHit hit)
    {
        // Oracle _openHit (search_screen.dart:676-687) is pure navigation into openVerse —
        // the hit tap does NOT touch the history; only _run and _openRef do.
        ReaderSession.OpenChapter(hit.Book, hit.Chapter, hit.Verse);
        _ = router.GoAsync(StudyBibleRoutes.Reading(AppSettings.Translation.Value, hit.Book, hit.Chapter));
    }

    // One search run (oracle _run): a submitted pure reference jumps instead of searching;
    // a Strong number takes the reverse search with paging (over the fitting «{id}-strongs»
    // overlay layer when one resolves — oracle find_strongs_layer), the notes chip the spans
    // scan, anything else the lexical engine. Runs on a background thread; the completion
    // applies under the gate so a superseded run can never overwrite a newer result.
    private void RunSearch(Router router, bool fromSubmit)
    {
        // The debounce auto-search invokes this on a threadpool thread: an exception here
        // (a history write failure, a catalog race) must degrade into the error notice
        // instead of escaping unhandled off the UI thread.
        try
        {
            RunSearchCore(router, fromSubmit);
        }
        catch (Exception ex)
        {
            _busy.Value = false;
            _error.Value = Localization.Tr("Поиск не удался: ", "Search failed: ") + ex.Message;
        }
    }

    private void RunSearchCore(Router router, bool fromSubmit)
    {
        var q = _query.Value.Trim();
        if (q.Length == 0)
        {
            return;
        }
        if (fromSubmit && QueryRefParser.Parse(q) is { } r)
        {
            OpenRef(router, r);
            return;
        }
        var services = ReaderSession.Services;
        var translation = AppSettings.Translation.Value;
        var module = services?.Catalog.Find(translation);
        if (module is null)
        {
            // Oracle _run (search_screen.dart:214-225): the no-.sb path clears the hits too —
            // a stale list of the previous translation must not sit under the notice.
            Interlocked.Increment(ref _runSeq);
            _hits.Value = new List<SearchUiHit>();
            _strongResults.Value = false;
            _strongMore.Value = false;
            _strongOffset = 0;
            _error.Value = string.Empty;
            _runNotice.Value = Localization.Tr(
                "Для этого модуля нет .sb — поиск недоступен.",
                "No .sb for this module — search unavailable.");
            return;
        }
        // Oracle _run sets its state on every run — the empty notice exists only after one.
        _searched.Value = true;
        var strong = SearchUiService.DirectStrong(q);
        var notes = _notes.Value && strong is null;
        // Oracle _run (search_screen.dart:209): every run touches the query into history; a
        // Strong-number run additionally touches the dictionary entry (oracle _openStrong:191 —
        // the .NET reverse-Strong result list IS the strong lookup surface, the article screen
        // itself is deferred, OPEN-QUESTIONS 115).
        services!.TouchSearchHistory(q);
        if (strong is not null)
        {
            services.TouchDictHistory(strong, strong);
        }
        var seq = Interlocked.Increment(ref _runSeq);
        _busy.Value = true;
        _error.Value = string.Empty;
        _runNotice.Value = string.Empty;
        var path = module.Path;
        var cacheDir = services!.CacheDirectory;
        var budget = services.Settings.ModuleCacheBytes;
        _ = Task.Run(() =>
        {
            try
            {
                using var reader = StudyBible.Data.ModuleReader.Open(path, cacheDir, budget);
                using var strongLayer = strong is not null
                    ? SearchUiService.ResolveStrongsLayer(reader, path, cacheDir, budget)
                    : new ResolvedStrongLayer(null, null, false, null);
                List<SearchUiHit> hits;
                bool isStrong;
                if (strong is not null)
                {
                    hits = SearchUiService.SearchStrong(reader, strong, 0, SearchUiService.StrongPage, strongLayer.Layer);
                    isStrong = true;
                }
                else
                {
                    hits = SearchUiService.Search(reader, q, notes, SearchUiService.FetchLimit);
                    isStrong = false;
                }
                bool mismatch = strongLayer.Mismatch;
                lock (_gate)
                {
                    if (seq != _runSeq)
                    {
                        return;
                    }
                    _strongOffset = hits.Count;
                    _hits.Value = hits;
                    _strongResults.Value = isStrong;
                    _strongMore.Value = isStrong && hits.Count == SearchUiService.StrongPage;
                    _layerMismatch.Value = mismatch;
                    _busy.Value = false;
                }
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (seq != _runSeq)
                    {
                        return;
                    }
                    _busy.Value = false;
                    _hits.Value = new List<SearchUiHit>();
                    _strongResults.Value = false;
                    _strongMore.Value = false;
                    _error.Value = Localization.Tr("Поиск не удался: ", "Search failed: ") + ex.Message;
                }
            }
            finally
            {
                _runRevision.Value++;
            }
        });
    }

    // Next page of the reverse Strong search (oracle _loadMoreStrong), same-window offset paging.
    private void LoadMoreStrong(Router router)
    {
        var q = _query.Value.Trim();
        var strong = SearchUiService.DirectStrong(q);
        if (strong is null || _busy.Value)
        {
            return;
        }
        if (_strongOffset >= SearchUiService.StrongFetchLimit)
        {
            _runNotice.Value = Localization.Tr(
                "Показаны первые " + SearchUiService.StrongFetchLimit.ToString(CultureInfo.InvariantCulture) + " вхождений.",
                "First " + SearchUiService.StrongFetchLimit.ToString(CultureInfo.InvariantCulture) + " occurrences shown.");
            return;
        }
        var services = ReaderSession.Services;
        var module = services?.Catalog.Find(AppSettings.Translation.Value);
        if (module is null)
        {
            return;
        }
        var seq = Interlocked.Increment(ref _runSeq);
        _busy.Value = true;
        var path = module.Path;
        var cacheDir = services!.CacheDirectory;
        var budget = services.Settings.ModuleCacheBytes;
        var offset = _strongOffset;
        _ = Task.Run(() =>
        {
            try
            {
                using var reader = StudyBible.Data.ModuleReader.Open(path, cacheDir, budget);
                using var strongLayer = SearchUiService.ResolveStrongsLayer(reader, path, cacheDir, budget);
                var next = SearchUiService.SearchStrong(reader, strong, offset, SearchUiService.StrongPage, strongLayer.Layer);
                lock (_gate)
                {
                    if (seq != _runSeq)
                    {
                        return;
                    }
                    // Merge into the list that is current at application time, not the one
                    // captured before the await — a concurrent run can replace it in between.
                    _strongOffset = offset + next.Count;
                    var merged = new List<SearchUiHit>(_hits.Value);
                    merged.AddRange(next);
                    _hits.Value = merged;
                    _strongMore.Value = next.Count == SearchUiService.StrongPage;
                    _busy.Value = false;
                }
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (seq != _runSeq)
                    {
                        return;
                    }
                    _busy.Value = false;
                    // A failed page must say so: silently keeping «more available» would loop
                    // the reader through the same failing fetch.
                    _strongMore.Value = false;
                    _runNotice.Value = Localization.Tr("Догрузка не удалась: ", "Load more failed: ") + ex.Message;
                }
            }
            finally
            {
                _runRevision.Value++;
            }
        });
    }

    private void PruneTileCache(List<SearchUiHit> hits)
    {
        if (_tileCache.Count == 0)
        {
            return;
        }
        var keep = new HashSet<SearchUiHit>(hits);
        foreach (var key in _tileCache.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            _tileCache.Remove(key);
        }
    }
}
