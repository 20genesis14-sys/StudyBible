namespace StudyBible.AppHost;

// Reader shell styling: one stylesheet for the rail and the routed pages. Colours come
// from the Fluent theme variables so light/dark switch without touching these rules.
internal static class ShellStyles
{
    public const string Css = """
        .app-shell {
            display: flex;
            width: 100%;
            height: 100%;
            background: var(--aw-bg);
            color: var(--aw-text);
            font-family: var(--aw-font-family);
            font-size: var(--aw-font-size);
        }
        .nav-rail {
            width: 212px;
            padding: 16px 12px;
            display: flex;
            flex-direction: column;
            gap: 4px;
            background: var(--aw-surface);
            border-right: 1px solid var(--aw-border);
        }
        .brand {
            font-size: 15px;
            font-weight: 700;
            padding: 6px 10px 14px 10px;
        }
        .nav-item {
            padding: 10px 12px;
            border-radius: 8px;
            font-size: 14px;
            cursor: pointer;
        }
        .nav-item.active {
            background: var(--aw-accent);
            color: var(--aw-accent-text);
            font-weight: 600;
        }
        .nav-footer {
            margin-top: auto;
            padding-top: 12px;
            border-top: 1px solid var(--aw-border);
            display: flex;
            flex-direction: column;
            gap: 6px;
        }
        .chip {
            padding: 8px 10px;
            border-radius: 8px;
            border: 1px solid var(--aw-border);
            font-size: 13px;
            cursor: pointer;
        }
        .nav-content {
            flex: 1;
            min-width: 0;
            padding: 24px 32px;
            display: flex;
            flex-direction: column;
            gap: 16px;
            overflow: auto;
        }
        .page {
            display: flex;
            flex-direction: column;
            gap: 14px;
        }
        .page-title {
            font-size: 22px;
            font-weight: 600;
        }
        .page-subtitle {
            font-size: 13px;
            color: var(--aw-text-muted);
        }
        .card {
            display: flex;
            flex-direction: column;
            gap: 10px;
            padding: 18px;
            background: var(--aw-surface);
            border: 1px solid var(--aw-border);
            border-radius: 10px;
        }
        .card-title {
            font-size: 16px;
            font-weight: 600;
        }
        .muted {
            font-size: 13px;
            color: var(--aw-text-muted);
        }
        .row {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 8px;
        }
        .pill {
            padding: 4px 10px;
            border-radius: 6px;
            border: 1px solid var(--aw-border);
            font-size: 13px;
            cursor: pointer;
        }
        .pill.active {
            background: var(--aw-accent);
            color: var(--aw-accent-text);
        }
        """;
}
