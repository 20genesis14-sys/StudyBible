using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using StudyBible.Core;
using StudyBible.Data;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// User-record helpers of the reader UI (Stage 4 M3), ported from the Flutter oracle:
/// the note title/body packing (state.dart splitNote/joinNote), the frag selector JSON
/// (frag.dart fragJson/fragParse), the highlight colour table (state.dart kHighlightColors),
/// the selection-to-frag planning of chapter_renderer and the list ordering/filtering of
/// bookmarks_screen. Records themselves live in <see cref="UserData"/> (schema 4); this
/// type only shapes what the UI writes and reads.
/// </summary>
public static class UserEntries
{
    /// <summary>Unit separator packing the note title off the body inside the record text.</summary>
    public const char NoteSeparator = '\u001F';

    /// <summary>Highlight colours of the oracle (state.dart kHighlightColors), in picker order.</summary>
    public static IReadOnlyList<(string Name, string Hex)> HighlightColors { get; } = new[]
    {
        ("yellow", "#FFC34D"),
        ("green", "#66B96B"),
        ("blue", "#5C9BD6"),
        ("pink", "#E08BB0"),
        ("purple", "#9B7FD4"),
        ("orange", "#E8963C"),
    };

    /// <summary>Colour of a stored highlight name; unknown and legacy empty names fall back to yellow.</summary>
    public static string HighlightHex(string? name)
    {
        foreach (var (n, hex) in HighlightColors)
        {
            if (string.Equals(n, name, StringComparison.Ordinal))
            {
                return hex;
            }
        }
        return HighlightColors[0].Hex;
    }

