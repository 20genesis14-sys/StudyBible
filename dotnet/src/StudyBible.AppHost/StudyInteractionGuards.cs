using System;
using System.Collections.Generic;
using AwAUI.UI;
using StudyBible.Core;

namespace StudyBible.AppHost;

/// <summary>
/// Small pure guards of the study interactions. They sit outside the reading screen so the
/// behavioural tests can drive the same rules without mounting the whole screen.
/// </summary>
internal static class StudyInteractionGuards
{
    public static bool CanOpenInlineRef(InlineRef reference) =>
        reference.Chapter > 0 && reference.Verse > 0;

    public static bool IsValidNoteIndex(int noteIndex, int noteCount) =>
        noteIndex >= 0 && noteIndex < noteCount;

    public static string SnapshotSelectedText(string selectedText, IReadOnlyList<(Element Element, int Start, int End)> ranges)
    {
        string direct = selectedText.Trim();
        if (direct.Length > 0)
        {
            return direct;
        }
        var pieces = new List<string>();
        foreach (var (element, start, end) in ranges)
        {
            string content = element.TextContent ?? string.Empty;
            int safeStart = Math.Clamp(start, 0, content.Length);
            int safeEnd = Math.Clamp(end, safeStart, content.Length);
            if (safeEnd > safeStart)
            {
                pieces.Add(content.Substring(safeStart, safeEnd - safeStart));
            }
        }
        return string.Join(' ', pieces).Trim();
    }

    public static IEnumerable<(Element Element, int Start, int End)> EffectiveSelectionRanges(bool hasLiveSelection,
        IEnumerable<(Element Element, int Start, int End)> liveRanges,
        IReadOnlyList<(Element Element, int Start, int End)> snapshotRanges)
    {
        if (hasLiveSelection)
        {
            foreach (var range in liveRanges)
            {
                yield return range;
            }
            yield break;
        }
        foreach (var range in snapshotRanges)
        {
            yield return range;
        }
    }
}
