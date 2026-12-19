namespace StudyBible.App;

/// <summary>
/// Vertical feature slices (Reader, Search, Notes, …), workspace state and the
/// contribution registry live here. Zero references to AwAUI — enforced by
/// architecture tests. Filled in when the UI shell is ported.
/// </summary>
public static class AppBoundary
{
    public const string Scope = "vertical-slices-pending";
}
