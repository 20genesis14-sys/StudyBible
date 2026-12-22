using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using StudyBible.App;
using StudyBible.Core;

namespace StudyBible.UI.AwAUI;

/// <summary>Testament section of the books grid: the 66-book canon splits at Malachi / Matthew.</summary>
public enum Testament
{
    Old,
    New,
}

/// <summary>One book tile of the Books grid: code, display names and chapter count.</summary>
public sealed record ShellBook(string Code, string Name, string Abbr, Testament Testament, int ChapterCount);

/// <summary>One row of the Home translations block: id, title and module language.</summary>
public sealed record ShellTranslation(string Id, string Title, string Language);

/// <summary>
/// Screen-facing reads over the module catalog (Stage 3 M3): which modules are translations,
/// and the books of one translation split into the Old and New Testament in canon order.
/// Display names come from the module itself and fall back to the built-in name profile.
/// </summary>
public static class ReaderShell
{
    /// <summary>Module meta <c>kind</c> of a readable translation.</summary>
    public const string BibleKind = "bible";

    /// <summary>
    /// Navigation rail composition in display order — the single structural truth the shell
    /// builds the rail from and the rail test pins: one section per destination, no duplicates.
    /// </summary>
    public static readonly IReadOnlyList<string> RailSections = new[]
    {
        "home", "books", "chapters", "reading", "search", "entries", "library", "settings",
    };

    private const int OldTestamentLastCanonOrder = 39;

    /// <summary>Installed translations: bible-kind modules that carry books, in catalog order.</summary>
    public static IReadOnlyList<ShellTranslation> Translations(ModuleCatalog catalog)
    {
        var list = new List<ShellTranslation>();
        foreach (var module in catalog.Modules)
        {
            if (!string.Equals(module.Kind, BibleKind, StringComparison.Ordinal) || module.Books.Count == 0)
            {
                continue;
            }
            list.Add(new ShellTranslation(module.Id, module.Title.Length > 0 ? module.Title : module.Id, module.Language));
        }
        return list;
    }

    /// <summary>Title of a module id for the Continue card, falling back to the id itself.</summary>
    public static string TranslationTitle(ModuleCatalog catalog, string? moduleId)
    {
        if (string.IsNullOrEmpty(moduleId))
        {
            return string.Empty;
        }
        var module = catalog.Find(moduleId);
        return module is null || module.Title.Length == 0 ? moduleId : module.Title;
    }

    /// <summary>
    /// Books of one translation: Old Testament first, then New, each in canon list order and
    /// in module order for books the canon does not place. Empty when the module carries no
    /// books.
    /// </summary>
    public static IReadOnlyList<ShellBook> BooksOf(CatalogModule module, NameProfile profile)
    {
        var canon = BookCatalog.Builtin;
        var rows = new List<(int Section, int Order, int Index, ShellBook Book)>(module.Books.Count);
        for (var index = 0; index < module.Books.Count; index++)
        {
            var book = module.Books[index];
            var entry = BookCode.TryCreate(book.Code, out var code) ? canon.ByCode(code) : null;
            var order = entry?.Order(BookOrder.List);
            var section = order is <= OldTestamentLastCanonOrder ? 0 : 1;
            var name = book.Title.Length > 0 ? book.Title : entry is null ? book.Code : entry.Name(profile);
            var abbr = entry is null ? book.Code : Abbreviation(entry, profile);
            rows.Add((section, order ?? int.MaxValue, index,
                new ShellBook(book.Code, name, abbr, section == 0 ? Testament.Old : Testament.New, book.ChapterCount)));
        }
        return rows
            .OrderBy(static row => row.Section)
            .ThenBy(static row => row.Order)
            .ThenBy(static row => row.Index)
            .Select(static row => row.Book)
            .ToList();
    }

    /// <summary>Display name of one book of a module (module title, then the name profile).</summary>
    public static string BookName(CatalogModule? module, string code, NameProfile profile)
    {
        var book = FindBook(module, code);
        if (book is not null && book.Title.Length > 0)
        {
            return book.Title;
        }
        if (BookCode.TryCreate(code, out var parsed) && BookCatalog.Builtin.ByCode(parsed) is { } entry)
        {
            return entry.Name(profile);
        }
        return code;
    }

