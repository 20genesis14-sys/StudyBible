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
// number («G3056» — reverse search over the module markup) and a plain query in the engine
// language: whitespace-ANDed words, "quoted phrases", trailing-star prefixes, * / ? globs.
// FTS5 boolean syntax (OR/NOT/parentheses) is NOT part of the contract on either side and is
// matched as literal text. Scope chips (All/OT/NT/This book) filter the fetched page exactly
// like the oracle; the notes chip switches the scan to footnote/cross-reference spans.
internal sealed class SearchScreen : Component
{
    private const string PillBase =
        "min-height:32px;padding:5px 12px;display:flex;align-items:center;justify-content:center;"
        + "font-size:12px;border-radius:8px;box-sizing:border-box;cursor:pointer;";
    private const string PillIdle =
        "background:var(--sb-surface);border:1px solid var(--sb-border);color:var(--sb-text);";
    private const string PillActive =
        "background:var(--sb-accent);border:1px solid var(--sb-accent);color:var(--sb-accent-text);font-weight:600;";

    private readonly State<string> _query = new(string.Empty);
    private readonly State<bool> _busy = new(false);
    private readonly State<string> _notice = new(string.Empty);
    private readonly State<int> _scope = new((int)SearchScope.All);
    private readonly State<bool> _notes = new(false);
    private readonly State<List<SearchUiHit>> _hits = new(new List<SearchUiHit>());
    private readonly State<bool> _strongResults = new(false);
    private readonly State<bool> _strongMore = new(false);
    private readonly State<int> _runRevision = new(0);

    private int _runSeq;
    private int _strongOffset;

    protected override void OnMount()
    {
        base.OnMount();
        // Evidence/demo hook: prefill the omnibox and run the search once, so headless
        // screenshot runs (Xvfb, no reliable synthetic input into AwAUI controls) can
        // capture the populated states. Not part of the interactive UX.
        string demo = Environment.GetEnvironmentVariable("STUDYBIBLE_SEARCH_DEMO") ?? string.Empty;
        if (demo.Length > 0 && _query.Value.Length == 0)
        {
            _query.Value = demo;
            RunSearch(this.UseRouter(), fromSubmit: false);
        }
    }

    protected override Node Build()
    {
        Router router = this.UseRouter();
        string query = _query.Value;
        bool busy = _busy.Value;
        string notice = _notice.Value;
        var scope = (SearchScope)_scope.Value;
        bool notes = _notes.Value;
        var allHits = _hits.Value;
        bool strongResults = _strongResults.Value;
        bool strongMore = _strongMore.Value;
        _ = _runRevision.Value;
        _ = AppSettings.SettingsRevision.Value;

        string translation = AppSettings.Translation.Value;
        string currentBook = AppSettings.Book.Value;
        var services = ReaderSession.Services;
        var module = services?.Catalog.Find(translation);
        bool hasBook = currentBook.Length > 0;

        var scoped = allHits.Where(h => SearchUiService.MatchesScope(h.Book, scope, currentBook)).ToList();
        var hits = strongResults ? scoped : scoped.Take(SearchUiService.SearchLimit).ToList();
        bool truncated = strongResults ? strongMore : scoped.Count >= SearchUiService.SearchLimit;

        var page = new Div { Class = "sb-page" };
        page.Children.Add(ScreenChrome.Header(
            ScreenChrome.UpButton(router, StudyBibleRoutes.SearchName, currentBook, translation,
                AppSettings.Chapter.Value, Localization.Tr("Назад", "Back")),
            Localization.Tr("Поиск", "Search"),
            ReaderShell.TranslationTitle(services!.Catalog, translation)));

        if (ReaderSession.Failure is { } failure)
        {
            page.Children.Add(new Div
            {
                Class = "sb-card",
                Children = { new Text(failure) { Class = "sb-muted" } },
            });
            return page;
        }

        // The omnibox row: the query field (reference / Strong / words) and the Search button.
        var box = new TextBox
        {
            Text = query,
            Watermark = Localization.Tr(
                "Слово, ссылка (Ин 3:16) или Стронг (G3056)…",
                "Word, ref (Jn 3:16) or Strong’s (G3056)…"),
            Style = "flex:1;min-width:200px;width:480px;",
        };
        box.TextChanged = text => _query.Value = text ?? string.Empty;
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
        page.Children.Add(chips);

        // Omnibox card: a pure reference query offers the direct jump instead of a search.
        if (QueryRefParser.Parse(query) is { } directRef)
        {
            var label = ReaderShell.BookAbbr(module, directRef.Book, ReaderSession.Profile)
                + " " + directRef.Chapter.ToString(CultureInfo.InvariantCulture)
                + ":" + directRef.Verse.ToString(CultureInfo.InvariantCulture);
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
                OnClick = _ => OpenRef(router, directRef),
            });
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

