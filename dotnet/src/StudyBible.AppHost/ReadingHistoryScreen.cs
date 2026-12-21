using System;
using System.Globalization;
using AwAUI.Router;
using AwAUI.UI;
using StudyBible.Data;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Full reading history (OQ 94 tails; oracle: apps/studybible-flutter/lib/screens/history_screen.dart):
// every chapter entry of userdata.db, newest first — the chip strip of Home only shows the last
// six. The oracle screen carries no clear action, so neither does this one. Dictionary and search
// entries (hist:dict, hist:search) lead to the lexicon and search screens, which this shell does
// not have yet, so the list holds the chapter entries the reading flow records.
internal sealed class ReadingHistoryScreen : Component
{
    protected override Node Build()
    {
        Router router = this.UseRouter();
        _ = AppSettings.SettingsRevision.Value;
        var page = new Div { Class = "sb-page" };
        page.Children.Add(ScreenChrome.Header(
            ScreenChrome.UpButton(router, StudyBibleRoutes.HistoryName, AppSettings.Book.Value,
                AppSettings.Translation.Value, AppSettings.Chapter.Value, Localization.Tr("Назад", "Back")),
            Localization.Tr("История", "History"),
            Localization.Tr("Главы и стихи по всем переводам", "Chapters and verses across translations")));

        if (ReaderSession.Failure is { } failure)
        {
            page.Children.Add(new Div
            {
                Class = "sb-card",
                Children = { new Text(failure) { Class = "sb-muted" } },
            });
            return page;
        }

        var services = ReaderSession.Services;
        var entries = services.ReadingHistory();
        if (entries.Count == 0)
        {
            page.Children.Add(new Div
            {
                Class = "sb-card",
                Children =
                {
                    new Text(Localization.Tr("История пуста — откройте любую главу",
                        "History is empty — open any chapter")) { Class = "sb-muted" },
                },
            });
            return page;
        }

        var list = new Div { Style = "display:flex;flex-direction:column;gap:2px;" };
        var catalog = services.Catalog;
        foreach (var entry in entries)
        {
            list.Children.Add(Row(router, services, catalog, entry));
        }
        page.Children.Add(list);
        return page;
    }

    private static Node Row(Router router, AppServices services, ModuleCatalog catalog, UserEntry entry)
    {
        string book = entry.Book;
        int chapter = entry.Chapter;
        int verse = entry.Verse;
        var module = catalog.Find(services.ReadingModuleId);
        string title = BookShort.Of(module, book, ReaderSession.Profile) + " "
            + chapter.ToString(CultureInfo.InvariantCulture)
            + (verse > 0 ? ":" + verse.ToString(CultureInfo.InvariantCulture) : string.Empty);
        string subtitle = ReaderShell.TranslationTitle(catalog, entry.Module) + " · " + TimeText(entry.Updated);
        var row = new Div
        {
            Style = "display:flex;flex-direction:row;align-items:center;gap:10px;padding:10px 4px;"
                + "border-bottom:1px solid var(--sb-border);cursor:pointer;",
        };
        var lines = new Div { Style = "flex:1;display:flex;flex-direction:column;gap:2px;min-width:0;" };
        lines.Children.Add(new Text(title) { Class = "sb-row-title" });
        lines.Children.Add(new Text(subtitle) { Class = "sb-muted" });
        row.Children.Add(lines);
        row.Children.Add(new Text("›") { Style = "font-size:15px;color:var(--sb-muted);" });
        // Oracle: the row opens the entry in its own module (history_screen.dart passes e.module);
        // a translation that is no longer installed falls back to the current one inside
        // ReaderSession.OpenChapterIn, so the tap never leaves the reader on a broken route.
        row.OnClick = ev =>
        {
            var opened = ReaderSession.OpenChapterIn(entry.Module, book, chapter, verse > 0 ? verse : 1);
            _ = router.GoAsync(StudyBibleRoutes.Reading(opened.Module, opened.Book, opened.Chapter));
        };
        return row;
    }

    // Oracle: "dd.MM.yyyy HH:mm" of the record's update time, local.
    private static string TimeText(long unixMilliseconds)
    {
        if (unixMilliseconds <= 0)
        {
            return string.Empty;
        }
        var time = DateTimeOffset.FromUnixTimeMilliseconds(unixMilliseconds).LocalDateTime;
        return time.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
    }
}
