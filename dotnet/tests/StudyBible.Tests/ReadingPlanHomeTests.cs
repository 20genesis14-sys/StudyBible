using System;
using System.IO;
using System.Linq;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// OQ 94 home cards data layer: strict planTodayIndex dates, the MM-DD daily lookup of the
/// embedded schedule, recency-ordered reading history over a real userdata.db, activePlan /
/// planStart in the canonical ui_settings document and the empty-data paths the cards take.
/// </summary>
public class ReadingPlanHomeTests
{
    private static string NewUserDataPath()
    {
        var dir = Path.Combine(AwAuiTestData.NewTempDir(), "sbplan-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return Path.Combine(dir, "userdata.db");
    }

    // ---------- planTodayIndex ----------

    [Fact]
    public void PlanTodayIndex_start_today_is_day_zero()
    {
        var today = new DateOnly(2026, 3, 15);
        Assert.Equal(0, PlanLibrary.PlanTodayIndex("2026-03-15", today));
    }

    [Fact]
    public void PlanTodayIndex_counts_calendar_days()
    {
        var today = new DateOnly(2026, 3, 15);
        Assert.Equal(13, PlanLibrary.PlanTodayIndex("2026-03-02", today));
        Assert.Equal(1, PlanLibrary.PlanTodayIndex("2026-03-14", today));
        // Across a month boundary and a leap-year boundary.
        Assert.Equal(31, PlanLibrary.PlanTodayIndex("2026-02-12", today));
        Assert.Equal(366, PlanLibrary.PlanTodayIndex("2024-02-15", new DateOnly(2025, 2, 15)));
    }

    [Fact]
    public void PlanTodayIndex_future_start_is_negative()
    {
        var today = new DateOnly(2026, 3, 15);
        Assert.Equal(-2, PlanLibrary.PlanTodayIndex("2026-03-17", today));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("15.03.2026")]
    [InlineData("2026/03/15")]
    [InlineData("2026-3-15")]
    [InlineData("2026-13-45")] // overflowed fields: a lenient parse would normalize into 2027
    [InlineData("2026-02-30")] // a nonexistent date: the roundtrip does not hold
    [InlineData("abcd-ef-gh")]
    [InlineData("2026-03-15T00:00:00")]
    public void PlanTodayIndex_broken_or_loose_dates_are_rejected(string? planStart)
    {
        Assert.Equal(-1, PlanLibrary.PlanTodayIndex(planStart, new DateOnly(2026, 3, 15)));
    }

    [Fact]
    public void PlanTodayIndex_uses_the_local_date_of_now()
    {
        // The no-today overload reads the local clock: starting today must yield day zero
        // regardless of the time of day (a UTC date could be off by one around midnight).
        var today = DateOnly.FromDateTime(DateTime.Now).ToString("yyyy-MM-dd");
        Assert.Equal(0, PlanLibrary.PlanTodayIndex(today));
    }

    // ---------- plans.json / daily.json parsing ----------

    [Fact]
    public void Embedded_plans_carry_the_two_flutter_plans()
    {
        var plans = PlanLibrary.Plans;
        Assert.True(plans.Count >= 2);
        var chrono = plans.FirstOrDefault(p => p.Id == "chronological");
        var gospels = plans.FirstOrDefault(p => p.Id == "gospels");
        Assert.NotNull(chrono);
        Assert.NotNull(gospels);
        Assert.Equal(366, chrono!.Days.Count);
        Assert.Equal(30, gospels!.Days.Count);
        Assert.True(chrono.Days[0].Count > 0);
        Assert.True(chrono.Title.Length > 0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"plans\": 42}")]
    public void ParsePlans_broken_documents_yield_empty(string? json)
    {
        Assert.Empty(PlanLibrary.ParsePlans(json));
    }

    [Fact]
    public void Daily_lookup_by_MM_DD_key()
    {
        var entry = PlanLibrary.DailyFor(new DateOnly(2026, 1, 1));
        Assert.NotNull(entry);
        Assert.Equal("1CO", entry!.Book);
        Assert.Equal(14, entry.Chapter);
        Assert.Equal(20, entry.Verse);
        Assert.False(string.IsNullOrEmpty(entry.Ref));
        // Key padding: month and day are two digits.
        Assert.Equal("01-01", PlanLibrary.DailyKey(new DateOnly(2026, 1, 1)));
        Assert.Equal("12-31", PlanLibrary.DailyKey(new DateOnly(2026, 12, 31)));
    }

    [Fact]
    public void ParseDaily_broken_documents_yield_empty()
    {
        Assert.Empty(PlanLibrary.ParseDaily(null));
        Assert.Empty(PlanLibrary.ParseDaily(""));
        Assert.Empty(PlanLibrary.ParseDaily("not json"));
    }


    [Theory]
    // GetInt32 throws FormatException (not JsonException) on fractional and out-of-range
    // numbers: leniency must still yield the empty library instead of crashing the screens.
    [InlineData("{\"plans\":[{\"id\":\"x\",\"title\":\"x\",\"days\":[[{\"b\":\"GEN\",\"f\":1.5,\"t\":3}]]}]}")]
    [InlineData("{\"plans\":[{\"id\":\"x\",\"title\":\"x\",\"days\":[[{\"b\":\"GEN\",\"f\":1,\"t\":3000000000}]]}]}")]
    [InlineData("{\"plans\":[{\"id\":\"x\",\"title\":\"x\",\"days\":[[{\"b\":\"GEN\",\"f\":-4000000000,\"t\":3}]]}]}")]
    public void ParsePlans_fractional_or_overflowing_numbers_yield_empty(string json)
    {
        Assert.Empty(PlanLibrary.ParsePlans(json));
    }

    [Theory]
    [InlineData("{\"01-01\":{\"book\":\"1CO\",\"chapter\":14.5,\"verse\":20,\"ref\":\"x\"}}")]
    [InlineData("{\"01-01\":{\"book\":\"1CO\",\"chapter\":14,\"verse\":3000000000,\"ref\":\"x\"}}")]
    public void ParseDaily_fractional_or_overflowing_numbers_yield_empty(string json)
    {
        Assert.Empty(PlanLibrary.ParseDaily(json));
    }

    [Fact]
    public void Daily_keys_and_date_roundtrip_are_culture_invariant()
    {
        // The MM-DD key and the planStart roundtrip pin ASCII digits and hyphen ordering of
        // the invariant culture, so an ICU culture with non-ASCII digits cannot break them.
        Assert.Equal("03-09", PlanLibrary.DailyKey(new DateOnly(2026, 3, 9)));
        Assert.True(PlanLibrary.IsValidPlanStartDate("2026-03-09"));
        Assert.False(PlanLibrary.IsValidPlanStartDate("٢٠٢٦-٠٣-٠٩")); // ar-SA digits are not a date here
    }

    // ---------- reading history ----------

    private static void AddHist(UserData userData, string book, ushort chapter, string text, long created)
    {
        userData.AddFrag(UserKind.History, "russyn", BookCode.Create(book), chapter, 1, text, "", "", new UserBind(), created);
    }

    [Fact]
    public void ReadingHistory_empty_database_yields_nothing()
    {
        var path = NewUserDataPath();
        using var services = AppServices.Create(dataDirectory: Path.GetDirectoryName(path), userDataPath: path);
        Assert.Empty(services.ReadingHistory(6));
    }

    [Fact]
    public void ReadingHistory_newest_first_and_chapter_entries_only()
    {
        var path = NewUserDataPath();
        using (var userData = UserData.Open(path))
        {
            AddHist(userData, "GEN", 1, "hist", 1000);
            AddHist(userData, "EXO", 20, "hist", 3000);
            AddHist(userData, "PSA", 23, "hist", 2000);
            AddHist(userData, "JHN", 3, "dict", 9000); // dictionary/search entries are not chapter chips
        }
        using var services = AppServices.Create(dataDirectory: Path.GetDirectoryName(path), userDataPath: path);
        var entries = services.ReadingHistory(6);
        Assert.Equal(3, entries.Count);
        Assert.Equal("EXO", entries[0].Book);
        Assert.Equal("PSA", entries[1].Book);
        Assert.Equal("GEN", entries[2].Book);
        Assert.Equal((ushort)20, entries[0].Chapter);
    }

    [Fact]
    public void ReadingHistory_truncates_to_the_requested_count()
    {
        var path = NewUserDataPath();
        using (var userData = UserData.Open(path))
        {
            for (ushort i = 1; i <= 8; i++)
            {
                AddHist(userData, "GEN", i, "hist", i * 1000);
            }
        }
        using var services = AppServices.Create(dataDirectory: Path.GetDirectoryName(path), userDataPath: path);
        var entries = services.ReadingHistory(6);
        Assert.Equal(6, entries.Count);
        Assert.Equal((ushort)8, entries[0].Chapter);
    }

    // ---------- activePlan / planStart in the canonical document ----------

    [Fact]
    public void Plan_fields_default_to_empty()
    {
        var settings = ReaderSettingsStore.Parse(null);
        Assert.Equal(string.Empty, settings.ActivePlan);
        Assert.Equal(string.Empty, settings.PlanStart);
    }

    [Fact]
    public void Plan_fields_round_trip_in_canonical_order()
    {
        var settings = ReaderSettings.Default with { ActivePlan = "chronological", PlanStart = "2026-03-15" };
        string json = ReaderSettingsStore.Serialize(settings);
        int uiLang = json.IndexOf("\"uiLang\"", StringComparison.Ordinal);
        int activePlan = json.IndexOf("\"activePlan\"", StringComparison.Ordinal);
        int planStart = json.IndexOf("\"planStart\"", StringComparison.Ordinal);
        Assert.True(uiLang >= 0 && activePlan > uiLang && planStart > activePlan);
        var parsed = ReaderSettingsStore.Parse(json);
        Assert.Equal("chronological", parsed.ActivePlan);
        Assert.Equal("2026-03-15", parsed.PlanStart);
    }

    [Fact]
    public void Broken_planStart_normalizes_to_empty()
    {
        var parsed = ReaderSettingsStore.Parse("{\"activePlan\":\"gospels\",\"planStart\":\"2026-13-45\"}");
        Assert.Equal("gospels", parsed.ActivePlan);
        Assert.Equal(string.Empty, parsed.PlanStart);
    }

    [Fact]
    public void Unknown_keys_survive_alongside_plan_fields()
    {
        var path = NewUserDataPath();
        using var userData = UserData.Open(path);
        var store = new ReaderSettingsStore(userData);
        userData.MetaSet(ReaderSettings.MetaKey, "{\"futureKey\":42,\"activePlan\":\"gospels\"}");
        store.Save(store.Load());
        string stored = userData.MetaGet(ReaderSettings.MetaKey)!;
        Assert.Contains("\"futureKey\":42", stored);
        Assert.Contains("\"activePlan\":\"gospels\"", stored);
    }

    // ---------- empty-data paths of the cards ----------

    [Fact]
    public void Empty_data_directory_yields_no_plan_no_verse_text_no_failure()
    {
        // The Home cards read exactly these members; with no modules and no userdata rows
        // every one of them must come back empty rather than throw.
        var path = NewUserDataPath();
        using var services = AppServices.Create(dataDirectory: Path.GetDirectoryName(path), userDataPath: path);
        Assert.Null(services.ActivePlan());
        Assert.Empty(services.ReadingHistory(6));
        Assert.Null(services.VerseTextOfActiveModule("1CO", 14, 20));
        // The schedule itself is embedded, so it is available even without modules.
        Assert.NotNull(services.DailyVerseFor(new DateOnly(2026, 1, 1)));
    }
}
