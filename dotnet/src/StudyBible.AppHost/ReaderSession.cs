using System;
using System.IO;
using System.Linq;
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

    public static AppServices Services => _services
        ?? throw new InvalidOperationException("ReaderSession.Start() has not run");

    public static ReaderShellState State => _state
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
        var settings = _services.Settings;
        if (!firstRun)
        {
            AppSettings.Language.Value = settings.Language == UiLanguage.Ru ? "ru" : "en";
            if (!forceDark && settings.Theme != UiTheme.System)
            {
                AppSettings.IsDark.Value = settings.Theme == UiTheme.Dark;
            }
        }
        string moduleId = _services.ReadingModuleId ?? string.Empty;
        if (moduleId.Length == 0)
        {
            return;
        }
        var module = _services.Catalog.Find(moduleId);
        var position = settings.Position;
        string book = module is not null && module.Books.Any(b => b.Code == position.Book)
            ? position.Book
            : module is not null && module.Books.Count > 0 ? module.Books[0].Code : AppSettings.BookDefault;
        AppSettings.Translation.Value = moduleId;
        AppSettings.Book.Value = book;
        AppSettings.Chapter.Value = string.Equals(book, position.Book, StringComparison.Ordinal)
            ? position.Chapter
            : AppSettings.ChapterDefault;
    }

    // Persist a chapter open and keep the shell cells in step with the stored position.
    public static ReadingPosition OpenChapter(string book, int chapter, int verse = 1)
    {
        var position = State.OpenChapter(book, chapter, verse);
        ApplyPosition(position);
        return position;
    }

    public static ReadingPosition SelectTranslation(string moduleId)
    {
        var position = State.SelectTranslation(moduleId);
        ApplyPosition(position);
        return position;
    }

    // A book the user picked on the Books screen: it becomes the position at its first
    // chapter, so the Continue card and the rail always show the same place.
    public static void SelectBook(string book) => OpenChapter(book, AppSettings.ChapterDefault);

    public static void SetLanguage(string language)
    {
        string next = string.Equals(language, "ru", StringComparison.OrdinalIgnoreCase) ? "ru" : "en";
        AppSettings.Language.Value = next;
        if (_state is not null)
        {
            _state.SaveLanguage(next == "ru" ? UiLanguage.Ru : UiLanguage.En);
        }
    }

    public static void SetTheme(bool dark)
    {
        AppSettings.IsDark.Value = dark;
        if (_state is not null)
        {
            _state.SaveTheme(dark ? UiTheme.Dark : UiTheme.Light);
        }
    }

    public static void ToggleLanguage() => SetLanguage(AppSettings.Language.Value == "ru" ? "en" : "ru");

    public static void ToggleTheme() => SetTheme(!AppSettings.IsDark.Value);

    private static void ApplyPosition(ReadingPosition position)
    {
        if (position.Module.Length > 0)
        {
            AppSettings.Translation.Value = position.Module;
        }
        AppSettings.Book.Value = position.Book;
        AppSettings.Chapter.Value = position.Chapter;
    }
}
