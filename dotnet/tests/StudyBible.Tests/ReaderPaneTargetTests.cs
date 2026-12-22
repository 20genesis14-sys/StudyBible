using System.IO;
using System.Linq;
using StudyBible.AppHost;
using StudyBible.Core;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// OQ 153 (b): the second reader pane keeps the requested book when the module lacks it and
/// shows the oracle's absent state instead of silently rendering another book's chapter
/// (ru_rlob has Genesis 50 but no Isaiah, so ISA 53 used to draw Genesis 50).
/// </summary>
public class ReaderPaneTargetTests
{
    private static CatalogModule Module(string file)
    {
        AwAuiTestData.RequireDataDirectory();
        var dataDir = AwAuiTestData.NewTempDir();
        var modulesDir = Path.Combine(dataDir, "modules");
        AwAuiTestData.LinkModule(modulesDir, file);
        return ModuleCatalog.Scan(modulesDir).Modules.Single();
    }

    [Fact]
    public void A_book_the_module_lacks_keeps_its_identity_and_its_chapter()
    {
        var ruRlob = Module("ru_rlob.sb");
        Assert.DoesNotContain(ruRlob.Books, b => b.Code == "ISA");
        Assert.Contains(ruRlob.Books, b => b.Code == "GEN" && b.ChapterCount == 50);

        var target = ReaderPaneTarget.Resolve("ru_rlob", "ISA", 53, 7, ruRlob)!.Value;

        Assert.Equal(new PaneTarget("ru_rlob", "ISA", 53, 7), target);
        Assert.NotEqual("GEN", target.Book);
        Assert.Equal(53, target.Chapter);
    }

    [Fact]
    public void A_book_the_module_lacks_is_named_with_the_module_in_the_absent_state()
    {
        var ruRlob = Module("ru_rlob.sb");

        var message = ReaderPaneTarget.UnavailableMessage("ru_rlob", "ISA", ruRlob, NameProfile.Synodal);

        Assert.Contains(ReaderShell.BookName(ruRlob, "ISA", NameProfile.Synodal), message);
        Assert.Contains(ruRlob.Title, message);
        Assert.DoesNotContain(ReaderShell.BookName(ruRlob, "GEN", NameProfile.Synodal), message);
    }

    [Fact]
    public void A_book_the_module_has_still_clamps_the_chapter_and_keeps_the_chapter_message()
    {
        var ruRlob = Module("ru_rlob.sb");

        var target = ReaderPaneTarget.Resolve("ru_rlob", "GEN", 99, 1, ruRlob)!.Value;
        var message = ReaderPaneTarget.UnavailableMessage("ru_rlob", "GEN", ruRlob, NameProfile.Synodal);

        Assert.Equal(new PaneTarget("ru_rlob", "GEN", 50, 1), target);
        Assert.DoesNotContain(ruRlob.Title, message);
        Assert.NotEqual(
            ReaderPaneTarget.UnavailableMessage("ru_rlob", "ISA", ruRlob, NameProfile.Synodal),
            message);
    }

    [Fact]
    public void An_empty_book_still_falls_back_to_the_first_book_of_the_module()
    {
        var ugnt = Module("ugnt.sb");
        Assert.DoesNotContain(ugnt.Books, b => b.Code == "GEN");

        var target = ReaderPaneTarget.Resolve("ugnt", string.Empty, 1, 1, ugnt)!.Value;

        Assert.Equal(ugnt.Books[0].Code, target.Book);
        Assert.Equal("ugnt", target.Module);
        Assert.Equal(new PaneTarget("ugnt", "GEN", 1, 1), ReaderPaneTarget.Resolve("ugnt", "GEN", 1, 1, ugnt)!.Value);
    }
}
