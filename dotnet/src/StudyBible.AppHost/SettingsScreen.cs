using System;
using System.Globalization;
using AwAUI.Router;
using AwAUI.UI;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Settings (Stage 3 M7): every stored reader setting on one page — theme, interface
// language, text size, reading mode, the four reading-pane layers, the cross-reference
// module, the interlinear originals module (OQ 102) and the module cache budget. Each
// control writes through ReaderSession, so the change lands in the canonical ui_settings
// document, applies to the open screens and survives a restart.
internal sealed class SettingsScreen : Component
{
    private const double FontStep = 0.1;
    private const double TtsRateStep = 0.1;
    private const int CacheStepMb = 100;
    private const string PillBase =
        "min-height:40px;padding:8px 14px;display:flex;align-items:center;justify-content:center;"
        + "font-size:13px;border-radius:8px;box-sizing:border-box;white-space:nowrap;cursor:pointer;";
    private const string PillIdle =
        "background:var(--sb-surface);border:1px solid var(--sb-border);color:var(--sb-text);";
    private const string PillActive =
        "background:var(--sb-accent);border:1px solid var(--sb-accent);color:var(--sb-accent-text);font-weight:600;";

    protected override Node Build()
    {
        Router router = this.UseRouter();
        bool ru = AppSettings.Language.Value == "ru";
        UiTheme theme = AppSettings.Theme.Value;
        double fontScale = AppSettings.FontScale.Value;
        ReaderMode mode = AppSettings.ReaderMode.Value;
        ReaderLayerSet layers = AppSettings.Layers.Value;
        string readingFont = AppSettings.ReadingFont.Value;
        string xref = AppSettings.XrefModule.Value;
        string interlinear = AppSettings.InterlinearModule.Value;
        string compare = AppSettings.ParallelModule.Value;
        int cacheMb = AppSettings.ModuleCacheMb.Value;
        _ = AppSettings.SettingsRevision.Value;

        var page = new Div { Class = "sb-page" };
        page.Children.Add(ScreenChrome.Header(
            ScreenChrome.UpButton(router, StudyBibleRoutes.SettingsName, AppSettings.Book.Value,
                AppSettings.Translation.Value, AppSettings.Chapter.Value, Localization.Tr("Назад", "Back")),
            Localization.Tr("Настройки", "Settings"),
            Localization.Tr("Чтение, интерфейс и модули", "Reading, interface and modules")));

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

        page.Children.Add(Card(Localization.Tr("Тема", "Theme"),
            Row(
                Option(Localization.Tr("Светлая", "Light"), theme == UiTheme.Light, () => ReaderSession.SetUiTheme(UiTheme.Light)),
                Option(Localization.Tr("Тёмная", "Dark"), theme == UiTheme.Dark, () => ReaderSession.SetUiTheme(UiTheme.Dark)),
                Option(Localization.Tr("Системная", "System"), theme == UiTheme.System, () => ReaderSession.SetUiTheme(UiTheme.System)))));

        page.Children.Add(Card(Localization.Tr("Язык", "Language"),
            Row(
                Option("Русский", ru, () => ReaderSession.SetLanguage("ru")),
                Option("English", !ru, () => ReaderSession.SetLanguage("en"))),
            Muted(Localization.Tr("По умолчанию язык берётся из системной локали.",
                "By default the language follows the system locale."))));

        page.Children.Add(Card(Localization.Tr("Размер текста", "Text size"),
            Row(
                StepButton("−", Localization.Tr("Меньше", "Smaller"),
                    () => ReaderSession.SetFontScale(ReaderSettings.StepFontScale(fontScale, -FontStep))),
                new Text(fontScale.ToString("0.0#", CultureInfo.InvariantCulture) + "×")
                {
                    Class = "sb-row-title",
                    Style = "flex:0 0 auto;min-width:56px;text-align:center;font-size:15px;",
                },
                StepButton("+", Localization.Tr("Больше", "Larger"),
                    () => ReaderSession.SetFontScale(ReaderSettings.StepFontScale(fontScale, FontStep)))),
            new Text(Localization.Tr("И сказал Бог: да будет свет.", "And God said, Let there be light."))
            {
                Style = "font-size:" + Pixels(19 * Math.Clamp(fontScale, ReaderSettings.MinFontScale, ReaderSettings.MaxFontScale))
                    + ";line-height:1.5;color:var(--sb-text);",
            },
            Muted(Localization.Tr("От 0,5 до 3,0 — тот же масштаб, что у текста на экране чтения.",
                "0.5 to 3.0 — the same scale the verse text on the reading screen uses."))));

        var fontRow = new Div
        {
            Class = "row",
            Style = "flex-wrap:wrap;flex-direction:row;align-items:center;",
        };
        foreach (string family in ReaderSettings.ReadingFonts)
        {
            string picked = family;
            // The family carries its own name: it is what the reader sees in the font,
            // not the file name the build embeds.
            fontRow.Children.Add(Option(family,
                string.Equals(readingFont, family, StringComparison.Ordinal),
                () => ReaderSession.SetReadingFont(picked)));
        }
        page.Children.Add(Card(Localization.Tr("Шрифт чтения", "Reading font"),
            fontRow,
            new Text(Localization.Tr("И сказал Бог: да будет свет.", "And God said, Let there be light."))
            {
                Style = "font-family:\"" + readingFont + "\",serif;font-size:"
                    + Pixels(19 * Math.Clamp(fontScale, ReaderSettings.MinFontScale, ReaderSettings.MaxFontScale))
                    + ";line-height:1.5;color:var(--sb-text);",
            },
            Muted(Localization.Tr("Шрифт текста стихов. Интерфейс и подстрочник остаются на Literata.",
                "The font of the verse text. The interface and the interlinear stay on Literata."))));

        page.Children.Add(Card(Localization.Tr("Режим чтения", "Reading mode"),
            Row(
                Option(Localization.Tr("Чтение", "Reading"), mode == ReaderMode.Reading,
                    () => ReaderSession.SetReaderMode(ReaderMode.Reading)),
                Option(Localization.Tr("Изучение", "Study"), mode == ReaderMode.Study,
                    () => ReaderSession.SetReaderMode(ReaderMode.Study))),
            Muted(Localization.Tr("Изучение открывает панель стиха со сносками и параллелями.",
                "Study opens the verse panel with footnotes and parallels."))));

        page.Children.Add(Card(Localization.Tr("Слои", "Layers"),
            Row(
                Option(Localization.Tr("Перекрёстные ссылки", "Cross-references"), layers.Xrefs,
                    () => ReaderSession.SetLayers(layers with { Xrefs = !layers.Xrefs })),
                Option(Localization.Tr("Параллели", "Parallels"), layers.Compare,
                    () => ReaderSession.SetLayers(layers with { Compare = !layers.Compare }))),
            Row(
                Option(Localization.Tr("Примечания", "Footnotes"), layers.Footnotes,
                    () => ReaderSession.SetLayers(layers with { Footnotes = !layers.Footnotes })),
                Option(Localization.Tr("Стронг", "Strong's"), layers.Strongs,
                    () => ReaderSession.SetLayers(layers with { Strongs = !layers.Strongs }))),
            Muted(Localization.Tr("Слои включаются в панели изучения и в сборке главы.",
                "Layers feed the Study panel and the chapter batch."))));

        page.Children.Add(Card(Localization.Tr("Модуль ссылок", "Cross-reference module"),
            ModulePicker(services.Catalog, services.Catalog.Modules, xref, string.Empty,
                Localization.Tr("Авто", "Auto"), ReaderSession.SetXrefModule),
            Muted(DescribeXref(services.Catalog, xref))));

        page.Children.Add(Card(Localization.Tr("Модуль интерлинеара", "Interlinear module"),
            ModulePicker(services.Catalog, services.TokenisedModules, interlinear, string.Empty,
                Localization.Tr("Авто", "Auto"), ReaderSession.SetInterlinearModule),
            Muted(DescribeInterlinear(services, interlinear))));

        bool interlinearAvailable = services.InterlinearModuleId is not null;
        bool interlinearOn = interlinearAvailable && ReadingInterlinear.Enabled.Value;
        page.Children.Add(Card(Localization.Tr("Подстрочник", "Interlinear"),
            Row(
                Option(Localization.Tr("Включён", "On"), interlinearOn,
                    () => ReaderSession.SetInterlinear(true)),
                Option(Localization.Tr("Выключен", "Off"), !interlinearOn,
                    () => ReaderSession.SetInterlinear(false))),
            Muted(interlinearAvailable
                ? Localization.Tr("Подстрочник под текстом стихов в режиме чтения; выбор сохраняется.",
                    "The interlinear under the verse text in Reading mode; the choice is stored.")
                : Localization.Tr("Подходящего модуля с разметкой слов нет.",
                    "No module carrying tokens and alignment is installed."))));

        page.Children.Add(Card(Localization.Tr("Параллельный модуль", "Parallel module"),
            ModulePicker(services.Catalog, StudyModules.ParallelCandidates(services.Catalog, services.ReadingModuleId),
                compare, string.Empty, Localization.Tr("Авто", "Auto"), ReaderSession.SetParallelModule),
            Muted(DescribeParallel(services, compare))));

        page.Children.Add(Card(Localization.Tr("План чтения", "Reading plan"),
            PlanPicker(services, ru),
            Row(Option(Localization.Tr("Открыть план", "Open plan"), false,
                () => { _ = router.GoAsync(StudyBibleRoutes.PlanPath); })),
            Muted(Localization.Tr(
                "Выбор плана начинает отсчёт с сегодняшнего дня, дата старта и отметки дней — на экране плана; «Нет» сбрасывает план.",
                "Picking a plan starts the count today; the start date and the day marks live on the plan screen; None clears the plan."))));

        page.Children.Add(Card(Localization.Tr("Кэш модулей", "Module cache"),
            Row(
                StepButton("−", Localization.Tr("Меньше", "Smaller"),
                    () => ReaderSession.SetModuleCacheMb(ReaderSettings.ClampModuleCacheMb(cacheMb - CacheStepMb))),
                new Text(CacheLabel(cacheMb))
                {
                    Class = "sb-row-title",
                    Style = "flex:0 0 auto;min-width:96px;text-align:center;font-size:15px;",
                },
                StepButton("+", Localization.Tr("Больше", "Larger"),
                    () => ReaderSession.SetModuleCacheMb(ReaderSettings.ClampModuleCacheMb(cacheMb + CacheStepMb)))),
            Muted(Localization.Tr("Распакованные .sbz лежат в .sbcache; лишнее вытесняется до этого предела.",
                "Unpacked .sbz files live in .sbcache and are evicted down to this budget."))));

        // Read aloud (Stage 4 M5): the two settings the Flutter reader stores — the engine
        // (voiceEngine) and the speed multiplier (voiceRate) — in the canonical ui_settings
        // document under the oracle key names and ranges.
        string engine = services.Settings.VoiceEngine;
        double rate = services.Settings.VoiceRate;
        page.Children.Add(Card(Localization.Tr("Чтение вслух", "Read aloud"),
            Row(
                Option(Localization.Tr("Авто", "Auto"), engine == ReaderSettings.VoiceEngineAuto,
                    () => ReaderSession.SetTtsEngine(ReaderSettings.VoiceEngineAuto)),
                Option(Localization.Tr("Системный", "System"), engine == ReaderSettings.VoiceEngineSystem,
                    () => ReaderSession.SetTtsEngine(ReaderSettings.VoiceEngineSystem))),
            Row(
                StepButton("−", Localization.Tr("Медленнее", "Slower"),
                    () => ReaderSession.SetTtsRate(ReaderSettings.ClampVoiceRate(rate - TtsRateStep))),
                new Text("×" + rate.ToString("0.00", CultureInfo.InvariantCulture))
                {
                    Class = "sb-row-title",
                    Style = "flex:0 0 auto;min-width:72px;text-align:center;font-size:15px;",
                },
                StepButton("+", Localization.Tr("Быстрее", "Faster"),
                    () => ReaderSession.SetTtsRate(ReaderSettings.ClampVoiceRate(rate + TtsRateStep)))),
            Muted(Localization.Tr("Скорость от 0,6 до 1,6. Нейроголос и выбор системного голоса устройства пока не перенесены.",
                "Speed 0.6 to 1.6. The neural voice and the device voice picker are not ported yet."))));

        return page;
    }


