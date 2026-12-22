using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Generalized reading position of the workspace stack (ADR 0019 parity with the Flutter
/// oracle <c>lib/workspace/reader_workspace.dart</c>): (kind, ref) where 'verse' is a Bible
/// verse and the pane snapshot is an open string-keyed dictionary that grows with the pane
/// model of ADR 0034 (split mode, ratio, position of the other pane ride in the snapshot).
/// </summary>
public sealed record WorkspaceLocation
{
    public const string VerseKind = "verse";

    public string Kind { get; init; } = VerseKind;
    public string Module { get; init; } = string.Empty;
    public string Book { get; init; } = string.Empty;
    public int Chapter { get; init; }
    public int Verse { get; init; }

    /// <summary>Pane snapshot at the moment of the transition (open dictionary, oracle 'pane').</summary>
    public IReadOnlyDictionary<string, string> Pane { get; init; } =
        new Dictionary<string, string>();

    public static WorkspaceLocation OfVerse(string module, string book, int chapter, int verse = 0,
        IReadOnlyDictionary<string, string>? pane = null) =>
        new() { Module = module, Book = book, Chapter = chapter, Verse = verse, Pane = pane ?? new Dictionary<string, string>() };

    /// <summary>
    /// The same position? A duplicate is not written to the stack (oracle samePlace):
    /// a repeated jump to the same place is not a transition. The 'screen' pane key takes
    /// part in the comparison exactly like the oracle.
    /// </summary>
    public bool SamePlace(WorkspaceLocation other)
    {
        if (other is null
            || !string.Equals(Kind, other.Kind, StringComparison.Ordinal)
            || !string.Equals(Module, other.Module, StringComparison.Ordinal)
            || !string.Equals(Book, other.Book, StringComparison.Ordinal)
            || Chapter != other.Chapter
            || Verse != other.Verse)
        {
            return false;
        }
        Pane.TryGetValue("screen", out var mine);
        other.Pane.TryGetValue("screen", out var theirs);
        return string.Equals(mine, theirs, StringComparison.Ordinal);
    }

    public WorkspaceLocation WithPane(IReadOnlyDictionary<string, string> pane) =>
        this with { Pane = pane };

    public void WriteJson(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteString("kind", Kind);
        writer.WriteString("module", Module);
        writer.WriteString("book", Book);
        writer.WriteNumber("ch", Chapter);
        writer.WriteNumber("v", Verse);
        if (Pane.Count > 0)
        {
            writer.WriteStartObject("pane");
            foreach (var pair in Pane.OrderBy(static p => p.Key, StringComparer.Ordinal))
            {
                writer.WriteString(pair.Key, pair.Value);
            }
            writer.WriteEndObject();
        }
        writer.WriteEndObject();
    }

    public static WorkspaceLocation? ReadJson(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            return null;
        }
        string module = element.TryGetProperty("module", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() ?? string.Empty : string.Empty;
        if (module.Length == 0)
        {
            // The oracle drops entries without a module on load.
            return null;
        }
        var pane = new Dictionary<string, string>();
        if (element.TryGetProperty("pane", out var p) && p.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in p.EnumerateObject())
            {
                if (property.Value.ValueKind == JsonValueKind.String)
                {
                    pane[property.Name] = property.Value.GetString() ?? string.Empty;
                }
            }
        }
        return new WorkspaceLocation
        {
            Kind = element.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() ?? VerseKind : VerseKind,
            Module = module,
            Book = element.TryGetProperty("book", out var b) && b.ValueKind == JsonValueKind.String ? b.GetString() ?? string.Empty : string.Empty,
            Chapter = element.TryGetProperty("ch", out var c) && c.ValueKind == JsonValueKind.Number && c.TryGetInt32(out var ch) ? ch : 0,
            Verse = element.TryGetProperty("v", out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var vv) ? vv : 0,
            Pane = pane,
        };
    }

    public override string ToString() =>
        Kind == VerseKind ? Module + ":" + Book + " " + Chapter + ":" + Verse : Kind + ":" + Module;
}

/// <summary>
/// Logical reader pane state of the workspace (ADR 0034): one position per pane — module,
/// book, chapter, verse — kept even when the pane is hidden (compact mode shows one pane at
/// a time, both positions survive) plus the link group of the synchronized scrolling
/// ('main' = linked, '' = detached, oracle linkGroup).
/// </summary>
public sealed record ReaderPaneState
{
    public string Module { get; init; } = string.Empty;
    public string Book { get; init; } = string.Empty;
    public int Chapter { get; init; } = 1;
    public int Verse { get; init; }
    public string LinkGroup { get; init; } = "main";

    public bool Linked => LinkGroup.Length > 0;

    public WorkspaceLocation ToLocation() =>
        WorkspaceLocation.OfVerse(Module, Book, Chapter, Verse);

    public void WriteJson(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteString("module", Module);
        writer.WriteString("book", Book);
        writer.WriteNumber("ch", Chapter);
        writer.WriteNumber("v", Verse);
        writer.WriteString("link", LinkGroup);
        writer.WriteEndObject();
    }

