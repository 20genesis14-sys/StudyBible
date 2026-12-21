using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AwAUI.Controls;
using AwAUI.Router;
using AwAUI.UI;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Reading plan screen (OQ 94 tails; oracle: apps/studybible-flutter/lib/screens/plan_screen.dart):
// the active plan with its progress, the streak, the week strip and today's passages with the
// "mark day as read" action, or the plan picker when no plan is chosen. A day is done when every
// chapter of its passages carries the read record of userdata.db (module "*", text "read"), the
// same store the Flutter app writes from its reading screen and plan screen. The Flutter plan
// screen always starts a plan today; this shell adds the strict yyyy-mm-dd start date field with
// the "Today" button, so a plan can be started from an arbitrary day (the stored key is the same
// canonical planStart).
internal sealed class ReadingPlanScreen : Component
{
    private const string PillBase =
        "min-height:40px;padding:8px 14px;display:flex;align-items:center;justify-content:center;"
        + "font-size:13px;border-radius:8px;box-sizing:border-box;white-space:nowrap;cursor:pointer;";
    private const string PillIdle =
        "background:var(--sb-surface);border:1px solid var(--sb-border);color:var(--sb-text);";
    private const string PillActive =
        "background:var(--sb-accent);border:1px solid var(--sb-accent);color:var(--sb-accent-text);font-weight:600;";

    // Start dates the reader is typing: null until they touch the field of that view.
    private string? _pickDate;
    private string? _editDate;

    protected override Node Build()
    {
        Router router = this.UseRouter();
        // The screen rebuilds on every stored settings change (plan pick, plan start, day marks).
        _ = AppSettings.SettingsRevision.Value;
        bool ru = AppSettings.Language.Value == "ru";
        var services = ReaderSession.Services;
        var plan = services.ActivePlan();

        var page = new Div { Class = "sb-page" };
        string subtitle = plan is null
            ? Localization.Tr("Планы чтения", "Reading plans")
            : PlanTitle(plan, ru);
        page.Children.Add(ScreenChrome.Header(
            ScreenChrome.UpButton(router, StudyBibleRoutes.PlanName, AppSettings.Book.Value,
                AppSettings.Translation.Value, AppSettings.Chapter.Value, Localization.Tr("Назад", "Back")),
            Localization.Tr("План чтения", "Reading plan"),
            subtitle));

        if (ReaderSession.Failure is { } failure)
        {
            page.Children.Add(new Div
            {
                Class = "sb-card",
                Children = { new Text(failure) { Class = "sb-muted" } },
            });
            return page;
        }

        page.Children.Add(plan is null
            ? Picker(router, services, ru)
            : ActivePlan(router, services, plan, ru));
        return page;
    }

    // ---------- plan picker ----------

    private Node Picker(Router router, AppServices services, bool ru)
    {
        var column = new Div { Style = "display:flex;flex-direction:column;gap:12px;" };
        column.Children.Add(StartDateCard(services, ru));
        var plans = services.ReadingPlans;
        foreach (var plan in plans)
        {
            string id = plan.Id;
            var card = new Div { Class = "sb-card" };
            card.Children.Add(new Text(PlanTitle(plan, ru)) { Class = "sb-row-title" });
            card.Children.Add(new Text(
                Localization.Tr(
                    plan.Days.Count.ToString(CultureInfo.InvariantCulture) + " дн. · "
                        + plan.TotalChapters.ToString(CultureInfo.InvariantCulture) + " гл.",
                    plan.Days.Count.ToString(CultureInfo.InvariantCulture) + " days · "
                        + plan.TotalChapters.ToString(CultureInfo.InvariantCulture) + " ch."))
            { Class = "sb-muted" });
            card.Children.Add(new Div
            {
                Style = "display:flex;flex-direction:row;justify-content:flex-end;",
                Children = { StartButton(Localization.Tr("Начать", "Start"), () => ReaderSession.SetActivePlan(id, PickDate())) },
            });
            column.Children.Add(card);
        }
        if (plans.Count == 0)
        {
            column.Children.Add(new Text(Localization.Tr("Загрузка планов…", "Loading plans…")) { Class = "sb-muted" });
        }
        return column;
    }