    /// <summary>Oracle splitNote: "title\x1Fbody"; without the separator the whole text is the body.</summary>
    public static (string Title, string Body) SplitNote(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (string.Empty, string.Empty);
        }
        int i = text.IndexOf(NoteSeparator);
        return i < 0 ? (string.Empty, text) : (text.Substring(0, i), text.Substring(i + 1));
    }

    /// <summary>Oracle joinNote: an empty title stores the bare body (legacy-compatible).</summary>
    public static string JoinNote(string title, string body) =>
        title.Length == 0 ? body : title + NoteSeparator + body;

    /// <summary>
    /// Oracle fragJson: JSON of the selector with the exact key order of Dart's jsonEncode
    /// ({"exact":…,"pre":…,"post":…}, no spaces, non-ASCII unescaped) — byte parity with what
    /// the Flutter app writes into userdata.db.
    /// </summary>
    public static string FragJson(string exact, string pre, string post) =>
        "{\"exact\":" + JsonString(exact) + ",\"pre\":" + JsonString(pre) + ",\"post\":" + JsonString(post) + "}";

    // Dart _JsonStringStringifier escaping: the shortcut set \b \t \n \f \r \" \\ and \u00xx
    // (lowercase hex) for the rest of the control range; everything else passes through.
    private static string JsonString(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (char c in value)
        {
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\t': sb.Append("\\t"); break;
                case '\n': sb.Append("\\n"); break;
                case '\f': sb.Append("\\f"); break;
                case '\r': sb.Append("\\r"); break;
                default:
                    if (c < ' ')
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>Parsed frag selector; null when empty, broken or exact-less (oracle fragParse).</summary>
    public static (string Exact, string Pre, string Post)? FragParse(string? frag)
    {
        if (string.IsNullOrEmpty(frag))
        {
            return null;
        }
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(frag);
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                return null;
            }
            string exact = ReadString(doc.RootElement, "exact");
            if (exact.Length == 0)
            {
                return null;
            }
            return (exact, ReadString(doc.RootElement, "pre"), ReadString(doc.RootElement, "post"));
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static string ReadString(System.Text.Json.JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value))
        {
            return string.Empty;
        }
        return value.ValueKind switch
        {
            System.Text.Json.JsonValueKind.String => value.GetString() ?? string.Empty,
            System.Text.Json.JsonValueKind.Null => string.Empty,
            _ => value.ToString(),
        };
    }

    /// <summary>Ranges of a stored selector inside the verse text (UTF-16), empty when it matches nothing.</summary>
    public static List<Utf16Range> FragRanges(string text, string? frag)
    {
        if (FragParse(frag) is not { } sel)
        {
            return new List<Utf16Range>();
        }
        return Frag.Find(text, sel.Exact, sel.Pre, sel.Post);
    }

    /// <summary>
    /// Highlight plan of one verse for a selection (oracle chapter_renderer): the trimmed
    /// selection inside the trimmed verse text. Equal-to-verse or empty means a whole-verse
    /// record (empty frag); a located fragment is re-anchored verbatim with a 30-character
    /// pre/post window. Null when the fragment is not in the verse — the oracle writes nothing
    /// then rather than painting the wrong verse whole.
    /// </summary>
    public static string? PlanHighlightFrag(string verseTextRaw, string selection, out bool wholeVerse)
    {
        wholeVerse = false;
        string trimmed = verseTextRaw.Trim();
        string chunk = (selection ?? string.Empty).Trim();
        if (chunk.Length == 0 || trimmed.Length == 0 || string.Equals(chunk, trimmed, StringComparison.Ordinal))
        {
            wholeVerse = true;
            return string.Empty;
        }
        var ranges = Frag.Find(trimmed, chunk, string.Empty, string.Empty);
        if (ranges.Count == 0)
        {
            return null;
        }
        var r = ranges[0];
        string exact = trimmed.Substring(r.Start, r.End - r.Start);
        string pre = trimmed.Substring(Math.Max(0, r.Start - 30), Math.Min(30, r.Start));
        string post = trimmed.Substring(r.End, Math.Min(30, trimmed.Length - r.End));
        return FragJson(exact, pre, post);
    }

    /// <summary>
    /// Oracle clash test of chapter_renderer: the new highlight range must not overlap any
    /// existing highlight of the verse — a whole-verse record covers everything, a fragment is
    /// compared by its painted ranges. `frag` empty means the new record is whole-verse.
    /// </summary>
    public static bool HighlightClashes(string verseTextRaw, IReadOnlyList<UserEntry> existing, string? frag)
    {
        if (existing.Count == 0)
        {
            return false;
        }
        string trimmed = verseTextRaw.Trim();
        int s = 0, e = trimmed.Length;
        if (!string.IsNullOrEmpty(frag))
        {
            var ranges = FragRanges(trimmed, frag);
            if (ranges.Count == 0)
            {
                return true;
            }
            s = ranges[0].Start;
            e = ranges[0].End;
        }
        foreach (var entry in existing)
        {
            if (entry.Frag.Length == 0)
            {
                return true;
            }
            foreach (var r in FragRanges(trimmed, entry.Frag))
            {
                if (r.Start < e && r.End > s)
                {
                    return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// True when the record is a user-facing one (oracle bookmarks_screen real()): service
    /// records of the progress pseudo-module, the settings store and the hist-prefixed
    /// workspace/history marks stay out of every list.
    /// </summary>
    public static bool IsUserEntry(UserEntry e) =>
        !string.Equals(e.Module, "*", StringComparison.Ordinal)
        && !string.Equals(e.Module, "settings", StringComparison.Ordinal)
        && !e.Text.StartsWith("hist", StringComparison.Ordinal);

    /// <summary>
    /// Oracle list ordering of bookmarks/highlights: grouped by module id ascending,
    /// newest first inside a module.
    /// </summary>
    public static List<UserEntry> OracleOrder(IEnumerable<UserEntry> entries)
    {
        var list = new List<UserEntry>(entries);
        list.Sort(static (a, b) =>
            string.Equals(a.Module, b.Module, StringComparison.Ordinal)
                ? b.Created.CompareTo(a.Created)
                : string.CompareOrdinal(a.Module, b.Module));
        return list;
    }

    /// <summary>
    /// Highlight batches of one gesture (oracle bookmarks_screen _hlGroups): records sharing
    /// module + colour + the creation timestamp were written by one drag and collapse into
    /// one list item.
    /// </summary>
    public static List<List<UserEntry>> HighlightBatches(IEnumerable<UserEntry> entries)
    {
        var groups = new Dictionary<string, List<UserEntry>>();
        var order = new List<string>();
        foreach (var e in entries)
        {
            string key = e.Module + "\u0001" + e.Text + "\u0001" + e.Created.ToString(CultureInfo.InvariantCulture);
            if (!groups.TryGetValue(key, out var list))
            {
                list = new List<UserEntry>();
                groups[key] = list;
                order.Add(key);
            }
            list.Add(e);
        }
        var result = new List<List<UserEntry>>(order.Count);
        foreach (string key in order)
        {
            result.Add(groups[key]);
        }
        return result;
    }

    /// <summary>Tags of a tag record: comma-separated names, trimmed, empties dropped.</summary>
    public static List<string> TagNames(string? text)
    {
        var names = new List<string>();
        foreach (string part in (text ?? string.Empty).Split(','))
        {
            string name = part.Trim();
            if (name.Length > 0)
            {
                names.Add(name);
            }
        }
        return names;
    }

    /// <summary>Oracle tag write-back: cleaned comma-joined names, no spaces (reader_controller _editTags).</summary>
    public static string JoinTags(string text)
    {
        var names = TagNames(text);
        return string.Join(",", names);
    }

    /// <summary>
    /// Highlight tint over the page: the oracle paints the colour at alpha 0.45 over the
    /// paper, so the stored hex is blended towards white (light theme) or black (dark) here —
    /// AwAUI styles in this shell carry no alpha hex, and a solid swatch colour eats the text.
    /// </summary>
    public static string HighlightTint(string hex, bool dark)
    {
        if (hex.Length == 7 && hex[0] == '#'
            && int.TryParse(hex.Substring(1, 2), System.Globalization.NumberStyles.HexNumber, null, out int r)
            && int.TryParse(hex.Substring(3, 2), System.Globalization.NumberStyles.HexNumber, null, out int g)
            && int.TryParse(hex.Substring(5, 2), System.Globalization.NumberStyles.HexNumber, null, out int b))
        {
            int back = dark ? 0x17 : 0xFF;
            // 45 % colour over the page colour.
            int Mix(int c) => (int)Math.Round(c * 0.45 + back * 0.55);
            return "#" + Mix(r).ToString("X2") + Mix(g).ToString("X2") + Mix(b).ToString("X2");
        }
        return hex;
    }

    /// <summary>Control fragment of the verse: the first 40 characters of its trimmed text.</summary>
    public static string ContextOf(string verseText)
    {
        string trimmed = (verseText ?? string.Empty).Trim();
        return trimmed.Length <= 40 ? trimmed : trimmed.Substring(0, 40);
    }
}
