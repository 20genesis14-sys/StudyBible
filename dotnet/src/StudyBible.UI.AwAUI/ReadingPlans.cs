using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StudyBible.UI.AwAUI;

/// <summary>One passage of a plan day: book <see cref="Book"/>, chapters <see cref="From"/>..<see cref="To"/> inclusive.</summary>
public sealed record PlanReading(string Book, int From, int To)
{
    public int Chapters => To - From + 1;
}

/// <summary>Reading plan: <see cref="Days"/> are the consecutive days of the schedule.</summary>
public sealed record ReadingPlan(string Id, string Title, string TitleEn, IReadOnlyList<IReadOnlyList<PlanReading>> Days)
{
    /// <summary>Chapters of the whole plan (oracle: plans.dart ReadingPlan.totalChapters).</summary>
    public int TotalChapters
    {
        get
        {
            int total = 0;
            foreach (var day in Days)
            {
                foreach (var reading in day)
                {
                    total += reading.Chapters;
                }
            }
            return total;
        }
    }
}

/// <summary>Verse-of-the-day schedule entry: only the reference; the text comes from the active translation.</summary>
public sealed record DailyVerse(string Book, int Chapter, int Verse, string Ref);

/// <summary>
/// Reading plans and the verse-of-the-day schedule (OQ 94, oracle: apps/studybible-flutter/lib/plans.dart).
/// The JSON documents are the Flutter app's own assets, embedded into this assembly so the
/// lookup never depends on the working directory; parsing is lenient — a broken or missing
/// document yields empty data, never an exception.
/// </summary>
public static class PlanLibrary
{
    private const string PlansResource = "StudyBible.UI.AwAUI.Data.plans.json";
    private const string DailyResource = "StudyBible.UI.AwAUI.Data.daily.json";

    private static IReadOnlyList<ReadingPlan>? _plans;
    private static IReadOnlyDictionary<string, DailyVerse>? _daily;

    /// <summary>Plans of the embedded plans.json, cached; empty when the document is missing or broken.</summary>
    public static IReadOnlyList<ReadingPlan> Plans => _plans ??= ParsePlans(ReadResource(PlansResource));

    /// <summary>Verse-of-the-day schedule of the embedded daily.json keyed by MM-DD, cached.</summary>
    public static IReadOnlyDictionary<string, DailyVerse> Daily =>
        _daily ??= ParseDaily(ReadResource(DailyResource));

    /// <summary>Schedule key of a date: MM-DD, as in daily.json.</summary>
    public static string DailyKey(DateOnly date) => date.ToString("MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Verse-of-the-day entry of a date, null when the schedule has none.</summary>
    public static DailyVerse? DailyFor(DateOnly date) =>
        Daily.TryGetValue(DailyKey(date), out var verse) ? verse : null;

    /// <summary>
    /// Day index of the plan for <paramref name="today"/> given the start date: the calendar
    /// difference in local dates, negative when the start is in the future or the string is
    /// not a strict yyyy-mm-dd date (-1 then). Strictness matters: a lenient parse normalizes
    /// overflowing dates (2026-13-45) and yields a false negative index, so the roundtrip is
    /// verified like the Flutter oracle does.
    /// </summary>
    public static int PlanTodayIndex(string? planStart, DateOnly today)
    {
        if (!IsValidPlanStartDate(planStart))
        {
            return -1;
        }
        var start = DateOnly.ParseExact(planStart!, "yyyy-MM-dd");
        return today.DayNumber - start.DayNumber;
    }

    /// <summary>Today index for the local date of now.</summary>
    public static int PlanTodayIndex(string? planStart) => PlanTodayIndex(planStart, DateOnly.FromDateTime(DateTime.Now));

    /// <summary>Strict yyyy-mm-dd check with a calendar roundtrip (2026-02-30 is not a date).</summary>
    public static bool IsValidPlanStartDate(string? value)
    {
        if (value is null || !Regex.IsMatch(value, @"^[0-9]{4}-[0-9]{2}-[0-9]{2}$"))
        {
            return false;
        }
        if (!DateOnly.TryParseExact(value, "yyyy-MM-dd", out var date))
        {
            return false;
        }
        return string.Equals(date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), value, StringComparison.Ordinal);
    }