    // Date the plan starts on: the typed yyyy-mm-dd text, else the stored planStart when valid,
    // else today. A broken typed date reaches ReaderSession.SetActivePlan untouched and starts the
    // plan today, like the Flutter picker does.
    private string PickDate()
    {
        if (_pickDate is not null)
        {
            return _pickDate;
        }
        string stored = ReaderSession.Services.Settings.PlanStart;
        return PlanLibrary.IsValidPlanStartDate(stored)
            ? stored
            : PlanLibrary.DateText(DateOnly.FromDateTime(DateTime.Now));
    }

    private Node StartDateCard(AppServices services, bool ru)
    {
        string today = PlanLibrary.DateText(DateOnly.FromDateTime(DateTime.Now));
        var card = new Div { Class = "sb-card" };
        card.Children.Add(new Text(Localization.Tr("Дата старта", "Start date")) { Class = "sb-card-label" });
        card.Children.Add(new Div
        {
            Style = "display:flex;flex-direction:row;align-items:center;gap:8px;flex-wrap:wrap;",
            Children =
            {
                new TextBox
                {
                    Text = PickDate(),
                    Watermark = "yyyy-mm-dd",
                    AriaLabel = Localization.Tr("Дата старта", "Start date"),
                    Style = "min-width:180px;",
                    TextChanged = value => _pickDate = value ?? string.Empty,
                },
                new Div
                {
                    Class = "pill",
                    Style = PillBase + PillIdle,
                    AriaLabel = Localization.Tr("Сегодня", "Today"),
                    Children = new NodeList
                    {
                        new Text(Localization.Tr("Сегодня", "Today")) { Style = "font-size:13px;color:var(--sb-text);" },
                    },
                    OnClick = _ =>
                    {
                        _pickDate = today;
                        ReaderSession.TouchUi();
                    },
                },
            },
        });
        card.Children.Add(new Text(Localization.Tr(
            "Строгий формат yyyy-mm-dd; неверная дата начинает план с сегодняшнего дня.",
            "Strict yyyy-mm-dd; a wrong date starts the plan today.")) { Class = "sb-muted" });
        return card;
    }

    // ---------- active plan ----------

    private Node ActivePlan(Router router, AppServices services, ReadingPlan plan, bool ru)
    {
        var read = services.ReadChapters();
        int todayIndex = PlanLibrary.PlanTodayIndex(services.Settings.PlanStart);
        int readChapters = PlanProgress.ReadChapters(read, plan);
        int totalChapters = plan.TotalChapters;
        double pct = totalChapters == 0 ? 0.0 : (double)readChapters / totalChapters;
        bool finished = todayIndex >= plan.Days.Count;
        int streak = PlanProgress.Streak(read, plan, todayIndex);

        var column = new Div { Style = "display:flex;flex-direction:column;gap:12px;" };
        var card = new Div { Class = "sb-card" };
        var head = new Div
        {
            Style = "display:flex;flex-direction:row;align-items:center;gap:14px;",
        };
        head.Children.Add(new Text(((int)Math.Round(pct * 100)).ToString(CultureInfo.InvariantCulture) + "%")
        {
            Style = "font-size:15px;font-weight:700;color:var(--sb-accent);min-width:44px;",
        });
        var lines = new Div { Style = "flex:1;display:flex;flex-direction:column;gap:2px;min-width:0;" };
        lines.Children.Add(new Text(PlanTitle(plan, ru)) { Class = "sb-row-title" });
        lines.Children.Add(new Text(
            PlanHeadLine(plan, services.Settings.PlanStart, todayIndex, finished, readChapters, totalChapters))
        { Class = "sb-muted" });
        if (streak > 0)
        {
            lines.Children.Add(new Text(Localization.Tr(
                "Серия: " + streak.ToString(CultureInfo.InvariantCulture) + " дн. 🔥",
                "Streak: " + streak.ToString(CultureInfo.InvariantCulture) + " days 🔥"))
            {
                Style = "font-size:13px;font-weight:600;color:var(--sb-accent);",
            });
        }
        head.Children.Add(lines);
        head.Children.Add(new Div
        {
            Class = "pill",
            Style = PillBase + PillIdle,
            AriaLabel = Localization.Tr("Завершить план", "Stop plan"),
            Children = new NodeList { new Text("×") { Style = "font-size:16px;color:var(--sb-muted);" } },
            OnClick = _ => ReaderSession.SetActivePlan(string.Empty),
        });
        card.Children.Add(head);
        card.Children.Add(ProgressBar(pct, "8px"));
        card.Children.Add(WeekStrip(plan, todayIndex, read, ru));
        column.Children.Add(card);

        if (!finished && todayIndex >= 0)
        {
            column.Children.Add(TodayCard(router, services, plan, todayIndex, read));
        }
        if (todayIndex == -1)
        {
            column.Children.Add(new Text(Localization.Tr("План начнётся завтра.", "The plan starts tomorrow."))
            { Class = "sb-muted" });
        }
        foreach (int index in PlanProgress.UpcomingDays(todayIndex, plan.Days.Count))
        {
            column.Children.Add(DayRow(services, plan, index));
        }
        column.Children.Add(EditDateCard(services));
        column.Children.Add(new Div
        {
            Style = "display:flex;flex-direction:row;",
            Children =
            {
                new Div
                {
                    Class = "pill",
                    Style = PillBase + PillIdle,
                    AriaLabel = Localization.Tr("Сменить план", "Change plan"),
                    Children = new NodeList
                    {
                        new Text(Localization.Tr("Сменить план", "Change plan"))
                        { Style = "font-size:13px;color:var(--sb-text);" },
                    },
                    OnClick = _ => ReaderSession.SetActivePlan(string.Empty),
                },
            },
        });
        return column;
    }