    /// <summary>Abbreviation of one book for the narrow book tiles.</summary>
    public static string BookAbbr(CatalogModule? module, string code, NameProfile profile)
    {
        var book = FindBook(module, code);
        if (book is not null && book.Title.Length > 0)
        {
            return book.Title;
        }
        if (BookCode.TryCreate(code, out var parsed) && BookCatalog.Builtin.ByCode(parsed) is { } entry)
        {
            return Abbreviation(entry, profile);
        }
        return code;
    }

    private static CatalogBook? FindBook(CatalogModule? module, string code) =>
        module?.Books.FirstOrDefault(b => string.Equals(b.Code, code, StringComparison.Ordinal));

    private static string Abbreviation(Book entry, NameProfile profile)
    {
        var abbr = entry.Abbr(profile);
        return abbr.Length > 0 ? abbr : entry.Code.AsString();
    }
}

/// <summary>
/// Reader position over <see cref="AppServices"/> (Stage 3 M3): opening a chapter and switching
/// the translation are the two writes the screens perform, and both persist through
/// <see cref="ReaderSettingsStore"/> so the next screen and the next launch see them.
/// </summary>
public sealed class ReaderShellState
{
    private readonly AppServices _services;
    private ChapterNavigationLoader? _navigation;
    private IChapterDataSource? _navigationSource;
    private Task? _pendingNavigation;
    private ChapterRef? _pendingNavigationRef;