        if (notice.Length > 0)
        {
            page.Children.Add(new Text(notice) { Class = "sb-muted" });
        }

        // Hit list: reference line + snippet with the matched words highlighted.
        var list = new Div { Class = "sb-search-list" };
        foreach (var hit in hits)
        {
            list.Children.Add(HitTile(router, module, hit));
        }
        if (strongMore)
        {
            list.Children.Add(new Div
            {
                Class = "pill",
                Style = PillBase + PillIdle + "align-self:center;margin:8px;",
                Children = new NodeList
                {
                    new Text(Localization.Tr("Показать ещё", "Show more")) { Style = "font-size:13px;color:var(--sb-text);" },
                },
                OnClick = _ => LoadMoreStrong(router),
            });
        }
        page.Children.Add(list);
        return page;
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

    private Node HitTile(Router router, CatalogModule? module, SearchUiHit hit)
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
        ReaderSession.OpenChapter(r.Book, r.Chapter, r.Verse);
        _ = router.GoAsync(StudyBibleRoutes.Reading(AppSettings.Translation.Value, r.Book, r.Chapter));
    }

    private void OpenHit(Router router, SearchUiHit hit)
    {
        ReaderSession.OpenChapter(hit.Book, hit.Chapter, hit.Verse);
        _ = router.GoAsync(StudyBibleRoutes.Reading(AppSettings.Translation.Value, hit.Book, hit.Chapter));
    }

    // One search run (oracle _run): a submitted pure reference jumps instead of searching;
    // a Strong number takes the reverse search with paging, the notes chip the spans scan,
    // anything else the lexical engine. Runs on a background thread; a stale sequence number
    // drops the result of a superseded run.
    private void RunSearch(Router router, bool fromSubmit)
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
            _notice.Value = Localization.Tr(
                "Для этого модуля нет .sb — поиск недоступен.",
                "No .sb for this module — search unavailable.");
            return;
        }
        var strong = SearchUiService.DirectStrong(q);
        var notes = _notes.Value && strong is null;
        var seq = Interlocked.Increment(ref _runSeq);
        _busy.Value = true;
        _notice.Value = string.Empty;
        var path = module.Path;
        var cacheDir = services!.CacheDirectory;
        var budget = services.Settings.ModuleCacheBytes;
        _ = Task.Run(() =>
        {
            try
            {
                using var reader = StudyBible.Data.ModuleReader.Open(path, cacheDir, budget);
                List<SearchUiHit> hits;
                bool isStrong;
                if (strong is not null)
                {
                    hits = SearchUiService.SearchStrong(reader, strong, 0, SearchUiService.StrongPage);
                    isStrong = true;
                }
                else
                {
                    hits = SearchUiService.Search(reader, q, notes, SearchUiService.FetchLimit);
                    isStrong = false;
                }
                if (seq != _runSeq)
                {
                    return;
                }
                _strongOffset = hits.Count;
                _hits.Value = hits;
                _strongResults.Value = isStrong;
                _strongMore.Value = isStrong && hits.Count == SearchUiService.StrongPage;
                _busy.Value = false;
                _notice.Value = EmptyNotice(strong);
            }
            catch (Exception ex)
            {
                if (seq != _runSeq)
                {
                    return;
                }
                _busy.Value = false;
                _hits.Value = new List<SearchUiHit>();
                _strongResults.Value = false;
                _strongMore.Value = false;
                _notice.Value = Localization.Tr("Поиск не удался: ", "Search failed: ") + ex.Message;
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
            _notice.Value = Localization.Tr(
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
                var next = SearchUiService.SearchStrong(reader, strong, offset, SearchUiService.StrongPage);
                if (seq != _runSeq)
                {
                    return;
                }
                _strongOffset = offset + next.Count;
                var merged = new List<SearchUiHit>(_hits.Value);
                merged.AddRange(next);
                _hits.Value = merged;
                _strongMore.Value = next.Count == SearchUiService.StrongPage;
                _busy.Value = false;
            }
            catch (Exception)
            {
                if (seq == _runSeq)
                {
                    _busy.Value = false;
                }
            }
            finally
            {
                _runRevision.Value++;
            }
        });
    }

    // Empty-result explanation of the oracle: a Strong number gets the markup hint,
    // everything else the plain «Nothing found»; a visible omnibox card needs no notice.
    private string EmptyNotice(string? strong)
    {
        var scopedHasHits = _hits.Value.Count > 0;
        if (scopedHasHits || QueryRefParser.Parse(_query.Value) is not null)
        {
            return string.Empty;
        }
        return strong is not null
            ? Localization.Tr(
                "Стихов с " + strong + " не найдено — похоже, в этом переводе нет разметки Стронга.",
                "No verses tagged " + strong + " — this translation may lack Strong’s markup.")
            : Localization.Tr("Ничего не найдено.", "Nothing found.");
    }
}