    /// <summary>Pure parse of a plans.json document; empty on anything broken.</summary>
    public static IReadOnlyList<ReadingPlan> ParsePlans(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Array.Empty<ReadingPlan>();
        }
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("plans", out var plans) || plans.ValueKind != JsonValueKind.Array)
            {
                return Array.Empty<ReadingPlan>();
            }
            var result = new List<ReadingPlan>();
            foreach (var plan in plans.EnumerateArray())
            {
                var id = plan.GetProperty("id").GetString() ?? string.Empty;
                var title = plan.GetProperty("title").GetString() ?? string.Empty;
                var titleEn = plan.TryGetProperty("titleEn", out var en) && en.ValueKind == JsonValueKind.String
                    ? en.GetString() ?? title
                    : title;
                var days = new List<IReadOnlyList<PlanReading>>();
                foreach (var day in plan.GetProperty("days").EnumerateArray())
                {
                    var readings = new List<PlanReading>();
                    foreach (var r in day.EnumerateArray())
                    {
                        readings.Add(new PlanReading(
                            r.GetProperty("b").GetString() ?? string.Empty,
                            r.GetProperty("f").GetInt32(),
                            r.GetProperty("t").GetInt32()));
                    }
                    days.Add(readings);
                }
                result.Add(new ReadingPlan(id, title, titleEn, days));
            }
            return result;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return Array.Empty<ReadingPlan>();
        }
    }

    /// <summary>Pure parse of a daily.json document; empty on anything broken.</summary>
    public static IReadOnlyDictionary<string, DailyVerse> ParseDaily(string? json)
    {
        var result = new Dictionary<string, DailyVerse>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
        {
            return result;
        }
        try
        {
            using var document = JsonDocument.Parse(json);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                var value = property.Value;
                if (value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }
                result[property.Name] = new DailyVerse(
                    value.GetProperty("book").GetString() ?? string.Empty,
                    value.GetProperty("chapter").GetInt32(),
                    value.GetProperty("verse").GetInt32(),
                    value.GetProperty("ref").GetString() ?? string.Empty);
            }
            return result;
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return result;
        }
    }

    /// <summary>
    /// Start date a plan is created with: the requested strict yyyy-mm-dd date when it is a
    /// real calendar date, today's local date otherwise (the .NET plan screen lets the reader
    /// pick the day; the Flutter plan screen always starts today).
    /// </summary>
    public static string StartDateFor(string? requested, DateOnly today) =>
        IsValidPlanStartDate(requested)
            ? requested!.Trim()
            : today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static string? ReadResource(string logicalName)
    {
        try
        {
            using var stream = typeof(PlanLibrary).Assembly.GetManifestResourceStream(logicalName);
            if (stream is null)
            {
                return null;
            }
            using var reader = new StreamReader(stream, Encoding.UTF8, true);
            return reader.ReadToEnd();
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>Plan start date of a date as the canonical yyyy-mm-dd string.</summary>
    public static string DateText(DateOnly date) =>
        date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Start date of the plan as the "dd.MM.yyyy" text the plan screen shows for a start further
    /// out than tomorrow; null when the stored value is not a strict yyyy-mm-dd date.
    /// </summary>
    public static string? StartDateText(string? planStart)
    {
        if (!IsValidPlanStartDate(planStart))
        {
            return null;
        }
        var date = DateOnly.ParseExact(planStart!, "yyyy-MM-dd");
        return date.ToString("dd.MM.yyyy", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Plan start the settings keep after the reader applies <paramref name="requested"/>: a
    /// strict yyyy-mm-dd calendar date is taken, anything else keeps the stored one — the way
    /// ReaderSettings.Normalized never lets the document hold a date the day counter cannot parse.
    /// </summary>
    public static string PlanStartAfter(string? requested, string? stored)
    {
        string? trimmed = requested?.Trim();
        return IsValidPlanStartDate(trimmed) ? trimmed! : stored?.Trim() ?? string.Empty;
    }
}

/// <summary>
/// Day marks and progress of a reading plan (OQ 94 tails; oracle: plan_screen.dart `_dayDone`,
/// `_planReadChapters`, `_streak`). A chapter is read when the userdata.db holds the
/// highlight record the Flutter app writes for it (module "*", text "read", verse 0), so the
/// plan progress of both apps reads the same store. Chapter keys are "BOOK:chapter".
/// </summary>
public static class PlanProgress
    {
    /// <summary>Key of one chapter in the read set: "GEN:1".</summary>
    public static string ChapterKey(string book, int chapter) =>
        book + ":" + chapter.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Every chapter of the passage is marked read.</summary>
    public static bool ReadingDone(IReadOnlySet<string> read, PlanReading reading)
    {
        for (int chapter = reading.From; chapter <= reading.To; chapter++)
        {
            if (!read.Contains(ChapterKey(reading.Book, chapter)))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The day is done when every passage of it is read (oracle: _dayDone).</summary>
    public static bool DayDone(IReadOnlySet<string> read, IReadOnlyList<PlanReading> day)
    {
        foreach (var reading in day)
        {
            if (!ReadingDone(read, reading))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>Chapters of the plan already marked read (oracle: _planReadChapters).</summary>
    public static int ReadChapters(IReadOnlySet<string> read, ReadingPlan plan)
    {
        int count = 0;
        foreach (var day in plan.Days)
        {
            foreach (var reading in day)
            {
                for (int chapter = reading.From; chapter <= reading.To; chapter++)
                {
                    if (read.Contains(ChapterKey(reading.Book, chapter)))
                    {
                        count++;
                    }
                }
            }
        }
        return count;
    }

    /// <summary>
    /// Consecutive closed days ending today, or yesterday when today is still open
    /// (oracle: _streak). A day index outside the plan clamps to the last day.
    /// </summary>
    public static int Streak(IReadOnlySet<string> read, ReadingPlan plan, int todayIndex)
    {
        if (plan.Days.Count == 0)
        {
            return 0;
        }
        int index = todayIndex >= plan.Days.Count ? plan.Days.Count - 1 : todayIndex;
        if (index >= 0 && !DayDone(read, plan.Days[index]))
        {
            index--;
        }
        int streak = 0;
        while (index >= 0 && DayDone(read, plan.Days[index]))
        {
            streak++;
            index--;
        }
        return streak;
    }

    /// <summary>
    /// Indices of the muted upcoming-day rows: the plan days that fall into today+1..today+3, the
    /// oracle's `for (i = todayIdx + 1; i &lt; days.length &amp;&amp; i &lt;= todayIdx + 3; i++)` — with
    /// the index clamped at 0 so a future start never yields a negative one. So a start of today
    /// or tomorrow lists the next three days, a start in two days lists the days inside the window
    /// that exist ([0, 1]) and a start four or more days out lists nothing; the list holds only
    /// indices of `dayCount`, in order, all of them >= 0.
    /// </summary>
    public static IReadOnlyList<int> UpcomingDays(int todayIndex, int dayCount)
    {
        var days = new List<int>();
        for (int index = Math.Max(todayIndex + 1, 0); index < dayCount && index <= todayIndex + 3; index++)
        {
            days.Add(index);
        }
        return days;
    }

    /// <summary>
    /// Day number the head line shows: the oracle's `math.min(todayIdx + 1, days.length)` for a
    /// started plan (0 while it starts tomorrow), null for a start further out where the plan
    /// screen shows the start date instead of a day that has not begun.
    /// </summary>
    public static int? DayNumberShown(int todayIndex, int dayCount)
    {
        if (todayIndex < -1)
        {
            return null;
        }
        return Math.Min(todayIndex + 1, dayCount);
    }

    /// <summary>Chapter a passage opens on: the first unread one, else its last (oracle: _openReading).</summary>
    public static int OpenChapter(IReadOnlySet<string> read, PlanReading reading)
    {
        int chapter = reading.From;
        for (int c = reading.From; c <= reading.To; c++)
        {
            if (!read.Contains(ChapterKey(reading.Book, c)))
            {
                return c;
            }
            chapter = c;
        }
        return chapter;
    }
    }