    public ReaderShellState(AppServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    public AppServices Services => _services;

    /// <summary>Layer list the reading pane loads in readerMode Reading: the chapter text only.</summary>
    public static IReadOnlyList<string> ReadingLayerIds { get; } = new[] { LayerIds.Chapter };

    /// <summary>
    /// Chapter navigation of the reading screen (Stage 3 M4): one <see cref="ChapterNavigationLoader"/>
    /// per chapter data source, so a newer navigation cancels the previous chapter's batch and a
    /// module switch rebuilds the loader over the new source instead of reading a retired one.
    /// </summary>
    public ChapterNavigationLoader NavigationLoader
    {
        get
        {
            var source = _services.ChapterSource;
            if (_navigation is null || !ReferenceEquals(_navigationSource, source))
            {
                _navigationSource = source;
                _navigation = new ChapterNavigationLoader(_services.Pipeline, source, ReadingLayerIds);
            }
            return _navigation;
        }
    }

    /// <summary>
    /// Navigate the reading pane to a chapter (Stage 3 M4). A batch already committed for the
    /// same chapter is reused instead of re-read, and a navigation already in flight for that
    /// chapter is awaited instead of cancelled and restarted — so a preload started while the
    /// route is still changing lands on the screen's first frame. The loader still cancels a
    /// pending batch when another chapter is requested.
    /// </summary>
    public Task NavigateToAsync(ChapterRef reference)
    {
        var loader = NavigationLoader;
        if (loader.Data is { } data && data.Chapter == reference)
        {
            return Task.CompletedTask;
        }
        if (_pendingNavigation is { IsCompleted: false } pending && _pendingNavigationRef == reference)
        {
            return pending;
        }
        _pendingNavigationRef = reference;
        var task = loader.NavigateAsync(reference);
        _pendingNavigation = task;
        return task;
    }

    /// <summary>The chapter of a batch already loaded for this reference, null when none is.</summary>
    public Chapter? LoadedChapter(ChapterRef reference)
    {
        var loader = NavigationLoader;
        return loader.Data is { } data && data.Chapter == reference ? ChapterOf(data) : null;
    }

    /// <summary>The chapter of a loaded batch, null when the "chapter" need produced nothing.</summary>
    public static Chapter? ChapterOf(ChapterData data) =>
        data.Layers.TryGetValue(LayerIds.Chapter, out var layers)
        && layers.TryGetValue(ChapterLayer.NeedChapter, out var payload)
            ? payload as Chapter
            : null;

    /// <summary>Stored reading position: module, book, chapter, verse.</summary>
    public ReadingPosition Position => _services.Settings.Position;

    /// <summary>Module id the reading flow reads from, empty when the catalog has no module.</summary>
    public string ModuleId => _services.ReadingModuleId ?? string.Empty;

    /// <summary>Module of the reading flow, null when the catalog is empty.</summary>
    public CatalogModule? ActiveModule => _services.Catalog.Find(_services.ReadingModuleId);

    /// <summary>Installed translations for the Home translations block.</summary>
    public IReadOnlyList<ShellTranslation> Translations => ReaderShell.Translations(_services.Catalog);

    /// <summary>Chapters of a book in the reading module; 0 when the book or versification is unknown.</summary>
    public int ChapterCount(string book)
    {
        var module = ActiveModule;
        if (module is null)
        {
            return 0;
        }
        foreach (var entry in module.Books)
        {
            if (string.Equals(entry.Code, book, StringComparison.Ordinal))
            {
                return entry.ChapterCount;
            }
        }
        return 0;
    }

    /// <summary>
    /// Persist the position of a chapter the user opened: the module of the reading flow, the
    /// book, the chapter and the verse (1 for a chapter grid tap).
    /// </summary>
    public ReadingPosition OpenChapter(string book, int chapter, int verse = 1)
    {
        var position = Position with { Module = ModuleId, Book = book, Chapter = chapter, Verse = verse };
        var chapters = ChapterCount(book);
        if (chapters > 0 && chapter > chapters)
        {
            position = position with { Chapter = chapters };
        }
        return Save(position);
    }

    /// <summary>
    /// Switch the active translation and keep the position when the new module carries the
    /// same book; otherwise land on its first book, first chapter. A module that is not an
    /// installed translation leaves both the settings and the position untouched.
    /// </summary>
    public ReadingPosition SelectTranslation(string moduleId)
    {
        var module = _services.Catalog.Find(moduleId);
        if (module is null
            || !string.Equals(module.Kind, ReaderShell.BibleKind, StringComparison.Ordinal)
            || module.Books.Count == 0)
        {
            return Position;
        }
        var position = Position;
        var keepsBook = module.Books.Any(b => string.Equals(b.Code, position.Book, StringComparison.Ordinal));
        var book = keepsBook ? position.Book : module.Books[0].Code;
        var chapters = module.Books.First(b => string.Equals(b.Code, book, StringComparison.Ordinal)).ChapterCount;
        var chapter = keepsBook && (chapters <= 0 || position.Chapter <= chapters) ? position.Chapter : 1;
        return Save(position with { Module = moduleId, Book = book, Chapter = chapter });
    }

    /// <summary>Persist the verse the reader scrolled to or tapped, keeping the rest of the position.</summary>
    public ReadingPosition SaveVerse(int verse)
    {
        var position = Position with { Verse = Math.Max(1, verse) };
        return Save(position);
    }

    /// <summary>Persist the interface language (ru/en) next to the reader settings.</summary>
    public ReaderSettings SaveLanguage(UiLanguage language) =>
        SaveSettings(_services.Settings with { Language = language });

    /// <summary>Persist the colour theme next to the reader settings.</summary>
    public ReaderSettings SaveTheme(UiTheme theme) =>
        SaveSettings(_services.Settings with { Theme = theme });

    /// <summary>Persist the reading pane mode (Reading or Study) next to the reader settings.</summary>
    public ReaderSettings SaveReaderMode(ReaderMode mode) =>
        SaveSettings(_services.Settings with { ReaderMode = mode });

    private ReadingPosition Save(ReadingPosition position)
    {
        SaveSettings(_services.Settings with { Position = position });
        return _services.Settings.Position;
    }

    private ReaderSettings SaveSettings(ReaderSettings settings)
    {
        _services.SaveSettings(settings);
        return _services.Settings;
    }
}