    // Picker of the reading plans embedded in plans.json: the "none" entry first, then one
    // pill per plan with the title of the interface language.
    private static Node PlanPicker(AppServices services, bool ru)
    {
        string active = services.Settings.ActivePlan;
        var row = new Div
        {
            Class = "row",
            Style = "flex-wrap:wrap;flex-direction:row;align-items:center;",
            Children =
            {
                Option(Localization.Tr("Нет", "None"), active.Length == 0, () => ReaderSession.SetActivePlan(string.Empty)),
            },
        };
        foreach (var plan in services.ReadingPlans)
        {
            string id = plan.Id;
            string title = ru || plan.TitleEn.Length == 0 ? plan.Title : plan.TitleEn;
            row.Children.Add(Option(title, string.Equals(active, id, StringComparison.Ordinal), () => ReaderSession.SetActivePlan(id)));
        }
        return row;
    }

    private static string CacheLabel(int megabytes) =>
        Localization.Tr("МБ", "MB") + " " + megabytes.ToString(CultureInfo.InvariantCulture);

    private static string Pixels(double value) =>
        Math.Round(value).ToString(CultureInfo.InvariantCulture) + "px";

    private static Node Card(string title, params Node[] children)
    {
        var card = new Div { Class = "sb-card" };
        card.Children.Add(new Text(title) { Class = "sb-card-label" });
        foreach (var child in children)
        {
            card.Children.Add(child);
        }
        return card;
    }