    // Head line of the plan card: the oracle's "День N из M · R/T гл." (day 0 while the plan starts
    // tomorrow, the oracle's own wording for that), "План завершён 🎉" past the last day, and for a
    // start further out than tomorrow the start date line — a .NET case the Flutter screen cannot
    // reach, where a day number would be negative or a day that has not begun.
    private static string PlanHeadLine(ReadingPlan plan, string planStart, int todayIndex, bool finished,
        int readChapters, int totalChapters)
    {
        if (finished)
        {
            return Localization.Tr("План завершён 🎉", "Plan completed 🎉");
        }
        if (PlanProgress.DayNumberShown(todayIndex, plan.Days.Count) is not { } day)
        {
            string date = PlanLibrary.StartDateText(planStart) ?? string.Empty;
            return Localization.Tr("План начнётся ", "The plan starts on ") + date;
        }
        return Localization.Tr(
            "День " + day.ToString(CultureInfo.InvariantCulture)
                + " из " + plan.Days.Count.ToString(CultureInfo.InvariantCulture) + " · "
                + readChapters.ToString(CultureInfo.InvariantCulture) + "/"
                + totalChapters.ToString(CultureInfo.InvariantCulture) + " гл.",
            "Day " + day.ToString(CultureInfo.InvariantCulture)
                + " of " + plan.Days.Count.ToString(CultureInfo.InvariantCulture) + " · "
                + readChapters.ToString(CultureInfo.InvariantCulture) + "/"
                + totalChapters.ToString(CultureInfo.InvariantCulture) + " ch.");
    }

