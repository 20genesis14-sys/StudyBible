using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.Router;
using AwAUI.UI;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Library (Stage 3 M7): the installed modules — id, title, kind, language — and the module
// import. A .sb/.sbz file chosen through the platform file picker is validated, placed into
// the modules directory, the catalog is re-scanned and the user records are re-linked, so the
// module is live in Home and Reading and survives the next launch (docs/OPEN-QUESTIONS.md,
// module import question of M7).
internal sealed class ModulesScreen : Component
{
    private const string PillBase =
        "min-height:40px;padding:8px 14px;display:flex;align-items:center;justify-content:center;"
        + "font-size:13px;border-radius:8px;box-sizing:border-box;cursor:pointer;";
    private const string PillIdle =
        "background:var(--sb-surface);border:1px solid var(--sb-border);color:var(--sb-text);";
    private const string PillActive =
        "background:var(--sb-accent);border:1px solid var(--sb-accent);color:var(--sb-accent-text);font-weight:600;";

    private readonly State<string> _notice = new(string.Empty);
    private readonly State<bool> _noticeError = new(false);
    private readonly State<bool> _busy = new(false);
    private readonly State<int> _catalogRevision = new(0);

    protected override Node Build()
    {
        Router router = this.UseRouter();
        string notice = _notice.Value;
        bool noticeError = _noticeError.Value;
        bool busy = _busy.Value;
        _ = _catalogRevision.Value;
        _ = AppSettings.SettingsRevision.Value;

        var page = new Div { Class = "sb-page" };
        page.Children.Add(ScreenChrome.Header(
            ScreenChrome.UpButton(router, StudyBibleRoutes.ModulesName, AppSettings.Book.Value,
                AppSettings.Translation.Value, AppSettings.Chapter.Value, Localization.Tr("Назад", "Back")),
            Localization.Tr("Библиотека", "Library"),
            Localization.Tr("Установленные модули и импорт", "Installed modules and import")));

        if (ReaderSession.Failure is { } failure)
        {
            page.Children.Add(new Div
            {
                Class = "sb-card",
                Children =
                {
                    new Text(Localization.Tr("Данные недоступны", "Data unavailable")) { Class = "sb-card-label" },
                    new Text(failure) { Class = "sb-muted" },
                },
            });
            return page;
        }

        var services = ReaderSession.Services;
        var catalog = services.Catalog;

        var importCard = new Div { Class = "sb-card" };
        importCard.Children.Add(new Text(Localization.Tr("Импорт модуля", "Import a module")) { Class = "sb-card-label" });
        importCard.Children.Add(new Div
        {
            Class = "row",
            Style = "flex-wrap:wrap;flex-direction:row;align-items:center;gap:8px;",
            Children =
            {
                new Div
                {
                    Class = busy ? "pill" : "pill active",
                    Style = PillBase + (busy ? PillIdle : PillActive),
                    AriaLabel = Localization.Tr("Импортировать модуль", "Import a module"),
                    Children = new NodeList
                    {
                        new Text(busy
                            ? Localization.Tr("Импорт…", "Importing…")
                            : Localization.Tr("Выбрать файл .sb или .sbz", "Choose a .sb or .sbz file"))
                        {
                            Style = "font-size:13px;color:" + (busy ? "var(--sb-text)" : "var(--sb-accent-text)") + ";",
                        },
                    },
                    OnClick = ev =>
                    {
                        if (!_busy.Value)
                        {
                            _ = PickAndImportAsync();
                        }
                    },
                },
            },
        });
        importCard.Children.Add(new Text(Localization.Tr(
            "Файл проверяется, копируется в папку modules, каталог пересканируется, записи перепривязываются.",
            "The file is validated, copied into the modules directory, the catalog is re-scanned and the records are re-linked."))
        { Class = "sb-muted" });
        if (notice.Length > 0)
        {
            importCard.Children.Add(new Text(notice)
            {
                Style = "font-size:13px;color:" + (noticeError ? "var(--sb-accent)" : "var(--sb-text)") + ";",
            });
        }
        page.Children.Add(importCard);

        var listCard = new Div { Class = "sb-card" };
        listCard.Children.Add(new Text(
            Localization.Tr("Установленные модули", "Installed modules") + " ("
            + catalog.Modules.Count.ToString(CultureInfo.InvariantCulture) + ")")
        { Class = "sb-card-label" });
        if (catalog.Modules.Count == 0)
        {
            listCard.Children.Add(new Text(Localization.Tr("Модулей нет: импортируйте .sb или .sbz.",
                "No modules yet: import a .sb or .sbz file.")) { Class = "sb-muted" });
        }
        foreach (var module in catalog.Modules)
        {
            listCard.Children.Add(ModuleRow(module));
        }
        page.Children.Add(listCard);

        if (catalog.Failures.Count > 0)
        {
            var failuresCard = new Div { Class = "sb-card" };
            failuresCard.Children.Add(new Text(Localization.Tr("Нечитаемые файлы", "Unreadable files")) { Class = "sb-card-label" });
            foreach (var failureEntry in catalog.Failures)
            {
                failuresCard.Children.Add(new Text(Path.GetFileName(failureEntry.Path) + " — " + failureEntry.Message)
                { Class = "sb-muted" });
            }
            page.Children.Add(failuresCard);
        }
        return page;
    }

