namespace StudyBible.Data;

/// <summary>
/// Storage adapters (SQLite v1, .sb/.sbz, userdata.db) live here. This assembly
/// is the only one allowed to reference Microsoft.Data.Sqlite — enforced by
/// architecture tests.
/// </summary>
public static class DataBoundary
{
    public const string Scope = "sqlite-v1-module-reader";
}
