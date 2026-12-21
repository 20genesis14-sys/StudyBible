using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using StudyBible.Core;
using StudyBible.Data;

namespace StudyBible.UI.AwAUI;

/// <summary>
/// Module file as <see cref="UserData.Relink"/> needs it: the identity of the module
/// (meta content hash, else meta version, and its versification) plus the collapsed plain
/// text of one verse of the module grid.
/// </summary>
internal sealed class ModuleRelinkSource : IRelinkModule, IDisposable
{
    private readonly ModuleReader _reader;
    private readonly ModuleMeta _meta;

    private ModuleRelinkSource(ModuleReader reader)
    {
        _reader = reader;
        _meta = reader.Meta;
    }

    /// <summary>Open the module behind <paramref name="path"/>; any open failure yields null (record skipped).</summary>
    public static ModuleRelinkSource? Open(string path, string? cacheDirectory, long? cacheBudgetBytes = null)
    {
        try
        {
            return new ModuleRelinkSource(ModuleReader.Open(path, cacheDirectory, cacheBudgetBytes));
        }
        catch (Exception e) when (e is ModuleException or IOException or InvalidDataException
            or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public string Versification => _meta.Versification;

    public string ModuleVer =>
        _meta.Raw.TryGetValue("content_hash", out var hash) && hash.Length > 0 ? hash : _meta.Version;

    public string? VerseText(BookCode book, ushort chapter, ushort verse)
    {
        if (!_reader.BookIds.TryGetValue(book.AsString(), out var bookId))
        {
            return null;
        }
        using var command = _reader.CreateQuery(
            "SELECT CAST(text AS BLOB) FROM verses WHERE book_id=?1 AND chapter=?2 AND verse=?3",
            bookId, (long)chapter, (long)verse);
        var value = command.ExecuteScalar();
        if (value is null or DBNull)
        {
            return null;
        }
        return TextTools.CollapseSpaces(ModuleReader.Utf8(value, "verses.text"));
    }

    public void Dispose() => _reader.Dispose();
}

/// <summary>Outcome of importing one .sb/.sbz file through the Library screen.</summary>
public sealed record ModuleImportResult(bool Ok, string ModuleId, string Title, bool Replaced, string Message);

/// <summary>
/// Module import of Stage 3 M7: a chosen .sb/.sbz file is copied into the modules directory,
/// its header is validated first (a broken archive leaves nothing behind and never touches the
/// source), a module of the same id is retired to <c>trash/</c> instead of being overwritten,
/// and the catalog and the user records are then re-scanned and re-linked so the module is
/// live without a restart (docs/DECISIONS.md, migration Stage 3 M7).
/// </summary>
public static class ModuleImporter
{
    /// <summary>Directory under the data root where replaced module files are retired (never deleted).</summary>
    public const string TrashFolder = "trash";

    /// <summary>Directory under the data root where an import is staged and validated first.</summary>
    public const string InboxFolder = "inbox";

    private const string ImportCacheFolder = ".import-cache";

    /// <summary>Import a local .sb/.sbz file (the desktop picker hands a plain path).</summary>
    public static Task<ModuleImportResult> ImportFileAsync(AppServices services, string sourcePath,
        ModuleImportSteps? postMove = null)
    {
        if (services is null) throw new ArgumentNullException(nameof(services));
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return Task.FromResult(new ModuleImportResult(false, string.Empty, string.Empty, false, "module: empty file path"));
        }
        string name = Path.GetFileName(sourcePath);
        return ImportAsync(services, name, () => Task.FromResult<Stream>(File.OpenRead(sourcePath)), postMove);
    }

    /// <summary>
    /// Import a module given by its display name and an open-read factory: the bytes are
    /// staged under <c>inbox/</c> first, validated by opening the module, and only a valid
    /// module reaches the modules directory. Android content URIs and the desktop picker
    /// both answer with a stream, so the two platforms share one import path.
    /// </summary>
    public static async Task<ModuleImportResult> ImportAsync(AppServices services, string name,
        Func<Task<Stream>> openRead, ModuleImportSteps? postMove = null)
    {
        if (services is null) throw new ArgumentNullException(nameof(services));
        if (openRead is null) throw new ArgumentNullException(nameof(openRead));
        var steps = postMove ?? ModuleImportSteps.Default;
        string fileName = SafeName(name);
        if (!IsModuleFileName(fileName))
        {
            return Fail("module: expected a .sb or .sbz file, got '" + (name ?? string.Empty) + "'");
        }
        string inbox = Path.Combine(services.DataDirectory, InboxFolder);
        string importCache = Path.Combine(inbox, ImportCacheFolder);
        string staging = Path.Combine(inbox, "import-" + Guid.NewGuid().ToString("N") + Path.GetExtension(fileName));
        try
        {
            Directory.CreateDirectory(inbox);
            await using (Stream input = await openRead().ConfigureAwait(false))
            await using (var output = File.Create(staging))
            {
                await input.CopyToAsync(output).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Discard(staging, importCache);
            return Fail("module: cannot read the selected file (" + e.Message + ")");
        }

        string id;
        string title;
        string kind;
        try
        {
            using var reader = ModuleReader.Open(staging, importCache, services.Settings.ModuleCacheBytes);
            id = reader.Meta.Id;
            title = reader.Meta.Title.Length > 0 ? reader.Meta.Title : id;
            kind = reader.Meta.Raw.TryGetValue("kind", out var rawKind) ? rawKind : string.Empty;
        }
        catch (Exception e) when (e is ModuleException or IOException or InvalidDataException
            or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            Discard(staging, importCache);
            return Fail("module: not a readable module (" + e.Message + ")");
        }
        Discard(null, importCache);
        // Same header the catalog scan reads: an empty or blank meta.id would land a file in
        // modules/ that ModuleCatalog.Scan reports as a failure only after the move, so it is
        // refused here, before the modules directory or trash/ is touched.
        if (string.IsNullOrWhiteSpace(id))
        {
            Discard(staging, importCache);
            return Fail("module: empty meta.id — the module catalog cannot read this file");
        }

        string modulesDirectory = Path.GetFullPath(services.ModulesDirectory);
        string target = Path.GetFullPath(Path.Combine(modulesDirectory, fileName));
        if (!string.Equals(Path.GetDirectoryName(target), modulesDirectory, StringComparison.Ordinal))
        {
            Discard(staging, importCache);
            return Fail("module: file name leaves the modules directory");
        }
        if (File.Exists(target))
        {
            // A file of this name stays only when it already is this module; anything else
            // (another module, an unreadable file) is not ours to overwrite.
            string? occupant = TryReadModuleId(target, services.Settings.ModuleCacheBytes);
            if (string.IsNullOrEmpty(occupant) || !string.Equals(occupant, id, StringComparison.Ordinal))
            {
                Discard(staging, importCache);
                return Fail("module: '" + fileName + "' already exists and belongs to another module");
            }
        }
        var duplicates = DuplicateFiles(services, modulesDirectory, id, target);
        bool replaced = duplicates.Count > 0;
        try
        {
            Directory.CreateDirectory(modulesDirectory);
            foreach (var duplicate in duplicates)
            {
                Retire(services.DataDirectory, duplicate);
            }
            File.Move(staging, target, overwrite: false);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Discard(staging, importCache);
            return Fail("module: cannot place '" + fileName + "' into the modules directory (" + e.Message + ")");
        }

        // The file is in modules/ (and a replaced copy in trash/) from here on: a failure of the
        // rescan or the relink is reported with that state spelled out, never lost to a throw.
        try
        {
            steps.Rescan(services);
        }
        catch (Exception e) when (IsPostMoveFailure(e))
        {
            return new ModuleImportResult(false, id, title, replaced,
                "module: '" + fileName + "' installed" + (replaced ? " (replaced the old copy)" : string.Empty)
                + " but the catalog rescan failed (" + e.Message + ")");
        }
        RelinkStats stats;
        try
        {
            stats = steps.Relink(services);
        }
        catch (Exception e) when (IsPostMoveFailure(e))
        {
            return new ModuleImportResult(false, id, title, replaced,
                "module: '" + fileName + "' installed" + (replaced ? " (replaced the old copy)" : string.Empty)
                + " but the record relink failed (" + e.Message + ")");
        }
        var imported = services.Catalog.Find(id);
        if (imported is null)
        {
            return new ModuleImportResult(false, id, title, false,
                "module: installed '" + fileName + "' but the catalog scan does not list it");
        }
        if (!PathsEqual(imported.Path, target))
        {
            // Something else is now the live copy of this id: report that honestly instead of
            // claiming a replacement the catalog did not take.
            return new ModuleImportResult(false, id, title, false,
                "module: '" + fileName + "' installed but the catalog now reads '"
                + Path.GetFileName(imported.Path) + "' for id '" + id + "' (installed-but-shadowed)");
        }
        string message = (replaced ? "replaced " : "installed ") + title
            + (kind.Length > 0 ? " (" + kind + ", " + id + ")" : " (" + id + ")")
            + "; records: checked " + stats.Checked.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + ", skipped " + stats.Skipped.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new ModuleImportResult(true, id, title, replaced, message);
    }

    /// <summary>
    /// Every file of the modules directory that already carries this module id: the catalog
    /// winner, any extra copy the catalog skips silently, and the target itself. All of them
    /// go to trash/ before the imported file is placed, so the new file becomes the live one
    /// and no older duplicate can win the next scan.
    /// </summary>
    private static List<string> DuplicateFiles(AppServices services, string modulesDirectory, string id,
        string target)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(string path)
        {
            string full = Path.GetFullPath(path);
            if (File.Exists(full) && seen.Add(full))
            {
                result.Add(full);
            }
        }
        if (services.Catalog.Find(id) is { } existing)
        {
            Add(existing.Path);
        }
        if (File.Exists(target))
        {
            Add(target);
        }
        if (!Directory.Exists(modulesDirectory))
        {
            return result;
        }
        var catalogPaths = new HashSet<string>(
            services.Catalog.Modules.Select(m => Path.GetFullPath(m.Path)), StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(modulesDirectory))
        {
            string full = Path.GetFullPath(path);
            if (seen.Contains(full) || !IsModuleFileName(full) || catalogPaths.Contains(full))
            {
                continue;
            }
            if (string.Equals(TryReadModuleId(full), id, StringComparison.Ordinal))
            {
                Add(full);
            }
        }
        return result;
    }

    /// <summary>
    /// Steps after the module file has been placed: the catalog re-scan and the record
    /// re-link. The defaults call <see cref="AppServices.RescanCatalog"/> and
    /// <see cref="AppServices.RelinkEntries"/>; tests hand in a throwing step to prove that a
    /// failure after the move is reported with the installed state.
    /// </summary>
    public sealed record ModuleImportSteps(Action<AppServices> Rescan, Func<AppServices, RelinkStats> Relink)
    {
        public static ModuleImportSteps Default { get; } = new(
            static services => services.RescanCatalog(),
            static services => services.RelinkEntries());
    }

    public static bool IsModuleFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }
        var extension = Path.GetExtension(name);
        return string.Equals(extension, ".sb", StringComparison.OrdinalIgnoreCase)
            || string.Equals(extension, ".sbz", StringComparison.OrdinalIgnoreCase);
    }

    private static string SafeName(string? name)
    {
        string raw = (name ?? string.Empty).Trim();
        int slash = raw.LastIndexOfAny(new[] { '/', '\\' });
        return slash >= 0 ? raw.Substring(slash + 1) : raw;
    }

    private static string? TryReadModuleId(string path, long? cacheBudgetBytes = null)
    {
        try
        {
            using var reader = ModuleReader.Open(path, null, cacheBudgetBytes);
            string id = reader.Meta.Id;
            return string.IsNullOrWhiteSpace(id) ? null : id;
        }
        catch (Exception e) when (e is ModuleException or IOException or InvalidDataException
            or UnauthorizedAccessException or System.Data.Common.DbException)
        {
            return null;
        }
    }

    /// <summary>Move a module file this import replaces into trash/ — the old file is kept, never deleted.</summary>
    private static void Retire(string dataDirectory, string path)
    {
        string trash = Path.Combine(dataDirectory, TrashFolder);
        Directory.CreateDirectory(trash);
        string name = Path.GetFileName(path);
        string retired = Path.Combine(trash,
            name + "." + DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
        File.Move(path, retired, overwrite: false);
    }

    private static bool PathsEqual(string left, string right) =>
        string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.Ordinal);

    private static void Discard(string? staging, string importCache)
    {
        if (staging is not null)
        {
            TryDeleteFile(staging);
        }
        TryDeleteDirectory(importCache);
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static bool IsPostMoveFailure(Exception e) =>
        e is ModuleException or IOException or InvalidDataException or UnauthorizedAccessException
            or System.Data.Common.DbException or InvalidOperationException or ObjectDisposedException
            or ArgumentException or NotSupportedException;

    private static ModuleImportResult Fail(string message) =>
        new(false, string.Empty, string.Empty, false, message);
}