    private static Node Row(params Node[] children)
    {
        var row = new Div { Class = "row", Style = "flex-wrap:wrap;flex-direction:row;align-items:center;" };
        foreach (var child in children)
        {
            row.Children.Add(child);
        }
        return row;
    }

    private static Node Muted(string text) => new Text(text) { Class = "sb-muted" };

    private static Node Option(string label, bool active, Action onClick) => new Div
    {
        Class = active ? "pill active" : "pill",
        Style = PillBase + (active ? PillActive : PillIdle),
        AriaLabel = label,
        Children = new NodeList
        {
            new Text(label) { Style = "font-size:13px;color:" + (active ? "var(--sb-accent-text)" : "var(--sb-text)") + ";" },
        },
        OnClick = _ => onClick(),
    };

    private static Node StepButton(string glyph, string label, Action onClick) => new Div
    {
        Class = "pill",
        Style = PillBase + PillIdle + "min-width:44px;min-height:44px;font-size:17px;font-weight:600;",
        AriaLabel = label,
        Children = new NodeList { new Text(glyph) { Style = "font-size:17px;color:var(--sb-text);" } },
        OnClick = _ => onClick(),
    };

    // Picker over a module list: the auto entry (empty id) first, then one pill per module.
    private static Node ModulePicker(ModuleCatalog catalog,
        System.Collections.Generic.IReadOnlyList<CatalogModule> modules,
        string active, string autoValue, string autoLabel, Action<string> pick)
    {
        var row = new Div
        {
            Class = "row",
            Style = "flex-wrap:wrap;flex-direction:row;align-items:center;",
            Children =
            {
                Option(autoLabel, string.Equals(active, autoValue, StringComparison.Ordinal),
                    () => pick(autoValue)),
            },
        };
        foreach (var module in modules)
        {
            string id = module.Id;
            // The pill reads the human module title (a11y: TalkBack spoke the raw ids);
            // the selection and the active state still key on the id.
            string label = ReaderShell.TranslationTitle(catalog, id);
            row.Children.Add(Option(label, string.Equals(active, id, StringComparison.Ordinal), () => pick(id)));
        }
        return row;
    }

