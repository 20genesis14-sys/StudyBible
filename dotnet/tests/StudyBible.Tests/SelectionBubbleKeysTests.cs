using System;
using System.IO;
using AwAUI.Platform;
using StudyBible.UI.AwAUI;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Escape on the selection bubble of the Study screen (open question 99): the bubble is a plain
/// node of the reading screen, not an AwAUI Popup, so it takes the key itself. A bare Escape
/// closes the bubble and leaves the text selection on screen; every other key, and Escape with
/// no bubble open, is left to the shell and the controls.
/// </summary>
public class SelectionBubbleKeysTests
{
    [Theory]
    [InlineData(PhysicalKey.Escape, KeyModifiers.None, true)]
    [InlineData(PhysicalKey.Escape, KeyModifiers.Shift, false)]
    [InlineData(PhysicalKey.Escape, KeyModifiers.Control, false)]
    [InlineData(PhysicalKey.Escape, KeyModifiers.Alt, false)]
    [InlineData(PhysicalKey.Enter, KeyModifiers.None, false)]
    [InlineData(PhysicalKey.KeyC, KeyModifiers.None, false)]
    public void A_bare_escape_closes_an_open_bubble_and_no_other_key_does(
        PhysicalKey key, KeyModifiers modifiers, bool dismisses)
    {
        Assert.Equal(dismisses, SelectionBubbleKeys.DismissesBubble(true, key, modifiers));
    }

    [Fact]
    public void A_closed_bubble_leaves_escape_alone()
    {
        Assert.False(SelectionBubbleKeys.DismissesBubble(false, PhysicalKey.Escape, KeyModifiers.None));
    }

    [Fact]
    public void Escape_closes_the_bubble_without_dropping_the_selection()
    {
        // The screen takes the key on the window input manager and only closes the bubble: the
        // selection and its text snapshot stay, so a second action still copies the same text.
        string screen = File.ReadAllText(Path.Combine(RepoRoot(), "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs"));
        Assert.Contains("PreviewKeyDown", screen, StringComparison.Ordinal);
        string handler = MethodBody(screen, "private void OnPreviewKeyDown(KeyEvent e)");
        Assert.Contains("SelectionBubbleKeys.DismissesBubble", handler, StringComparison.Ordinal);
        Assert.Contains("_popupOpen.Value = false;", handler, StringComparison.Ordinal);
        Assert.DoesNotContain("ClearSelection", handler, StringComparison.Ordinal);
        Assert.DoesNotContain("_selectionText = string.Empty", handler, StringComparison.Ordinal);
        Assert.DoesNotContain("Clear()", handler, StringComparison.Ordinal);
    }

    [Fact]
    public void The_bubble_still_closes_on_a_pointer_down_in_the_feed()
    {
        // Escape joins the existing dismissal paths instead of replacing them.
        string screen = File.ReadAllText(Path.Combine(RepoRoot(), "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs"));
        string down = MethodBody(screen, "private void OnPanelPointerDown(PointerEvent e)");
        Assert.Contains("_popupOpen.Value = false;", down, StringComparison.Ordinal);
    }

    private static string MethodBody(string source, string signature)
    {
        int start = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(start >= 0, "missing method: " + signature);
        int end = source.IndexOf("\n    private ", start + signature.Length, StringComparison.Ordinal);
        if (end < 0)
        {
            end = source.Length;
        }
        return source.Substring(start, end - start);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "dotnet", "src", "StudyBible.AppHost", "ReadingScreen.cs")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("repository root not found above " + AppContext.BaseDirectory);
    }
}
