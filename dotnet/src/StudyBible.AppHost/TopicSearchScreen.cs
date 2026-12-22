using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Controls;
using AwAUI.Router;
using AwAUI.UI;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Thematic (semantic) search screen — port of
// apps/studybible-flutter/lib/screens/topic_search_screen.dart (Flutter v1.1.2).
// Thin UI over ITopicSearchEngine: query field, hit list, empty / index-not-installed
// notices. Tap on a hit opens the verse in the reading screen (ReaderSession + router,
// never a bare Navigator).
internal sealed class TopicSearchScreen : Component
{
    private const int Limit = 50;

    private readonly State<string> _query = new(string.Empty);
    private readonly State<List<TopicSearchHit>> _hits = new(new List<TopicSearchHit>());
    private readonly State<bool> _busy = new(false);
    private readonly State<bool> _searched = new(false);
    private readonly State<string> _notice = new(string.Empty);
    private readonly State<string> _error = new(string.Empty);

    private readonly object _gate = new();
    private int _reqSeq;
    private volatile bool _disposed;

    protected override void OnUnmount()
    {
        _disposed = true;
    }

    /// <summary>Render the topic-search UI into the parent's build context.</summary>
    public Node Render(Router router)
    {
        return BuildImpl(router);
    }

    protected override Node Build() => BuildImpl(this.UseRouter());

    private Node BuildImpl(Router router)
    {
        var services = ReaderSession.Services;
        string translation = AppSettings.Translation.Value;
        var module = services?.Catalog.Find(translation);
        bool installed = module is not null && TopicIndexReader.FindAuxModule(module.Path) is not null;

        // Embedded under the SearchScreen header — the oracle's TopicSearchScreen has no
        // header of its own either (search_screen.dart embeds it in the topic body).
        var page = new Div { Style = "display:flex;flex-direction:column;gap:12px;" };

        // Query row: field + Search button, disabled when the index is absent or a run is in flight.
        var box = new TextBox
        {
            Text = _query.Value,
            Watermark = Localization.Tr(
                "Тема: «прощение», «wisdom», «надежда в скорби»…",
                "Topic: “forgiveness”, “wisdom”, “hope in grief”…"),
            Style = "flex:1;min-width:200px;width:480px;",
            TextChanged = value => _query.Value = value ?? string.Empty,
            OnSubmit = _ => RunSearch(router),
        };
        var queryRow = new Div
        {
            Class = "row",
            Style = "flex-direction:row;align-items:center;gap:8px;",
            Children = new NodeList { box },
        };
        queryRow.Children.Add(new AwAUI.Controls.Button
        {
            IsAccent = true,
            IsEnabled = installed && !_busy.Value,
            OnClick = _ => RunSearch(router),
            Children = new NodeList { new Text(Localization.Tr("Найти", "Search")) },
        });
        page.Children.Add(queryRow);

        // Index-not-installed card (oracle: semanticVecInstalled false).
        if (!installed)
        {
            page.Children.Add(new Div
            {
                Class = "sb-card",
                Children = new NodeList
                {
                    new Icon { Document = ScreenChrome.BookIconDocument, Size = "18" },
                    new Text(Localization.Tr(
                        "Тематический индекс не установлен",
                        "Topical index not installed"))
                    { Style = "font-weight:600;color:var(--sb-text);" },
                    new Text(Localization.Tr(
                        "Положите модуль semantic-vec.sbz в каталог modules данных приложения и перезапустите поиск.",
                        "Place the semantic-vec.sbz module into the app data modules directory and search again."))
                    { Class = "sb-muted", Style = "font-size:13px;" },
                },
            });
        }

        if (_busy.Value)
        {
            page.Children.Add(new ProgressBar { IsIndeterminate = true, Style = "min-height:2px;max-height:2px;" });
        }

        if (!_busy.Value && _hits.Value.Count > 0)
        {
            page.Children.Add(new Text(Localization.Tr(
                "Найдено: " + _hits.Value.Count,
                "Found: " + _hits.Value.Count)) { Class = "sb-muted" });
        }

        if (_notice.Value.Length > 0 && installed)
        {
            page.Children.Add(new Text(_notice.Value) { Class = "sb-muted" });
        }

        if (_error.Value.Length > 0)
        {
            page.Children.Add(new Text(_error.Value) { Class = "sb-muted" });
        }

        if (!_searched.Value && installed && !_busy.Value)
        {
            page.Children.Add(new Text(Localization.Tr(
                "Ищет стихи по смыслу, а не по точным словам — можно по-русски и по-английски. Результаты отсортированы по релевантности.",
                "Finds verses by meaning, not exact words — Russian and English both work. Results are ranked by relevance."))
            { Style = "font-size:13px;color:var(--sb-muted);" });
        }

        // Hit list: rank chip + reference + snippet, tap opens the verse in the reading screen.
        var list = new Div { Class = "sb-search-list" };
        int rank = 1;
        foreach (var hit in _hits.Value)
        {
            list.Children.Add(HitTile(router, module, hit, rank++));
        }
        page.Children.Add(list);

        return page;
    }