    private static string DescribeXref(ModuleCatalog catalog, string configured)
    {
        string? resolved = StudyModules.XrefModuleId(catalog, configured);
        if (resolved is null)
        {
            return Localization.Tr("Модуль ссылок не установлен.", "No cross-reference module is installed.");
        }
        string title = ReaderShell.TranslationTitle(catalog, resolved);
        return configured.Length == 0
            ? Localization.Tr("Сейчас: ", "Now: ") + title + " (" + resolved + ", "
                + Localization.Tr("авто", "auto") + ")"
            : Localization.Tr("Сейчас: ", "Now: ") + title + " (" + resolved + ")";
    }

    private static string DescribeParallel(AppServices services, string configured)
    {
        string? resolved = StudyModules.ParallelModuleId(services.Catalog, services.ReadingModuleId, configured);
        if (resolved is null)
        {
            return Localization.Tr("Другой перевод для сравнения не установлен.",
                "No other translation is installed to compare with.");
        }
        string title = ReaderShell.TranslationTitle(services.Catalog, resolved);
        return (configured.Length == 0
                ? Localization.Tr("Сейчас: ", "Now: ") + title + " (" + resolved + ", "
                    + Localization.Tr("авто", "auto") + ")"
                : Localization.Tr("Сейчас: ", "Now: ") + title + " (" + resolved + ")")
            + ". " + Localization.Tr("Сравнивается в панели изучения.",
                "Compared against in the Study panel.");
    }

    private static string DescribeInterlinear(AppServices services, string configured)
    {
        // The resolution is per book: the id shown is the one the reader resolves for the
        // book of the current reading position, and the auto label says so — a mixed module
        // set picks different originals for different books (docs/OPEN-QUESTIONS.md 153).
        string book = services.Settings.Position?.Book ?? string.Empty;
        string? resolved = book.Length > 0
            ? services.InterlinearModuleIdFor(book)
            : services.InterlinearModuleId;
        if (resolved is null)
        {
            return Localization.Tr("Подходящего модуля с разметкой слов нет.",
                "No module carrying tokens and alignment is installed.");
        }
        string title = ReaderShell.TranslationTitle(services.Catalog, resolved);
        return (configured.Length == 0
                ? Localization.Tr("Сейчас: ", "Now: ") + title + " (" + resolved + ", "
                    + Localization.Tr("авто по книге", "auto per book") + ")"
                : Localization.Tr("Сейчас: ", "Now: ") + title + " (" + resolved + ")")
            + ". " + Localization.Tr("Показаны только модули с разметкой слов.",
                "Only modules with tokens and alignment are listed.");
    }
}