    // Start date of the running plan: the same strict field and Today button as the picker, so a
    // plan can be moved to another day after it has started (the Flutter screen offers no such
    // control; the stored key is its own planStart).
    private Node EditDateCard(AppServices services)
    {
        string today = PlanLibrary.DateText(DateOnly.FromDateTime(DateTime.Now));
        string stored = services.Settings.PlanStart;
        string text = _editDate ?? (PlanLibrary.IsValidPlanStartDate(stored) ? stored : today);
        var card = new Div { Class = "sb-card" };
        card.Children.Add(new Text(Localization.Tr("Дата старта", "Start date")) { Class = "sb-card-label" });
        card.Children.Add(new Div
        {
            Style = "display:flex;flex-direction:row;align-items:center;gap:8px;flex-wrap:wrap;",
            Children =
            {
                new TextBox
                {
                    Text = text,
                    Watermark = "yyyy-mm-dd",
                    AriaLabel = Localization.Tr("Дата старта", "Start date"),
                    Style = "min-width:180px;",
                    TextChanged = value => _editDate = value ?? string.Empty,
                },
                new Div
                {
                    Class = "pill",
                    Style = PillBase + PillIdle,
                    AriaLabel = Localization.Tr("Сегодня", "Today"),
                    Children = new NodeList
                    {
                        new Text(Localization.Tr("Сегодня", "Today")) { Style = "font-size:13px;color:var(--sb-text);" },
                    },
                    OnClick = _ =>
                    {
                        _editDate = today;
                        ReaderSession.TouchUi();
                    },
                },
                new Div
                {
                    Class = "pill active",
                    Style = PillBase + PillActive,
                    AriaLabel = Localization.Tr("Применить", "Apply"),
                    Children = new NodeList
                    {
                        new Text(Localization.Tr("Применить", "Apply")) { Style = "font-size:13px;color:var(--sb-accent-text);" },
                    },
                    OnClick = _ =>
                    {
                        ReaderSession.SetPlanStart(_editDate ?? string.Empty);
                        _editDate = null;
                    },
                },
            },
        });
        card.Children.Add(new Text(Localization.Tr(
            "Строгий формат yyyy-mm-dd; неверная дата оставляет прежнюю дату старта.",
            "Strict yyyy-mm-dd; a wrong date keeps the stored start date.")) { Class = "sb-muted" });
        return card;
    }

    private static Node ProgressBar(double fraction, string height) => new Div
    {
        Style = "height:" + height + ";border-radius:4px;background:var(--sb-border);overflow:hidden;",
        Children =
        {
            new Div
            {
                Style = "height:" + height + ";border-radius:4px;background:var(--sb-accent);width:"
                    + (Math.Clamp(fraction, 0.0, 1.0) * 100).ToString("0.##", CultureInfo.InvariantCulture) + "%;",
            },
        },
    };