    public static ReaderPaneState ReadJson(JsonElement element)
    {
        string Text(string key, string fallback = "") =>
            element.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() ?? fallback : fallback;
        int Num(string key, int fallback) =>
            element.TryGetProperty(key, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) ? n : fallback;
        return new ReaderPaneState
        {
            Module = Text("module"),
            Book = Text("book"),
            Chapter = Num("ch", 1),
            Verse = Num("v", 0),
            LinkGroup = Text("link", "main"),
        };
    }

    public override string ToString() => Module + ":" + Book + " " + Chapter + ":" + Verse;
}

/// <summary>
/// Reading workspace (ADR 0034/0037, oracle parity <c>reader_workspace.dart</c>): the
/// back/forward transition stack bounded to 250 entries, the list of logical reader panes
/// (two), the split flag with the divider ratio and the active pane of the compact selector.
/// A pure data object — it knows nothing about widgets, screens or services; the shell owns
/// it once per process and screens read/write it through ReaderSession.
///
/// Oracle rules kept exactly:
///  - go() drops the forward tail, never writes a duplicate of the current position (but
///    refreshes its pane snapshot) and evicts the OLDEST entries past 250, cursor to the end;
///  - back()/forward() only move the cursor, never rewrite the stack;
///  - updateSnapshot() rewrites the pane snapshot of the current entry without a transition;
///  - a corrupt or absent stored document starts an empty stack (oracle: "битая запись —
///    начинаем с пустого стека").
/// </summary>
public sealed class ReaderWorkspace
{
    /// <summary>Upper bound of the short transition memory (oracle _maxEntries = 250).</summary>
    public const int MaxEntries = 250;

    /// <summary>Number of logical reader panes the comparison architecture of ADR 0034 defines.</summary>
    public const int PaneCount = 2;

    /// <summary>Stored-document schema version ('v' key of the JSON).</summary>
    public const int SchemaVersion = 1;

    public const double MinSplitRatio = 0.25;
    public const double MaxSplitRatio = 0.75;

    private readonly List<WorkspaceLocation> _stack = new();
    private int _index = -1;

    /// <summary>Raised after every mutation the oracle notifies (go/back/forward/snapshot/panes).</summary>
    public event Action? Changed;

    /// <summary>Current cursor position; null when the workspace has not been opened yet.</summary>
    public WorkspaceLocation? Current => _index >= 0 ? _stack[_index] : null;

    public bool CanBack => _index > 0;
    public bool CanForward => _index >= 0 && _index < _stack.Count - 1;

    /// <summary>Stack depth for diagnostics and the future history panel (oracle 'depth').</summary>
    public int Depth => _stack.Count;
    public int Index => _index;

    /// <summary>Logical panes; both positions are kept even when a pane is hidden (ADR 0034).</summary>
    public List<ReaderPaneState> Panes { get; } = new()
    {
        new ReaderPaneState(),
        new ReaderPaneState(),
    };

    /// <summary>Two panes mode: side by side on a wide window, one visible + selector on a narrow one.</summary>
    public bool Split { get; private set; }

    /// <summary>Share of width the first pane takes in split mode, clamped to 0.25–0.75 (oracle 250–750‰).</summary>
    public double SplitRatio { get; private set; } = 0.5;

    /// <summary>Pane the compact selector shows and the synchronization follows (oracle activePane).</summary>
    public int ActivePane { get; private set; }

    /// <summary>Both panes are in one link group (oracle _linked).</summary>
    public bool Linked =>
        Panes.Count >= PaneCount && Panes[0].LinkGroup.Length > 0 && Panes[0].LinkGroup == Panes[1].LinkGroup;

    /// <summary>Record a transition to [loc]. Oracle go(): forward tail cut, no duplicate, cap 250.</summary>
    public void Go(WorkspaceLocation loc)
    {
        if (loc is null)
        {
            throw new ArgumentNullException(nameof(loc));
        }
        if (Current?.SamePlace(loc) == true)
        {
            // Same position — but the pane snapshot may have changed (a compare-mode switch in
            // place). Refresh it without writing a transition, exactly like the oracle.
            _stack[_index] = loc;
            Notify();
            return;
        }
        if (CanForward)
        {
            _stack.RemoveRange(_index + 1, _stack.Count - _index - 1);
        }
        _stack.Add(loc);
        _index = _stack.Count - 1;
        if (_stack.Count > MaxEntries)
        {
            // Eviction: the OLDEST entries leave, the cursor lands on the newest — oracle
            // removeRange(0, len - max) + index = len - 1.
            _stack.RemoveRange(0, _stack.Count - MaxEntries);
            _index = _stack.Count - 1;
        }
        Notify();
    }

    /// <summary>Step back: the position returned to, or null when the stack is exhausted (oracle back()).</summary>
    public WorkspaceLocation? Back()
    {
        if (!CanBack)
        {
            return null;
        }
        _index--;
        Notify();
        return Current;
    }

    /// <summary>Step forward after <see cref="Back"/> (oracle forward()).</summary>
    public WorkspaceLocation? Forward()
    {
        if (!CanForward)
        {
            return null;
        }
        _index++;
        Notify();
        return Current;
    }

