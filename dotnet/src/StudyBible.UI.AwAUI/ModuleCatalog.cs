using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StudyBible.Core;
using StudyBible.Data;

namespace StudyBible.UI.AwAUI;

/// <summary>Well-known data locations of the reader (env first, then the home default).</summary>
public static class AppPaths
{
    public const string DataEnvVar = "STUDYBIBLE_DATA";
    public const string ModulesFolder = "modules";
    public const string UserDataFile = "userdata.db";

    /// <summary>
    /// Data directory: an explicit path, else STUDYBIBLE_DATA, else ~/StudyBible-data.
    /// Same resolution the Flutter app uses (native_bridge_io.dart dataDir).
    /// </summary>
    public static string DataDirectory(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return Path.GetFullPath(explicitPath);
        }
        var env = Environment.GetEnvironmentVariable(DataEnvVar);
        if (!string.IsNullOrWhiteSpace(env))
        {
            return Path.GetFullPath(env);
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrEmpty(home))
        {
            home = Environment.CurrentDirectory;
        }
        return Path.GetFullPath(Path.Combine(home, "StudyBible-data"));
    }

    public static string ModulesDirectory(string dataDirectory) => Path.Combine(dataDirectory, ModulesFolder);

    public static string UserDataPath(string dataDirectory) => Path.Combine(dataDirectory, UserDataFile);
}

/// <summary>
/// One book of a module as Home/Books shows it; <see cref="ChapterCount"/> is the number of
/// chapters the module really carries for the book, or the versification's when it carries none
/// (0 when the versification is unknown too).
/// </summary>
public sealed record CatalogBook(string Code, string Title, int Order, int ChapterCount);

/// <summary>
/// One scanned module: meta plus the books it actually carries, ready for Home/Books.
/// <see cref="Kind"/> is the module's meta <c>kind</c> ("bible", "layer", "interlinear",
/// "dictionary", "commentary", "knowledge"), empty when the file carries none — the
/// translations block shows <c>bible</c> modules only (Stage 3 M3).
/// </summary>
public sealed record CatalogModule(
    string Id,
    string Title,
    string Language,
    string Direction,
    string Versification,
    string Version,
    string Path,
    IReadOnlyList<CatalogBook> Books,
    string Kind = "")
{
    public int BookCount => Books.Count;

    /// <summary>Chapters over all books of the module (0 where the module and the versification know none).</summary>
    public int ChapterCount => Books.Sum(b => b.ChapterCount);
}

/// <summary>A module file the scan could not open; reported, never thrown.</summary>
public sealed record CatalogFailure(string Path, string Message);

/// <summary>
/// Module catalog scan: opens every .sb/.sbz of the modules directory, reads ModuleMeta and
/// Books and reports unreadable files as failures. Plain .sb files are opened first and win
/// over a .sbz of the same module id, so a directory holding both does not unpack the
/// compressed copy. Order of the result does not depend on the file system: modules sort by
/// id, books keep module order, failures sort by path.
/// </summary>
public sealed class ModuleCatalog
{
    private ModuleCatalog(IReadOnlyList<CatalogModule> modules, IReadOnlyList<CatalogFailure> failures, string modulesDirectory)
    {
        Modules = modules;
        Failures = failures;
        ModulesDirectory = modulesDirectory;
    }

    public IReadOnlyList<CatalogModule> Modules { get; }
    public IReadOnlyList<CatalogFailure> Failures { get; }
    public string ModulesDirectory { get; }

    public CatalogModule? Find(string? id) =>
        string.IsNullOrEmpty(id) ? null : Modules.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal));

    /// <summary>
    /// Scan a modules directory. A missing directory yields an empty catalog, not an error.
    /// <paramref name="cacheBudgetBytes"/> is the disk budget each open applies to the unpacked cache.
    /// </summary>
    public static ModuleCatalog Scan(string modulesDirectory, string? cacheDirectory = null, long? cacheBudgetBytes = null)
    {
        var root = Path.GetFullPath(modulesDirectory);
        if (!Directory.Exists(root))
        {
            return new ModuleCatalog(Array.Empty<CatalogModule>(), Array.Empty<CatalogFailure>(), root);
        }
        var files = Directory.EnumerateFiles(root)
            .Where(static p =>
            {
                var ext = Path.GetExtension(p);
                return string.Equals(ext, ".sb", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ext, ".sbz", StringComparison.OrdinalIgnoreCase);
            })
            .OrderBy(static p => string.Equals(Path.GetExtension(p), ".sbz", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenBy(static p => p, StringComparer.Ordinal)
            .ToList();

        var modules = new List<CatalogModule>();
        var failures = new List<CatalogFailure>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var path in files)
        {
            try
            {
                using var reader = ModuleReader.Open(path, cacheDirectory, cacheBudgetBytes);
                var meta = reader.Meta;
                if (string.IsNullOrEmpty(meta.Id))
                {
                    failures.Add(new CatalogFailure(path, "module: empty meta.id"));
                    continue;
                }
                if (!seen.Add(meta.Id))
                {
                    continue;
                }
                var versification = Versification.Builtin(meta.Versification);
                var books = new List<CatalogBook>(reader.Books.Count);
                foreach (var book in reader.Books)
                {
                    var chapters = reader.HasChapterListing
                        ? reader.Chapters(book.Code).Count
                        : versification is not null && BookCode.TryCreate(book.Code, out var code)
                            && versification.ChapterCount(code) is { } count
                            ? count
                            : 0;
                    books.Add(new CatalogBook(book.Code, book.Title, (int)book.Order, chapters));
                }
                modules.Add(new CatalogModule(meta.Id, meta.Title, meta.Language, meta.Direction,
                    meta.Versification, meta.Version, path, books,
                    meta.Raw.TryGetValue("kind", out var kind) ? kind : string.Empty));
            }
            catch (Exception e) when (e is ModuleException or IOException or InvalidDataException
                or UnauthorizedAccessException)
            {
                failures.Add(new CatalogFailure(path, e.Message));
            }
        }
        modules.Sort(static (x, y) => string.CompareOrdinal(x.Id, y.Id));
        failures.Sort(static (x, y) => string.CompareOrdinal(x.Path, y.Path));
        return new ModuleCatalog(modules, failures, root);
    }
}
