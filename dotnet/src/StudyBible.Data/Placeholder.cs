namespace StudyBible.Data;

/// <summary>
/// Storage adapters (SQLite v1, .sb/.sbz, userdata.db) land here in the Stage 1
/// smoke slice (arch doc §4 step 4). This assembly is the only one allowed to
/// reference Microsoft.Data.Sqlite — enforced by architecture tests.
/// </summary>
public static class DataBoundary
{
    public const string Scope = "sqlite-v1-adapters-pending";
}