    // Week strip of the oracle: seven day dots (Monday to Sunday) of the calendar week, a filled
    // dot for a done plan day, an accent outline on today.
    private static Node WeekStrip(ReadingPlan plan, int todayIndex, IReadOnlySet<string> read, bool ru)
    {
        var now = DateTime.Now;
        string[] labels = ru
            ? new[] { "Пн", "Вт", "Ср", "Чт", "Пт", "Сб", "Вс" }
            : new[] { "Mo", "Tu", "We", "Th", "Fr", "Sa", "Su" };
        int weekday = now.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)now.DayOfWeek;
        var row = new Div { Style = "display:flex;flex-direction:row;gap:4px;" };
        for (int i = 0; i < 7; i++)
        {
            int dayIndex = todayIndex + (i - (weekday - 1));
            bool isToday = i == weekday - 1;
            bool done = dayIndex >= 0 && dayIndex < plan.Days.Count
                && PlanProgress.DayDone(read, plan.Days[dayIndex]);
            string dot = "width:22px;height:22px;border-radius:50%;box-sizing:border-box;"
                + "display:flex;align-items:center;justify-content:center;font-size:11px;"
                + (done
                    ? "background:var(--sb-accent);color:var(--sb-accent-text);border:1px solid var(--sb-accent);"
                    : "border:" + (isToday ? "2px" : "1px") + " solid "
                        + (isToday ? "var(--sb-accent);" : "var(--sb-border);"));
            row.Children.Add(new Div
            {
                Style = "flex:1;display:flex;flex-direction:column;align-items:center;gap:4px;",
                Children =
                {
                    new Text(labels[i]) { Style = "font-size:11px;color:var(--sb-muted);" },
                    new Div
                    {
                        Style = dot,
                        Children = done ? new NodeList { new Text("✓") } : new NodeList(),
                    },
                },
            });
        }
        return row;
    }

    private static Node TodayCard(Router router, AppServices services, ReadingPlan plan, int dayIndex,
        IReadOnlySet<string> read)
    {
        var day = plan.Days[dayIndex];
        var card = new Div { Class = "sb-card", Style = "border-color:var(--sb-accent);" };
        card.Children.Add(new Text(Localization.Tr("Сегодня", "Today"))
        {
            Style = "font-size:15px;font-weight:700;color:var(--sb-accent);",
        });
        foreach (var reading in day)
        {
            card.Children.Add(ReadingRow(router, services, reading, read));
        }
        if (!PlanProgress.DayDone(read, day))
        {
            string label = Localization.Tr("Отметить день прочитанным", "Mark day as read");
            card.Children.Add(new Div
            {
                Style = "display:flex;flex-direction:row;justify-content:flex-end;",
                Children =
                {
                    new Div
                    {
                        Class = "pill",
                        Style = PillBase + PillIdle,
                        AriaLabel = label,
                        Children = new NodeList
                        {
                            new Text(label) { Style = "font-size:13px;color:var(--sb-text);" },
                        },
                        OnClick = _ => ReaderSession.MarkDayRead(day),
                    },
                },
            });
        }
        return card;
    }

    private static Node ReadingRow(Router router, AppServices services, PlanReading reading,
        IReadOnlySet<string> read)
    {
        bool done = PlanProgress.ReadingDone(read, reading);
        var module = services.Catalog.Find(services.ReadingModuleId);
        var row = new Div
        {
            Style = "display:flex;flex-direction:row;align-items:center;gap:10px;padding:6px 2px;cursor:pointer;",
        };
        row.Children.Add(new Text(done ? "✓" : "○")
        {
            Style = "font-size:15px;color:" + (done ? "var(--sb-accent);" : "var(--sb-muted);"),
        });
        row.Children.Add(new Text(ReadingTitle(module, reading))
        {
            Style = "flex:1;font-size:15px;font-weight:600;color:"
                + (done ? "var(--sb-muted);text-decoration:line-through;" : "var(--sb-text);"),
        });
        row.Children.Add(new Text("›") { Style = "font-size:15px;color:var(--sb-muted);" });
        row.OnClick = ev =>
        {
            var opened = ReaderSession.OpenChapter(reading.Book, PlanProgress.OpenChapter(read, reading));
            string moduleId = services.ReadingModuleId ?? string.Empty;
            _ = router.GoAsync(StudyBibleRoutes.Reading(moduleId, opened.Book, opened.Chapter));
        };
        return row;
    }

    private static Node DayRow(AppServices services, ReadingPlan plan, int index)
    {
        var module = services.Catalog.Find(services.ReadingModuleId);
        var titles = new StringBuilder();
        foreach (var reading in plan.Days[index])
        {
            if (titles.Length > 0)
            {
                titles.Append(" · ");
            }
            titles.Append(ReadingTitle(module, reading));
        }
        return new Div
        {
            Style = "display:flex;flex-direction:row;align-items:center;gap:8px;",
            Children =
            {
                new Text(Localization.Tr("День ", "Day ")
                    + (index + 1).ToString(CultureInfo.InvariantCulture))
                { Style = "font-size:12px;color:var(--sb-muted);min-width:64px;" },
                new Text(titles.ToString()) { Style = "flex:1;font-size:13px;color:var(--sb-muted);" },
            },
        };
    }

    // Oracle: "Быт 1–3" / "Пс 22" — bookShort() of the interface language plus the chapters.
    private static string ReadingTitle(CatalogModule? module, PlanReading reading) =>
        BookShort.Of(module, reading.Book, ReaderSession.Profile) + " "
        + (reading.From == reading.To
            ? reading.From.ToString(CultureInfo.InvariantCulture)
            : reading.From.ToString(CultureInfo.InvariantCulture) + "–"
                + reading.To.ToString(CultureInfo.InvariantCulture));

    private static string PlanTitle(ReadingPlan plan, bool ru) =>
        ru || plan.TitleEn.Length == 0 ? plan.Title : plan.TitleEn;

    private static Node StartButton(string label, Action onClick) => new Div
    {
        Class = "pill active",
        Style = PillBase + PillActive,
        AriaLabel = label,
        Children = new NodeList
        {
            new Text(label) { Style = "font-size:13px;color:var(--sb-accent-text);" },
        },
        OnClick = _ => onClick(),
    };
}
