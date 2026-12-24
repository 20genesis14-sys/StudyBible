using System.IO;
using System.Linq;
using StudyBible.App;
using StudyBible.Core;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Interlinear originals resolution over the PKJ110 phone module set (docs/OPEN-QUESTIONS.md
/// 153): nwtsty-ru, oshb, ru_rlob, russyn, ugnt, xrefs-consensus. ru_rlob is the first
/// tokenised bible of the catalog order, yet its token_pack covers 31 books only — a probe
/// that ignores coverage resolves ISA to a module without a single token of the book and the
/// reading screen shows the absent notice although oshb carries the chapter. The resolution
/// is per book: the module must really carry token rows for the book read.
/// </summary>
public class PhoneSetProbeTests
{
    private static string NewPhoneSetDataDir(params string[] modules)
    {
        var dataDir = AwAuiTestData.NewTempDir();
        var modulesDir = Path.Combine(dataDir, "modules");
        foreach (var module in modules)
        {
            AwAuiTestData.LinkModule(modulesDir, module);
        }
        return dataDir;
    }

    private static readonly string[] PhoneSet =
    {
        "nwtsty-ru.sbz", "oshb.sbz", "ru_rlob.sbz", "russyn.sb", "ugnt.sbz", "xrefs-consensus.sbz",
    };

    [Fact]
    public void Phone_set_resolves_the_covering_module_per_book()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewPhoneSetDataDir(PhoneSet);
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        using var services = AppServices.Create(dataDir, userDataPath);
        using (var gen = services.OpenInterlinear(new ChapterRef("GEN", 50)))
        {
            Assert.NotNull(gen);
            Assert.Equal("oshb", gen!.ModuleId);
            Assert.True(gen.HasOriginals);
        }
        using (var isa = services.OpenInterlinear(new ChapterRef("ISA", 53)))
        {
            Assert.NotNull(isa);
            Assert.Equal("oshb", isa!.ModuleId);
            Assert.True(isa.HasOriginals);
            // ISA 53 carries Hebrew words with Strong numbers — the word card and the
            // Strong card of the device pass read these rows.
            var verse = isa.Verse(5);
            Assert.NotNull(verse);
            Assert.NotEmpty(verse!.Words);
            Assert.Contains(verse.Words, w => w.Strong.Length > 0);
        }
        using (var jhn = services.OpenInterlinear(new ChapterRef("JHN", 1)))
        {
            Assert.NotNull(jhn);
            // JHN is covered by ru_rlob and ugnt; either one really carries the tokens —
            // what matters is the feed never resolves to a module without the book.
            Assert.True(jhn!.HasOriginals);
        }
    }

    [Fact]
    public void Resolution_falls_back_to_the_first_tokenised_module_for_an_uncovered_book()
    {
        AwAuiTestData.RequireDataDirectory();
        // ru_rlob alone (the pre-fix phone set): ISA is not among its 31 books, the probe
        // still resolves it so the absent notice can name the module (oracle parity).
        var dataDir = NewPhoneSetDataDir("ru_rlob.sbz", "russyn.sb");
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        using var services = AppServices.Create(dataDir, userDataPath);
        using var isa = services.OpenInterlinear(new ChapterRef("ISA", 53));
        Assert.NotNull(isa);
        Assert.Equal("ru_rlob", isa!.ModuleId);
        Assert.False(isa.HasOriginals);
    }

    [Fact]
    public void User_pick_still_wins_over_the_per_book_probe()
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = NewPhoneSetDataDir(PhoneSet);
        var userDataPath = Path.Combine(dataDir, "userdata.db");
        using var services = AppServices.Create(dataDir, userDataPath);
        services.SaveSettings(services.Settings with { InterlinearModule = "ugnt" });
        using var gen = services.OpenInterlinear(new ChapterRef("GEN", 1));
        // OQ 102: the configured module is the user's choice even where it covers nothing —
        // the absent notice is the honest answer of that pick.
        Assert.NotNull(gen);
        Assert.Equal("ugnt", gen!.ModuleId);
    }
}
