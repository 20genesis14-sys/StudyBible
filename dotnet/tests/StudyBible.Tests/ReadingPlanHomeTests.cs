using System;
using System.Collections.Generic;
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

    // ---------- plan progress and day marks (OQ 94 tails) ----------

    private static ReadingPlan ThirtyDayPlan() => new(
        "test", "Тест", "Test",
        new IReadOnlyList<PlanReading>[]
        {
            new[] { new PlanReading("GEN", 1, 2) },
            new[] { new PlanReading("GEN", 3, 3), new PlanReading("PSA", 23, 23) },
            new[] { new PlanReading("JHN", 3, 4) },
        });

    private static IReadOnlySet<string> ReadSet(params string[] keys) =>
        new HashSet<string>(keys, StringComparer.Ordinal);

    [Fact]
    public void TotalChapters_of_a_plan_sum_every_passage()
    {
        Assert.Equal(6, ThirtyDayPlan().TotalChapters);
        var chrono = PlanLibrary.Plans.First(p => p.Id == "chronological");
        // The chronological plan covers the whole Bible: 1189 chapters of the 66 books.
        Assert.Equal(1189, chrono.TotalChapters);
    }

    [Fact]
    public void Day_is_done_only_when_every_chapter_of_every_passage_is_read()
    {
        var plan = ThirtyDayPlan();
        Assert.False(PlanProgress.DayDone(ReadSet(), plan.Days[0]));
        Assert.False(PlanProgress.DayDone(ReadSet("GEN:1"), plan.Days[0]));
        Assert.True(PlanProgress.DayDone(ReadSet("GEN:1", "GEN:2"), plan.Days[0]));
        // A day of two passages needs both, not one.
        Assert.False(PlanProgress.DayDone(ReadSet("GEN:3"), plan.Days[1]));
        Assert.True(PlanProgress.DayDone(ReadSet("GEN:3", "PSA:23"), plan.Days[1]));
    }

    [Fact]
    public void Read_chapters_of_a_plan_count_only_chapters_inside_it()
    {
        var plan = ThirtyDayPlan();
        var read = ReadSet("GEN:1", "GEN:2", "GEN:3", "PSA:23", "EXO:1");
        Assert.Equal(4, PlanProgress.ReadChapters(read, plan));
        Assert.Equal(0, PlanProgress.ReadChapters(ReadSet(), plan));
    }

    [Fact]
    public void Streak_counts_consecutive_closed_days_ending_today()
    {
        var plan = ThirtyDayPlan();
        // Day 2 (index 2) today, days 0 and 1 closed: two days of streak, today still open.
        var yesterday = ReadSet("GEN:1", "GEN:2", "GEN:3", "PSA:23");
        Assert.Equal(2, PlanProgress.Streak(yesterday, plan, 2));
        // Closing today as well makes it three.
        var withToday = ReadSet("GEN:1", "GEN:2", "GEN:3", "PSA:23", "JHN:3", "JHN:4");
        Assert.Equal(3, PlanProgress.Streak(withToday, plan, 2));
        // Today closed while yesterday is open: only today counts.
        Assert.Equal(1, PlanProgress.Streak(ReadSet("GEN:1", "GEN:2", "JHN:3", "JHN:4"), plan, 2));
        // Yesterday open and today open: no streak at all.
        Assert.Equal(0, PlanProgress.Streak(ReadSet("GEN:1", "GEN:2"), plan, 2));
        // Today past the end of the plan clamps to the last day, as the oracle does.
        Assert.Equal(3, PlanProgress.Streak(withToday, plan, 99));
    }

    [Fact]
    public void Passage_opens_on_its_first_unread_chapter()
    {
        var reading = new PlanReading("GEN", 1, 3);
        Assert.Equal(1, PlanProgress.OpenChapter(ReadSet(), reading));
        Assert.Equal(2, PlanProgress.OpenChapter(ReadSet("GEN:1"), reading));
        Assert.Equal(3, PlanProgress.OpenChapter(ReadSet("GEN:1", "GEN:2"), reading));
        Assert.Equal(3, PlanProgress.OpenChapter(ReadSet("GEN:1", "GEN:2", "GEN:3"), reading));
    }

    [Fact]
    public void Start_date_takes_a_strict_date_and_falls_back_to_today()
    {
        var today = new DateOnly(2026, 3, 15);
        Assert.Equal("2026-03-02", PlanLibrary.StartDateFor("2026-03-02", today));
        Assert.Equal("2026-03-15", PlanLibrary.StartDateFor(null, today));
        Assert.Equal("2026-03-15", PlanLibrary.StartDateFor("", today));
        Assert.Equal("2026-03-15", PlanLibrary.StartDateFor("2026-13-45", today));
        Assert.Equal("2026-03-15", PlanLibrary.StartDateFor("2026-02-30", today));
        Assert.Equal("2026-03-15", PlanLibrary.StartDateFor("15.03.2026", today));
    }

    [Fact]
    public void Plan_start_date_written_to_ui_settings_is_canonical_and_validated()
    {
        var path = NewUserDataPath();
        using var userData = UserData.Open(path);
        var store = new ReaderSettingsStore(userData);
        store.Update(s => s with { ActivePlan = "chronological", PlanStart = "2026-03-02" });
        Assert.Contains("\"planStart\":\"2026-03-02\"", userData.MetaGet(ReaderSettings.MetaKey)!);
        Assert.Equal("2026-03-02", store.Load().PlanStart);
        // A broken date rolls back to empty, as ReaderSettings.Normalized says.
        store.Update(s => s with { PlanStart = "2026-02-30" });
        Assert.Contains("\"planStart\":\"\"", userData.MetaGet(ReaderSettings.MetaKey)!);
        Assert.Equal(string.Empty, store.Load().PlanStart);
        // The active plan itself survives the rollback of its start date.
        Assert.Equal("chronological", store.Load().ActivePlan);
    }

    [Fact]
    public void Marking_a_chapter_read_writes_the_flutter_progress_record_once()
    {
        var path = NewUserDataPath();
        using (var services = AppServices.Create(dataDirectory: Path.GetDirectoryName(path), userDataPath: path))
        {
            Assert.Empty(services.ReadChapters());
            Assert.True(services.MarkChapterRead("GEN", 1));
            Assert.False(services.MarkChapterRead("GEN", 1));
            Assert.Contains("GEN:1", services.ReadChapters());
            // Broken coordinates write nothing.
            Assert.False(services.MarkChapterRead("GEN", 0));
            Assert.False(services.MarkChapterRead(string.Empty, 1));
            Assert.False(services.MarkChapterRead("ZZ", 1));
        }
        // The record is the one the Flutter app reads: kind hl, module "*", text "read", verse 0.
        using (var userData = UserData.Open(path))
        {
            var records = userData.Entries(UserKind.Highlight, AppServices.ProgressModule);
            Assert.Single(records);
            Assert.Equal("read", records[0].Text);
            Assert.Equal("GEN", records[0].Book);
            Assert.Equal((ushort)1, records[0].Chapter);
            Assert.Equal((ushort)0, records[0].Verse);
        }
        // A fresh AppServices over the same database sees the mark.
        using (var restarted = AppServices.Create(dataDirectory: Path.GetDirectoryName(path), userDataPath: path))
        {
            Assert.Contains("GEN:1", restarted.ReadChapters());
        }
    }

    [Fact]
    public void Read_chapters_read_the_records_the_flutter_app_writes()
    {
        var path = NewUserDataPath();
        using (var userData = UserData.Open(path))
        {
            // rust: progress_mark_read writes hl/"read" at verse 0; progress_set_verse writes
            // hl/"lv" at the verse — only the first marks a chapter.
            userData.Add(UserKind.Highlight, AppServices.ProgressModule, BookCode.Create("GEN"), 1, 0, "read", "");
            userData.Add(UserKind.Highlight, AppServices.ProgressModule, BookCode.Create("EXO"), 20, 0, "read", "");
            userData.Add(UserKind.Highlight, AppServices.ProgressModule, BookCode.Create("GEN"), 2, 5, "lv", "");
            // A real highlight of a translation is not a read mark.
            userData.Add(UserKind.Highlight, "russyn", BookCode.Create("PSA"), 23, 1, "yellow", "");
        }
        using var services = AppServices.Create(dataDirectory: Path.GetDirectoryName(path), userDataPath: path);
        var read = services.ReadChapters();
        Assert.Equal(2, read.Count);
        Assert.Contains("GEN:1", read);
        Assert.Contains("EXO:20", read);
        Assert.DoesNotContain("GEN:2", read);
        Assert.DoesNotContain("PSA:23", read);
    }

    [Fact]
    public void Marking_a_plan_day_read_marks_every_chapter_of_the_day()
    {
        var path = NewUserDataPath();
        using var services = AppServices.Create(dataDirectory: Path.GetDirectoryName(path), userDataPath: path);
        var plan = ThirtyDayPlan();
        Assert.Equal(2, services.MarkChaptersRead(plan.Days[0]));
        Assert.True(PlanProgress.DayDone(services.ReadChapters(), plan.Days[0]));
        Assert.False(PlanProgress.DayDone(services.ReadChapters(), plan.Days[1]));
        // A second run writes no duplicates.
        Assert.Equal(0, services.MarkChaptersRead(plan.Days[0]));
        Assert.Equal(1, services.MarkChaptersRead(new[] { new PlanReading("GEN", 2, 3) }));
    }

    // ---------- the full history screen ----------

    [Fact]
    public void Full_history_lists_every_chapter_entry_newest_first()
    {
        var path = NewUserDataPath();
        using (var userData = UserData.Open(path))
        {
            for (ushort chapter = 1; chapter <= 9; chapter++)
            {
                AddHist(userData, "GEN", chapter, "hist", chapter * 1000);
            }
        }
        using var services = AppServices.Create(dataDirectory: Path.GetDirectoryName(path), userDataPath: path);
        var all = services.ReadingHistory();
        Assert.Equal(9, all.Count);
        Assert.Equal((ushort)9, all[0].Chapter);
        Assert.Equal((ushort)1, all[8].Chapter);
        // The Home chip strip still shows the last six only.
        Assert.Equal(6, services.ReadingHistory(6).Count);
    }

    [Fact]
    public void Full_history_of_an_empty_database_is_empty()
    {
        var path = NewUserDataPath();
        using var services = AppServices.Create(dataDirectory: Path.GetDirectoryName(path), userDataPath: path);
        Assert.Empty(services.ReadingHistory());
    }

      // ---------- future plan start, start-date rollback, short book names (M1 review r1) ----------

      [Fact]
      public void Upcoming_days_are_the_three_after_today_and_never_negative()
      {
          Assert.Equal(new[] { 6, 7, 8 }, PlanProgress.UpcomingDays(5, 366));
          Assert.Equal(new[] { 1, 2 }, PlanProgress.UpcomingDays(0, 3));
          Assert.Equal(new[] { 365 }, PlanProgress.UpcomingDays(364, 366));
          // Starting tomorrow: the oracle lists the first three days.
          Assert.Equal(new[] { 0, 1, 2 }, PlanProgress.UpcomingDays(-1, 366));
          // Starting in two days: only the days that fall inside today+1..today+3, and never a
          // negative index (the oracle's own loop is only reached with today or tomorrow).
          Assert.Equal(new[] { 0, 1 }, PlanProgress.UpcomingDays(-2, 366));
          Assert.Equal(new[] { 0 }, PlanProgress.UpcomingDays(-3, 366));
          Assert.Empty(PlanProgress.UpcomingDays(-4, 366));
          Assert.Empty(PlanProgress.UpcomingDays(-20, 366));
          Assert.Empty(PlanProgress.UpcomingDays(-20, 0));
          foreach (int index in PlanProgress.UpcomingDays(-20, 366))
          {
              Assert.True(index >= 0);
          }
      }

      [Fact]
      public void Day_number_follows_the_oracle_min_and_is_none_for_a_far_future_start()
      {
          Assert.Equal(1, PlanProgress.DayNumberShown(0, 366));
          Assert.Equal(6, PlanProgress.DayNumberShown(5, 366));
          // The day before a start is the oracle's own "Day 0".
          Assert.Equal(0, PlanProgress.DayNumberShown(-1, 366));
          Assert.Equal(366, PlanProgress.DayNumberShown(999, 366));
          Assert.Null(PlanProgress.DayNumberShown(-2, 366));
          Assert.Null(PlanProgress.DayNumberShown(-20, 366));
      }

      [Fact]
      public void Future_start_shows_a_date_line_instead_of_a_day_number()
      {
          Assert.Equal("10.01.2027", PlanLibrary.StartDateText("2027-01-10"));
          Assert.Equal("01.01.2027", PlanLibrary.StartDateText("2027-01-01"));
          Assert.Null(PlanLibrary.StartDateText("2027-02-30"));
          Assert.Null(PlanLibrary.StartDateText(string.Empty));
          Assert.Null(PlanLibrary.StartDateText(null));
      }

      [Fact]
      public void Plan_start_after_apply_takes_a_strict_date_and_keeps_the_stored_one_otherwise()
      {
          Assert.Equal("2026-12-01", PlanLibrary.PlanStartAfter("2026-12-01", "2026-11-21"));
          Assert.Equal("2027-01-10", PlanLibrary.PlanStartAfter(" 2027-01-10 ", "2026-11-21"));
          Assert.Equal("2026-11-21", PlanLibrary.PlanStartAfter("2026-02-30", "2026-11-21"));
          Assert.Equal("2026-11-21", PlanLibrary.PlanStartAfter("2026-13-45", "2026-11-21"));
          Assert.Equal("2026-11-21", PlanLibrary.PlanStartAfter(string.Empty, "2026-11-21"));
          Assert.Equal("2026-11-21", PlanLibrary.PlanStartAfter(null, "2026-11-21"));
          Assert.Equal(string.Empty, PlanLibrary.PlanStartAfter("2026-02-30", string.Empty));
      }

      [Fact]
      public void Future_start_in_the_settings_is_canonical_and_reads_as_a_start_date()
      {
          var path = NewUserDataPath();
          using var userData = UserData.Open(path);
          var store = new ReaderSettingsStore(userData);
          store.Update(s => s with { ActivePlan = "chronological", PlanStart = "2027-01-10" });
          Assert.Equal("2027-01-10", store.Load().PlanStart);
          int index = PlanLibrary.PlanTodayIndex(store.Load().PlanStart, new DateOnly(2026, 12, 21));
          Assert.Equal(-20, index);
          Assert.Null(PlanProgress.DayNumberShown(index, 366));
          Assert.Empty(PlanProgress.UpcomingDays(index, 366));
          Assert.Equal(new[] { 0, 1, 2 }, PlanProgress.UpcomingDays(-1, 366));
          Assert.Equal("10.01.2027", PlanLibrary.StartDateText(store.Load().PlanStart));
      }

      [Fact]
      public void Short_book_names_follow_the_oracle_tables_and_keep_off_canon_codes_as_codes()
      {
          // The oracle's bookShort(code) with no fallback argument: canon short names of the
          // interface language, and the code itself for anything outside the 66-book canon.
          Assert.Equal("Быт", BookShort.Of("GEN", NameProfile.Synodal));
          Assert.Equal("Исх", BookShort.Of("EXO", NameProfile.Synodal));
          Assert.Equal("Пс", BookShort.Of("PSA", NameProfile.Synodal));
          Assert.Equal("Ин", BookShort.Of("JHN", NameProfile.Synodal));
          // English is the oracle's kShortNameEn, not the catalog abbr_en.
          Assert.Equal("Ge", BookShort.Of("GEN", NameProfile.English));
          Assert.Equal("Ex", BookShort.Of("EXO", NameProfile.English));
          Assert.Equal("Mt", BookShort.Of("MAT", NameProfile.English));
          Assert.Equal("Mk", BookShort.Of("MRK", NameProfile.English));
          Assert.Equal("Lk", BookShort.Of("LUK", NameProfile.English));
          Assert.Equal("Jn", BookShort.Of("JHN", NameProfile.English));
          Assert.Equal("1Jn", BookShort.Of("1JN", NameProfile.English));
          Assert.Equal("Ps", BookShort.Of("PSA", NameProfile.English));
          // The twelve deuterocanonical builtin codes carry catalog abbreviations but the oracle's
          // bookShort returns the code: they are outside kCatalog, so no abbreviation is shown.
          foreach (string code in new[] { "TOB", "JDT", "WIS", "SIR", "LJE", "BAR", "1MA", "2MA", "3MA", "1ES", "2ES", "MAN" })
          {
              Assert.Equal(code, BookShort.Of(code, NameProfile.Synodal));
              Assert.Equal(code, BookShort.Of(code, NameProfile.English));
          }
          // A code the catalog does not know and an empty one come back unchanged; the
          // translation title never enters the plan and history rows.
          Assert.Equal("QQQ", BookShort.Of("QQQ", NameProfile.English));
          Assert.Equal(string.Empty, BookShort.Of(null, NameProfile.Synodal));
          var module = new CatalogModule("synthetic", "Synthetic", "ru", "ltr", "rsc", "1", "synthetic.sb",
              new[] { new CatalogBook("GEN", "Бытие", 1, 50) });
          // The shell helper keeps its own order (module title first) — the book tiles rely on it.
          Assert.Equal("Бытие", ReaderShell.BookAbbr(module, "GEN", NameProfile.Synodal));
      }

      [Fact]
      public void Short_book_names_match_the_oracle_tables_for_all_66_canon_books()
      {
          string? dart = OracleDart();
          if (dart is null)
          {
              return; // no Flutter checkout next to this one — nothing to compare against
          }
          var ru = new Dictionary<string, string>(StringComparer.Ordinal);
          foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
              dart, @"\('([A-Z0-9]{3})', '([^']+)', BookGroup"))
          {
              ru[m.Groups[1].Value] = m.Groups[2].Value;
          }
          var en = new Dictionary<string, string>(StringComparer.Ordinal);
          int start = dart.IndexOf("const Map<String, String> kShortNameEn = {", StringComparison.Ordinal);
          Assert.True(start >= 0, "kShortNameEn table not found in data.dart");
          int end = dart.IndexOf("};", start, StringComparison.Ordinal);
          foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(
              dart.Substring(start, end - start), @"'([A-Z0-9]{3})': '([^']+)'"))
          {
              en[m.Groups[1].Value] = m.Groups[2].Value;
          }
          Assert.Equal(66, ru.Count);
          Assert.Equal(66, en.Count);
          int ruMismatch = 0, enMismatch = 0;
          foreach (string code in ru.Keys.OrderBy(k => k, StringComparer.Ordinal))
          {
              if (!string.Equals(BookShort.Of(code, NameProfile.Synodal), ru[code], StringComparison.Ordinal)) ruMismatch++;
              if (!string.Equals(BookShort.Of(code, NameProfile.English), en[code], StringComparison.Ordinal)) enMismatch++;
          }
          Assert.True(ruMismatch == 0, ruMismatch + " of 66 Synodal names differ from the oracle kCatalog");
          Assert.True(enMismatch == 0, enMismatch + " of 66 English names differ from the oracle kShortNameEn");
      }

      // data.dart of the Flutter oracle, found by walking up from the test binary; null when the
      // checkout is not beside a Flutter tree (the comparison test then no-ops, like the other
      // oracle comparisons of this suite).
      private static string? OracleDart()
      {
          var dir = new DirectoryInfo(AppContext.BaseDirectory);
          while (dir is not null)
          {
              string candidate = Path.Combine(dir.FullName, "apps", "studybible-flutter", "lib", "data.dart");
              if (File.Exists(candidate))
              {
                  return File.ReadAllText(candidate);
              }
              dir = dir.Parent;
          }
          return null;
      }

      [Fact]
      public void History_row_module_is_the_entry_translation_when_installed()
      {
          AwAuiTestData.RequireDataDirectory();
          var dataDir = AwAuiTestData.NewTempDir();
          var modulesDir = Path.Combine(dataDir, "modules");
          AwAuiTestData.LinkModule(modulesDir, "russyn.sb");
          AwAuiTestData.LinkModule(modulesDir, "ru_rlob.sb");
          AwAuiTestData.LinkModule(modulesDir, "openbible-xrefs.sb");
          using var services = AppServices.Create(dataDir, Path.Combine(dataDir, "userdata.db"));
          Assert.Equal("russyn", services.TranslationModuleId("russyn"));
          Assert.Equal("ru_rlob", services.TranslationModuleId("ru_rlob"));
          // A layer module, an empty id and an unknown id are not translations.
          Assert.Null(services.TranslationModuleId("openbible-xrefs"));
          Assert.Null(services.TranslationModuleId("no-such-module"));
          Assert.Null(services.TranslationModuleId(string.Empty));
          Assert.Null(services.TranslationModuleId(null));
          // The history row follows the entry's own module; a translation that is no longer
          // installed falls back to the reading module instead of leaving the tap broken.
          string reading = services.ReadingModuleId ?? string.Empty;
          Assert.Equal("ru_rlob", services.HistoryEntryModule("ru_rlob"));
          Assert.Equal(reading, services.HistoryEntryModule("gone-module"));
          Assert.Equal(reading, services.HistoryEntryModule("openbible-xrefs"));
          Assert.Equal(reading, services.HistoryEntryModule(null));
      }
}
