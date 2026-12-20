using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StudyBible.Core;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Reader shell reads and writes of Stage 3 M3: the translations block lists installed bible
/// modules only, the book grid splits a module into Old and New Testament in canon order, and
/// opening a chapter or switching the translation persists the reading position so a fresh
/// AppServices over the same userdata.db (the next launch) sees it.
/// </summary>
public class AppHostShellTests
{
    private static (string DataDir, string UserDataPath) NewDataRoot(params string[] modules)
    {
        var dataDir = AwAuiTestData.NewTempDir();
        var modulesDir = Path.Combine(dataDir, "modules");
        foreach (var module in modules)
        {
            AwAuiTestData.LinkModule(modulesDir, module);
        }
        return (dataDir, Path.Combine(dataDir, "userdata.db"));
    }

    private static CatalogModule Module(CatalogModule module, params CatalogBook[] books) =>
        module with { Books = books };

    [Fact]
    public void Catalog_exposes_the_module_kind_needed_by_the_translations_block()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, _) = NewDataRoot("russyn.sb", "openbible-xrefs.sb");
        var catalog = ModuleCatalog.Scan(Path.Combine(dataDir, "modules"));
        Assert.Equal("bible", catalog.Find("russyn")!.Kind);
        Assert.Equal("layer", catalog.Find("openbible-xrefs")!.Kind);
    }

    [Fact]
    public void Translations_list_installed_bible_modules_only()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, _) = NewDataRoot("russyn.sb", "openbible-xrefs.sb");
        var catalog = ModuleCatalog.Scan(Path.Combine(dataDir, "modules"));
        var translations = ReaderShell.Translations(catalog);
        Assert.Contains(translations, t => t.Id == "russyn");
        Assert.DoesNotContain(translations, t => t.Id == "openbible-xrefs");
        var russyn = translations.Single(t => t.Id == "russyn");
        Assert.Contains("Синодальный", russyn.Title);
        Assert.Equal("ru", russyn.Language);
        Assert.Equal(translations.Count, translations.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(russyn.Title, ReaderShell.TranslationTitle(catalog, "russyn"));
        Assert.Equal("no-such-module", ReaderShell.TranslationTitle(catalog, "no-such-module"));
        Assert.Equal(string.Empty, ReaderShell.TranslationTitle(catalog, null));
    }

    [Fact]
    public void Books_of_a_module_split_into_two_testaments_in_canon_order()
    {
        var module = Module(
            new CatalogModule("synthetic", "Synthetic", "ru", "ltr", "rsc", "1", "synthetic.sb", Array.Empty<CatalogBook>()),
            new CatalogBook("JHN", "Евангелие от Иоанна", 3, 21),
            new CatalogBook("GEN", "Бытие", 1, 50),
            new CatalogBook("REV", "Откровение Иоанна Богослова", 5, 22),
            new CatalogBook("DEU", "Второзаконие", 2, 34),
            new CatalogBook("MAT", "Евангелие от Матфея", 4, 28));

        var books = ReaderShell.BooksOf(module, NameProfile.Synodal);
        Assert.Equal(new[] { "GEN", "DEU", "MAT", "JHN", "REV" }, books.Select(b => b.Code));
        Assert.Equal(
            new[] { Testament.Old, Testament.Old, Testament.New, Testament.New, Testament.New },
            books.Select(b => b.Testament));
        Assert.Equal(new[] { 50, 34, 28, 21, 22 }, books.Select(b => b.ChapterCount));
        Assert.Equal("Бытие", books[0].Name);
        Assert.Equal("Быт", books[0].Abbr);
    }

    [Fact]
    public void Books_without_a_place_in_the_canon_keep_module_order_after_the_placed_ones()
    {
        var module = Module(
            new CatalogModule("synthetic", "Synthetic", "en", "ltr", "eng", "1", "synthetic.sb", Array.Empty<CatalogBook>()),
            new CatalogBook("ZZZ", "Appendix", 1, 0),
            new CatalogBook("MAT", string.Empty, 2, 28),
            new CatalogBook("GEN", string.Empty, 3, 50));

        var books = ReaderShell.BooksOf(module, NameProfile.English);
        Assert.Equal(new[] { "GEN", "MAT", "ZZZ" }, books.Select(b => b.Code));
        // An empty module title falls back to the built-in name profile.
        Assert.Equal("Genesis", books[0].Name);
        Assert.Equal("Gen", books[0].Abbr);
        Assert.Equal("Appendix", books[2].Name);
        Assert.Equal("ZZZ", books[2].Abbr);
    }

    [Fact]
    public void Book_names_follow_the_module_then_the_name_profile()
    {
        var module = new CatalogModule("synthetic", "Synthetic", "ru", "ltr", "rsc", "1", "synthetic.sb",
            new[] { new CatalogBook("GEN", "Бытие", 1, 50) });
        Assert.Equal("Бытие", ReaderShell.BookName(module, "GEN", NameProfile.English));
        Assert.Equal("Exodus", ReaderShell.BookName(module, "EXO", NameProfile.English));
        Assert.Equal("Исход", ReaderShell.BookName(module, "EXO", NameProfile.Synodal));
        Assert.Equal("Исх", ReaderShell.BookAbbr(module, "EXO", NameProfile.Synodal));
        Assert.Equal("Исход", ReaderShell.BookName(null, "EXO", NameProfile.Synodal));
        Assert.Equal("ZZZ", ReaderShell.BookName(null, "ZZZ", NameProfile.Synodal));
    }

    [Fact]
    public void Opening_a_chapter_persists_the_position_across_a_restart()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot("russyn.sb");
        using (var services = AppServices.Create(dataDir, userDataPath))
        {
            var state = new ReaderShellState(services);
            Assert.Equal("russyn", state.ModuleId);
            Assert.Equal(50, state.ChapterCount("GEN"));
            Assert.Equal(21, state.ChapterCount("JHN"));
            Assert.Equal(0, state.ChapterCount("no-such-book"));

            var position = state.OpenChapter("JHN", 3);
            Assert.Equal(new ReadingPosition("russyn", "JHN", 3, 1), position);
            Assert.Equal(position, services.Settings.Position);
            // A chapter past the end of the book lands on its last chapter.
            Assert.Equal(new ReadingPosition("russyn", "JHN", 21, 1), state.OpenChapter("JHN", 99));
            var verse = state.OpenChapter("JHN", 3, 16);
            Assert.Equal(new ReadingPosition("russyn", "JHN", 3, 16), verse);
        }
        using (var restarted = AppServices.Create(dataDir, userDataPath))
        {
            var state = new ReaderShellState(restarted);
            Assert.Equal("russyn", state.ModuleId);
            Assert.Equal(new ReadingPosition("russyn", "JHN", 3, 16), state.Position);
        }
    }

    [Fact]
    public void Switching_the_translation_rewires_the_reading_module_and_keeps_the_book()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot("russyn.sb", "ru_rlob.sb");
        using var services = AppServices.Create(dataDir, userDataPath);
        var state = new ReaderShellState(services);
        var modules = services.Catalog;
        var russyn = modules.Find("russyn")!;
        var rlob = modules.Find("ru_rlob")!;
        Assert.NotNull(rlob);
        var shared = russyn.Books.First(b => rlob.Books.Any(x => x.Code == b.Code));

        state.OpenChapter(shared.Code, 2);
        var kept = state.SelectTranslation("ru_rlob");
        Assert.Equal("ru_rlob", kept.Module);
        Assert.Equal(shared.Code, kept.Book);
        Assert.Equal("ru_rlob", services.ReadingModuleId);
        Assert.Equal("ru_rlob", services.Settings.Position.Module);

        // A book the new translation does not carry falls back to its first book, chapter 1.
        var missing = russyn.Books.First(b => !rlob.Books.Any(x => x.Code == b.Code));
        Assert.Equal("russyn", state.SelectTranslation("russyn").Module);
        Assert.Equal(missing.Code, state.OpenChapter(missing.Code, 4).Book);
        var moved = state.SelectTranslation("ru_rlob");
        Assert.Equal("ru_rlob", moved.Module);
        Assert.Equal(rlob.Books[0].Code, moved.Book);
        Assert.Equal(1, moved.Chapter);
    }

    [Fact]
    public void Selecting_a_module_that_is_not_an_installed_translation_changes_nothing()
    {
        AwAuiTestData.RequireDataDirectory();
        var (dataDir, userDataPath) = NewDataRoot("russyn.sb", "openbible-xrefs.sb");
        using var services = AppServices.Create(dataDir, userDataPath);
        var state = new ReaderShellState(services);
        state.OpenChapter("GEN", 7);
        var before = state.Position;
        Assert.Equal(before, state.SelectTranslation("openbible-xrefs"));
        Assert.Equal(before, state.SelectTranslation("no-such-module"));
        Assert.Equal("russyn", services.ReadingModuleId);
    }

    [Fact]
    public void Language_and_theme_survive_a_restart()
    {
        var dataDir = AwAuiTestData.NewTempDir();
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        using (var services = AppServices.Create(dataDir, userDataPath))
        {
            var state = new ReaderShellState(services);
            Assert.Equal(UiLanguage.En, state.SaveLanguage(UiLanguage.En).Language);
            Assert.Equal(UiTheme.Dark, state.SaveTheme(UiTheme.Dark).Theme);
        }
        using (var restarted = AppServices.Create(dataDir, userDataPath))
        {
            Assert.Equal(UiLanguage.En, restarted.Settings.Language);
            Assert.Equal(UiTheme.Dark, restarted.Settings.Theme);
        }
    }
}
