using System;
using System.Collections.Generic;

namespace StudyBible.Data;

/// <summary>Failure kinds of the userdata store (oracle: crates/studybible-store/src/userdata.rs UserError).</summary>
public enum UserDataErrorKind
{
    Sqlite,
    Io,
    Zip,
    BadFormat,
}

/// <summary>Userdata failure; <see cref="Kind"/> decides whether an archive was malformed vs the database.</summary>
public sealed class UserDataException : Exception
{
    public UserDataErrorKind Kind { get; }

    public UserDataException(UserDataErrorKind kind, string message, Exception? inner = null)
        : base(message, inner) => Kind = kind;
}

/// <summary>Kind of a userdata record. String forms: note, mark, hl, tag, hist.</summary>
public enum UserKind
{
    /// <summary>Note (<c>Text</c> is the note body).</summary>
    Note,
    /// <summary>Bookmark (<c>Text</c> is the caption, may be empty).</summary>
    Mark,
    /// <summary>Highlight (<c>Text</c> is the colour, e.g. yellow).</summary>
    Highlight,
    /// <summary>Verse tags (<c>Text</c> is comma separated names; one record per verse).</summary>
    Tag,
    /// <summary>Cross-cutting history item (<c>Text</c> is hist*).</summary>
    History,
}

public static class UserKindNames
{
    public static string AsString(this UserKind kind) => kind switch
    {
        UserKind.Note => "note",
        UserKind.Mark => "mark",
        UserKind.Highlight => "hl",
        UserKind.Tag => "tag",
        UserKind.History => "hist",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>serde_json form used in export archives (lowercase variant names; Highlight → highlight).</summary>
    public static string JsonString(this UserKind kind) => kind switch
    {
        UserKind.Note => "note",
        UserKind.Mark => "mark",
        UserKind.Highlight => "highlight",
        UserKind.Tag => "tag",
        UserKind.History => "hist",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    /// <summary>Parse the stored/string form; hl and highlight both map to Highlight.</summary>
    public static bool TryParse(string? s, out UserKind kind)
    {
        switch (s)
        {
            case "note": kind = UserKind.Note; return true;
            case "mark": kind = UserKind.Mark; return true;
            case "hl":
            case "highlight": kind = UserKind.Highlight; return true;
            case "tag": kind = UserKind.Tag; return true;
            case "hist":
            case "history": kind = UserKind.History; return true;
            default: kind = default; return false;
        }
    }
}

/// <summary>One userdata record: anchor = verse coordinate + module id (ADR 0004).</summary>
public sealed class UserEntry
{
    public string Id { get; set; } = "";
    /// <summary>meta.id of the module.</summary>
    public string Module { get; set; } = "";
    public UserKind Kind { get; set; }
    public string Book { get; set; } = "";
    public ushort Chapter { get; set; }
    public ushort Verse { get; set; }
    /// <summary>Note text, bookmark caption or highlight colour.</summary>
    public string Text { get; set; } = "";
    /// <summary>Control fragment of the verse text for relinking after a module update.</summary>
    public string Context { get; set; } = "";
    /// <summary>Unix milliseconds.</summary>
    public long Created { get; set; }
    public long Updated { get; set; }
    /// <summary>Unix milliseconds of deletion; 0 = live. The tombstone exists for archive merge.</summary>
    public long Deleted { get; set; }
    /// <summary>Id of the device/database where the record changed last.</summary>
    public string Device { get; set; } = "";
    /// <summary>Record revision, grows on every edit.</summary>
    public uint Rev { get; set; } = 1;
    /// <summary>Versification of the module at write time (rsc, org…); empty on schema-1 records.</summary>
    public string Vrs { get; set; } = "";
    /// <summary>meta.content_hash (else version) of the module at write time.</summary>
    public string ModuleVer { get; set; } = "";
    /// <summary>Text selector of a verse fragment {exact,pre,post} as JSON; empty = whole verse.</summary>
    public string Frag { get; set; } = "";
    /// <summary>Canonical org range of the verse; empty CanonBook = not recorded.</summary>
    public string CanonBook { get; set; } = "";
    public ushort CanonCh1 { get; set; }
    public ushort CanonV1 { get; set; }
    public ushort CanonCh2 { get; set; }
    public ushort CanonV2 { get; set; }

    public UserEntry Clone() => (UserEntry)MemberwiseClone();

    /// <summary>Field-by-field equality matching the Rust PartialEq oracle.</summary>
    public bool SameAs(UserEntry o) =>
        Id == o.Id && Module == o.Module && Kind == o.Kind && Book == o.Book &&
        Chapter == o.Chapter && Verse == o.Verse && Text == o.Text && Context == o.Context &&
        Created == o.Created && Updated == o.Updated && Deleted == o.Deleted &&
        Device == o.Device && Rev == o.Rev && Vrs == o.Vrs && ModuleVer == o.ModuleVer &&
        Frag == o.Frag && CanonBook == o.CanonBook && CanonCh1 == o.CanonCh1 &&
        CanonV1 == o.CanonV1 && CanonCh2 == o.CanonCh2 && CanonV2 == o.CanonV2;
}

/// <summary>Module-binding metadata written at record creation (question №12).</summary>
public sealed class UserBind
{
    /// <summary>meta.versification of the module.</summary>
    public string Vrs { get; set; } = "";
    /// <summary>meta.content_hash (else version).</summary>
    public string ModuleVer { get; set; } = "";
    /// <summary>Canonical org range of the anchor verse (stage А).</summary>
    public Core.VerseKey? CanonFrom { get; set; }
    public Core.VerseKey? CanonTo { get; set; }
}

/// <summary>Result of a zip import/merge.</summary>
public sealed class ImportStats
{
    public int Added { get; set; }
    public int Updated { get; set; }
    public int Skipped { get; set; }
}

/// <summary>Result of relinking records to their modules (question №12, stage Б).</summary>
public sealed class RelinkStats
{
    /// <summary>Records checked (module installed).</summary>
    public int Checked { get; set; }
    /// <summary>vrs/module_ver matched and the anchor is in place.</summary>
    public int Fresh { get; set; }
    /// <summary>Meta fields restamped (module changed, anchor confirmed by context — or missing context refilled).</summary>
    public int Stamped { get; set; }
    /// <summary>Anchor moved by context to a nearby verse (±2).</summary>
    public int Moved { get; set; }
    /// <summary>Context found nowhere — record untouched, ids here.</summary>
    public List<string> Orphaned { get; } = new();
    /// <summary>Module of the record is not installed — record skipped.</summary>
    public int Skipped { get; set; }
}

/// <summary>
/// Narrow read surface of one installed module needed by <see cref="UserData.Relink"/>.
/// Implemented over ModuleReader in the app layer; tests use fakes.
/// </summary>
public interface IRelinkModule
{
    /// <summary>meta.versification.</summary>
    string Versification { get; }

    /// <summary>meta.content_hash when present, else meta.version.</summary>
    string ModuleVer { get; }

    /// <summary>Plain text of one verse, null when the verse is absent.</summary>
    string? VerseText(Core.BookCode book, ushort chapter, ushort verse);
}
