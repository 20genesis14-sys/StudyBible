using System;
using System.Collections.Generic;

namespace StudyBible.Core;

/// <summary>Module metadata of a .sb/.sbz module (meta table, schema v1).</summary>
public sealed record ModuleMeta(
    string Id,
    string Title,
    string Language,
    string Direction,
    string Versification,
    string NameProfile,
    string BookOrder,
    string Version,
    IReadOnlyList<string> Required,
    IReadOnlyDictionary<string, string> Raw);

/// <summary>
/// Narrow read-only boundary over a module file: metadata and chapter assembly.
/// Implementations live in StudyBible.Data; app code programs against this interface only.
/// </summary>
public interface IModuleReader : IDisposable
{
    ModuleMeta Meta { get; }

    /// <summary>Book code → SQLite book_id of every book in the module.</summary>
    IReadOnlyDictionary<string, long> BookIds { get; }

    bool HasSpanPack { get; }

    bool HasEmbeddedFts { get; }

    /// <summary>Reassembled reading flow of one chapter, or null when the book/chapter is absent.</summary>
    Chapter? ReadChapter(string bookCode, ushort chapter);
}