    /// <summary>Refresh the pane snapshot of the current entry without a transition (oracle updateSnapshot).</summary>
    public void UpdateSnapshot(IReadOnlyDictionary<string, string> pane)
    {
        if (_index < 0)
        {
            return;
        }
        _stack[_index] = _stack[_index].WithPane(pane);
        Notify();
    }

    /// <summary>Write the position of one pane; the other pane is untouched (positions of both survive).</summary>
    public void SetPanePosition(int pane, string module, string book, int chapter, int verse)
    {
        CheckPane(pane);
        Panes[pane] = Panes[pane] with { Module = module, Book = book, Chapter = chapter, Verse = verse };
        Notify();
    }

    public void SetPaneLinkGroup(int pane, string linkGroup)
    {
        CheckPane(pane);
        Panes[pane] = Panes[pane] with { LinkGroup = linkGroup ?? string.Empty };
        Notify();
    }

    public void SetSplit(bool split)
    {
        if (Split == split)
        {
            return;
        }
        Split = split;
        Notify();
    }

    public void SetSplitRatio(double ratio)
    {
        double clamped = Math.Clamp(ratio, MinSplitRatio, MaxSplitRatio);
        if (Math.Abs(clamped - SplitRatio) < 1e-9)
        {
            return;
        }
        SplitRatio = clamped;
        Notify();
    }

    public void SetActivePane(int pane)
    {
        CheckPane(pane);
        if (ActivePane == pane)
        {
            return;
        }
        ActivePane = pane;
        Notify();
    }

    private static void CheckPane(int pane)
    {
        if (pane < 0 || pane >= PaneCount)
        {
            throw new ArgumentOutOfRangeException(nameof(pane), pane, "workspace panes are 0.." + (PaneCount - 1));
        }
    }

    private void Notify() => Changed?.Invoke();

    /// <summary>Versioned JSON document: the stack, the cursor, the panes and the split state.</summary>
    public string Serialize()
    {
        using var stream = new System.IO.MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteNumber("v", SchemaVersion);
            writer.WriteNumber("index", _index);
            writer.WriteStartArray("stack");
            foreach (var location in _stack)
            {
                location.WriteJson(writer);
            }
            writer.WriteEndArray();
            writer.WriteStartArray("panes");
            foreach (var pane in Panes)
            {
                pane.WriteJson(writer);
            }
            writer.WriteEndArray();
            writer.WriteBoolean("split", Split);
            writer.WriteNumber("ratio", SplitRatio);
            writer.WriteNumber("active", ActivePane);
            writer.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>
    /// Parse a stored document. Corrupt JSON, a missing module in an entry and an
    /// out-of-range cursor all degrade exactly like the oracle: entries without a module
    /// drop out, the list trims to the newest 250, the cursor clamps into range, and a
    /// broken document yields an empty workspace instead of an exception.
    /// </summary>
    public static ReaderWorkspace Deserialize(string? json)
    {
        var workspace = new ReaderWorkspace();
        if (string.IsNullOrEmpty(json))
        {
            return workspace;
        }
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return workspace;
            }
            if (root.TryGetProperty("stack", out var stack) && stack.ValueKind == JsonValueKind.Array)
            {
                foreach (var element in stack.EnumerateArray())
                {
                    if (WorkspaceLocation.ReadJson(element) is { } location)
                    {
                        workspace._stack.Add(location);
                    }
                }
                if (workspace._stack.Count > MaxEntries)
                {
                    workspace._stack.RemoveRange(0, workspace._stack.Count - MaxEntries);
                }
            }
            int index = root.TryGetProperty("index", out var ix) && ix.ValueKind == JsonValueKind.Number && ix.TryGetInt32(out var i)
                ? i
                : workspace._stack.Count - 1;
            workspace._index = Math.Clamp(index, -1, workspace._stack.Count - 1);
            if (root.TryGetProperty("panes", out var panes) && panes.ValueKind == JsonValueKind.Array)
            {
                int slot = 0;
                foreach (var element in panes.EnumerateArray())
                {
                    if (slot >= PaneCount)
                    {
                        break;
                    }
                    if (element.ValueKind == JsonValueKind.Object)
                    {
                        workspace.Panes[slot] = ReaderPaneState.ReadJson(element);
                        slot++;
                    }
                }
            }
            if (root.TryGetProperty("split", out var split) && split.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                workspace.Split = split.GetBoolean();
            }
            if (root.TryGetProperty("ratio", out var ratio) && ratio.ValueKind == JsonValueKind.Number && ratio.TryGetDouble(out var r))
            {
                workspace.SplitRatio = Math.Clamp(r, MinSplitRatio, MaxSplitRatio);
            }
            if (root.TryGetProperty("active", out var active) && active.ValueKind == JsonValueKind.Number && active.TryGetInt32(out var a))
            {
                workspace.ActivePane = Math.Clamp(a, 0, PaneCount - 1);
            }
        }
        catch (JsonException)
        {
            return new ReaderWorkspace();
        }
        return workspace;
    }
}
