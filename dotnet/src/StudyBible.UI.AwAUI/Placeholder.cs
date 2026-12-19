namespace StudyBible.UI.AwAUI;

/// <summary>
/// Replaceable AwAUI shell (.awaui screens, DrawingSurface, AwAuiTextShaper).
/// Lands with the TierComposer step of Stage 1. Kept as a separate assembly so
/// the UI stays replaceable (bus factor = 1 on AwAUI).
/// </summary>
public static class UiBoundary
{
    public const string Scope = "awaui-shell-pending";
}