    private static Node ModuleRow(CatalogModule module)
    {
        string details = module.Id
            + (module.Kind.Length > 0 ? " · " + module.Kind : string.Empty)
            + (module.Language.Length > 0 ? " · " + module.Language.ToUpperInvariant() : string.Empty);
        return new Div
        {
            Class = "row",
            Style = "flex-wrap:wrap;flex-direction:row;justify-content:space-between;gap:8px;padding:8px 10px;"
                + "border:1px solid var(--sb-border);border-radius:10px;box-sizing:border-box;",
            Children =
            {
                new Text(module.Title.Length > 0 ? module.Title : module.Id) { Class = "sb-row-title" },
                new Text(details) { Class = "sb-muted" },
            },
        };
    }

    // Pick one module file through the platform picker and import it. The picker is the
    // AwAUI StorageProvider of the window root (zenity/kdialog on the X11 desktop, the
    // system document picker on Android); a cancelled pick leaves the page untouched.
    private async Task PickAndImportAsync()
    {
        _busy.Value = true;
        _noticeError.Value = false;
        _notice.Value = Localization.Tr("Выбор файла…", "Choosing a file…");
        try
        {
            StorageProvider provider = Platform.Files;
            if (!provider.IsSupported)
            {
                Fail(Localization.Tr("Выбор файла недоступен на этой платформе.",
                    "Choosing a file is not available on this platform."));
                return;
            }
            var options = new FilePickerOptions
            {
                Title = Localization.Tr("Модуль StudyBible", "StudyBible module"),
                AllowMultiple = false,
            };
            var moduleType = new FilePickerFileType("StudyBible module");
            moduleType.Patterns.Add("*.sb");
            moduleType.Patterns.Add("*.sbz");
            moduleType.MimeTypes.Add("application/octet-stream");
            options.FileTypes.Add(moduleType);
            PickerResult<IReadOnlyList<StorageFile>> picked = await provider.PickFilesAsync(options);
            if (picked.Status == PickerStatus.Unsupported)
            {
                Fail(Localization.Tr("Выбор файла недоступен на этой платформе.",
                    "Choosing a file is not available on this platform."));
                return;
            }
            if (picked.Status == PickerStatus.Failed)
            {
                Fail(Localization.Tr("Импорт не выполнен: ", "Import failed: ") + picked.Error?.Message);
                return;
            }
            if (picked.Status != PickerStatus.Ok || picked.Value is not { Count: > 0 } pickedFiles)
            {
                _notice.Value = string.Empty;
                return;
            }
            StorageFile file = pickedFiles[0];
            var result = await ReaderSession.ImportModuleAsync(file.Name, () => file.OpenReadAsync());
            _noticeError.Value = !result.Ok;
            _notice.Value = result.Ok
                ? Localization.Tr("Модуль установлен: ", "Module installed: ") + result.Message
                : Localization.Tr("Импорт не выполнен: ", "Import failed: ") + result.Message;
            _catalogRevision.Value = _catalogRevision.Value + 1;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Fail(Localization.Tr("Импорт не выполнен: ", "Import failed: ") + e.Message);
        }
        finally
        {
            _busy.Value = false;
        }
    }

    private void Fail(string message)
    {
        _noticeError.Value = true;
        _notice.Value = message;
    }
}
