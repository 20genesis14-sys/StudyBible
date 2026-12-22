using System;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

/// <summary>
/// Applying a workspace stack entry after a back/forward step (Stage 4 M9, ADR 0019/0037).
/// The oracle <c>apps/studybible-flutter/lib/screens/reading_screen.dart</c> applies a step
/// through _stackBack → _applyLocation: the pane controller is mutated directly and
/// workspace.go is never called — back/forward only move the cursor, never rewrite the
/// stack. The translation switch and the chapter open here are therefore both
/// non-recording: the recording switch of review round 1 appended the intermediate place
/// (new module, current chapter) after the cursor had already moved and looped the next
/// step. The class sits outside the reading screen so the behavioural tests drive the same
/// rules without mounting it.
/// </summary>
internal static class WorkspaceRestore
{
    /// <summary>
    /// Apply one stack entry to the shell: switch the translation when the entry's module
    /// differs, open the entry's book, chapter and verse and mirror the position into the
    /// shell cells. Nothing is recorded.
    /// </summary>
    public static ReadingPosition Location(ReaderShellState state, WorkspaceLocation location)
    {
        if (!string.Equals(location.Module, state.ModuleId, StringComparison.Ordinal))
        {
            state.SelectTranslation(location.Module);
        }
        var position = state.OpenChapter(location.Book, location.Chapter, Math.Max(1, location.Verse));
        ApplyPosition(position);
        return position;
    }

    /// <summary>
    /// Mirror a stored position into the shell cells the other screens read (the rail, Books,
    /// Chapters, Home, Search): the reading module, the book and the chapter. Shared by the
    /// session transitions and the workspace restore.
    /// </summary>
    public static void ApplyPosition(ReadingPosition position)
    {
        if (position.Module.Length > 0)
        {
            AppSettings.Translation.Value = position.Module;
        }
        AppSettings.Book.Value = position.Book;
        AppSettings.Chapter.Value = position.Chapter;
    }
}