    private void RunSearch(Router router)
    {
        var q = _query.Value.Trim();
        if (q.Length == 0) return;
        var services = ReaderSession.Services;
        var translation = AppSettings.Translation.Value;
        var module = services?.Catalog.Find(translation);
        if (module is null) return;
        // The oracle disables the input when the index is absent; the .NET TextBox has no
        // enabled switch, so a run without the index answers with the same card instead of
        // a silent empty search.
        if (TopicIndexReader.FindAuxModule(module.Path) is null)
        {
            _notice.Value = Localization.Tr(
                "Тематический индекс не установлен",
                "Topical index not installed");
            _hits.Value = new List<TopicSearchHit>();
            return;
        }

        // Oracle topic_search_screen.dart:119 — every run touches the query into the search
        // history (the same hist:search record the text mode writes).
        services!.TouchSearchHistory(q);
        var seq = ++_reqSeq;
        _busy.Value = true;
        _notice.Value = string.Empty;
        _error.Value = string.Empty;
        var modulePath = module?.Path;
        var cacheDir = services?.CacheDirectory;

        _ = Task.Run(() =>
        {
            try
            {
                List<TopicSearchHit> hits;
                if (modulePath is null) return;
                using (var engine = TopicSearchEngine.Open(modulePath, cacheDir))
                {
                    hits = engine is null
                        ? new List<TopicSearchHit>()
                        : new List<TopicSearchHit>(engine.Search(q, Limit));
                }
                lock (_gate)
                {
                    if (seq != _reqSeq || _disposed) return;
                    _hits.Value = hits;
                    _searched.Value = true;
                    _busy.Value = false;
                    _notice.Value = hits.Count == 0
                        ? Localization.Tr(
                            "Ничего не найдено. Попробуйте переформулировать — поиск тематический, точные слова не обязательны.",
                            "Nothing found. Try rephrasing — topical search does not need exact words.")
                        : string.Empty;
                }
            }
            catch (Exception ex)
            {
                lock (_gate)
                {
                    if (seq != _reqSeq || _disposed) return;
                    _busy.Value = false;
                    _error.Value = Localization.Tr("Поиск не удался: ", "Search failed: ") + ex.Message;
                }
            }
        });
    }

    private Node HitTile(Router router, CatalogModule? module, TopicSearchHit hit, int rank)
    {
        var reference = ReaderShell.BookAbbr(module, hit.Book, ReaderSession.Profile)
            + " " + hit.Chapter.ToString(CultureInfo.InvariantCulture)
            + ":" + hit.Verse.ToString(CultureInfo.InvariantCulture);
        var tile = new Div
        {
            Class = "sb-search-hit",
            Style = "display:flex;flex-direction:row;align-items:baseline;gap:8px;padding:4px 0;",
            Children = new NodeList
            {
                new Text(rank.ToString(CultureInfo.InvariantCulture))
                {
                    Style = "font-size:12px;font-weight:700;color:var(--sb-accent);min-width:18px;",
                },
                new Div
                {
                    Style = "flex:1;min-width:0;",
                    Children = new NodeList
                    {
                        new Text(reference)
                        {
                            Style = "font-weight:600;color:var(--sb-accent);font-size:13px;",
                        },
                        new Text(hit.Snippet)
                        {
                            Style = "font-size:13px;color:var(--sb-text);",
                            Class = "sb-muted",
                        },
                    },
                },
            },
            OnClick = _ => OpenHit(router, hit),
        };
        return tile;
    }

    private void OpenHit(Router router, TopicSearchHit hit)
    {
        ReaderSession.OpenChapter(hit.Book, hit.Chapter, hit.Verse);
        _ = router.GoAsync(StudyBibleRoutes.Reading(AppSettings.Translation.Value, hit.Book, hit.Chapter));
    }
}
