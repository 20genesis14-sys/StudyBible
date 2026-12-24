namespace StudyBible.AppHost;

// Reader shell styling: one stylesheet for the rail and the routed pages. The rail keeps the
// Fluent theme variables; the reader screens (Stage 3 M3) use the reader palette under the
// --sb-* names, switched by the sb-light / sb-dark class the shell puts on the window root.
// Sizes follow the design tokens: page padding 16, gaps 12, radius 10-12, body 19 x fontScale.
internal static class ShellStyles
{
    public const string Css = """
        .app-shell {
            display: flex;
            flex: 1;
            width: 100%;
            height: 100%;
            min-height: 100%;
            box-sizing: border-box;
            --sb-bar: 0px;
            /* Android status bar / navigation bar insets; zero on desktop. */
            padding-top: env(safe-area-inset-top, 0px);
            padding-bottom: env(safe-area-inset-bottom, 0px);
            padding-left: env(safe-area-inset-left, 0px);
            padding-right: env(safe-area-inset-right, 0px);
            background: var(--aw-bg);
            color: var(--aw-text);
            font-family: var(--aw-font-family);
            font-size: var(--aw-font-size);
        }
        .sb-light {
            --sb-bg: #F3EDDE;
            --sb-surface: #FBF6EA;
            --sb-border: #E3D8C2;
            --sb-text: #2B2520;
            --sb-muted: #7C6F5E;
            --sb-accent: #9E2A20;
            --sb-accent-text: #FBF6EA;
            --sb-old: #E7DBC0;
            --sb-new: #EAD3CB;
        }
        .sb-dark {
            --sb-bg: #232326;
            --sb-surface: #2E2E33;
            --sb-border: #3F3F46;
            --sb-text: #E8E6E0;
            --sb-muted: #9CA0A8;
            --sb-accent: #E0705C;
            --sb-accent-text: #232326;
            --sb-old: #35342F;
            --sb-new: #3A3230;
        }
        .app-shell.narrow {
            flex-direction: column;
            --sb-bar: 40px;
        }
        .nav-rail {
            width: 212px;
            height: 100%;
            min-height: 0;
            box-sizing: border-box;
            padding: 16px 12px;
            display: flex;
            flex-direction: column;
            align-items: stretch;
            gap: 4px;
            overflow-y: auto;
            background: var(--aw-surface);
            border-right: 1px solid var(--aw-border);
        }
        /* Short landscape window: the rail tightens before it has to scroll (all destinations
           and the footer stay on screen at a 360px-tall window). */
        @media (max-height: 460px) {
            .nav-rail {
                padding: 6px 8px;
                gap: 1px;
            }
            .nav-rail .brand {
                padding: 2px 6px 4px 6px;
                font-size: 13px;
            }
            .nav-rail .nav-item {
                padding: 5px 8px;
            }
            .nav-rail .nav-footer {
                padding-top: 4px;
                gap: 3px;
            }
            .nav-rail .chip {
                padding: 4px 6px;
            }
        }
        .app-shell.wide .nav-bar {
            display: none;
        }
        .app-shell.narrow .nav-rail {
            display: none;
        }
        .nav-bar {
            height: 40px;
            box-sizing: border-box;
            flex-shrink: 0;
            display: flex;
            flex-direction: row;
            align-items: stretch;
            gap: 2px;
            padding: 4px 2px;
            background: var(--aw-surface);
            border-top: 1px solid var(--aw-border);
        }
        /* Six destinations share the full phone width, so the labels run one step smaller than
           the 14px rail items; at 360px they fit inside their items with room to spare, and a
           narrower phone drops one more step rather than clipping. */
        .nav-bar .nav-item {
            flex: 1;
            min-width: 0;
            padding: 8px 1px;
            font-size: 9px;
            text-align: center;
            white-space: nowrap;
            overflow: hidden;
        }
        @media (max-width: 340px) {
            .nav-bar .nav-item {
                font-size: 8px;
            }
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
            flex-shrink: 0;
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
        .router-view,
        .outlet {
            flex: 1;
            min-width: 0;
            min-height: 0;
            height: 100%;
            display: flex;
            flex-direction: column;
            align-items: stretch;
        }
        .router-view {
            width: 100%;
            height: 100%;
        }
        .nav-content {
            flex: 1;
            min-width: 0;
            height: 100%;
            display: flex;
            flex-direction: column;
            align-items: stretch;
        }
        .page,
        .sb-page {
            flex: 1;
            min-height: 0;
            height: calc(var(--sb-vh, 100vh) - var(--sb-bar, 0px) - env(safe-area-inset-top, 0px)
                - env(safe-area-inset-bottom, 0px));
            align-self: stretch;
            overflow: auto;
            padding: 16px;
            display: flex;
            flex-direction: column;
            gap: 12px;
        }
        .sb-page {
            background: var(--sb-bg);
            color: var(--sb-text);
        }
        .page-title {
            font-size: 22px;
            font-weight: 600;
        }
        .page-subtitle {
            font-size: 13px;
            color: var(--aw-text-muted);
        }
        .card,
        .sb-card {
            display: flex;
            flex-direction: column;
            gap: 10px;
            padding: 16px;
            background: var(--aw-surface);
            border: 1px solid var(--aw-border);
            border-radius: 10px;
        }
        .sb-card {
            background: var(--sb-surface);
            border-color: var(--sb-border);
            border-radius: 12px;
        }
        .card-title {
            font-size: 16px;
            font-weight: 600;
        }
        .sb-card-label {
            font-size: 13px;
            color: var(--sb-muted);
        }
        .muted {
            font-size: 13px;
            color: var(--aw-text-muted);
        }
        .sb-muted {
            font-size: 13px;
            color: var(--sb-muted);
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
        .sb-topbar {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 12px;
        }
        .sb-search {
            flex: 1;
            min-width: 0;
            height: 42px;
            padding: 0 14px;
            display: flex;
            flex-direction: row;
            align-items: center;
            border-radius: 10px;
            background: var(--sb-surface);
            border: 1px solid var(--sb-border);
        }
        .sb-search-text {
            font-size: 14px;
            color: var(--sb-muted);
        }
        .sb-icon-button {
            width: 44px;
            height: 44px;
            flex-shrink: 0;
            display: flex;
            align-items: center;
            justify-content: center;
            border-radius: 10px;
            color: var(--sb-text);
            cursor: pointer;
        }
        .sb-header {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 12px;
        }
        .sb-header-text {
            flex: 1;
            min-width: 0;
            display: flex;
            flex-direction: column;
            gap: 2px;
        }
        .sb-title {
            font-size: 19px;
            font-weight: 800;
            line-height: 1.3;
        }
        .sb-subtitle {
            font-size: 13px;
            color: var(--sb-muted);
        }
        .sb-continue {
            flex-direction: row;
            align-items: center;
            gap: 12px;
            cursor: pointer;
        }
        .sb-play {
            width: 40px;
            height: 40px;
            flex-shrink: 0;
            display: flex;
            align-items: center;
            justify-content: center;
            border-radius: 20px;
            background: var(--sb-accent);
            color: var(--sb-accent-text);
        }
        .sb-continue-text {
            flex: 1;
            min-width: 0;
            display: flex;
            flex-direction: column;
            gap: 2px;
        }
        .sb-continue-title {
            font-size: 20px;
            font-weight: 600;
            line-height: 1.25;
        }
        .sb-translation {
            padding: 8px 10px;
            border-radius: 10px;
            justify-content: space-between;
            border: 1px solid var(--sb-border);
            cursor: pointer;
        }
        .sb-translation.active {
            border-color: var(--sb-accent);
        }
        .sb-row-title {
            flex: 1;
            min-width: 0;
            font-size: 14px;
            color: var(--sb-text);
        }
        .sb-translation.active .sb-row-title {
            color: var(--sb-accent);
            font-weight: 600;
        }
        .sb-tools {
            display: flex;
            flex-direction: row;
            gap: 12px;
        }
        .sb-tool {
            flex: 1;
            min-width: 0;
            padding: 12px;
            display: flex;
            flex-direction: column;
            gap: 4px;
            border-radius: 12px;
            border: 1px solid var(--sb-border);
            cursor: pointer;
        }
        .sb-tool-title {
            font-size: 15px;
            font-weight: 600;
        }
        .sb-section {
            display: flex;
            flex-direction: column;
            gap: 8px;
        }
        .sb-section-label {
            font-size: 15px;
            font-weight: 600;
            color: var(--sb-text);
        }
        /* The repeaters are Plain (open question 92, AwAUI 0.3.10+) — the Fluent frame and
           item row chrome are off upstream; what remains here is the tile-wall layout. */
        .sb-page .sb-book-grid,
        .sb-page .sb-chapter-grid {
            flex: 1;
            min-height: 220px;
        }
        .sb-page .sb-book-grid [part="item"],
        .sb-page .sb-chapter-grid [part="item"] {
            display: flex;
            align-items: stretch;
        }
        .sb-book {
            flex: 1;
            align-self: stretch;
            width: 100%;
            height: 100%;
            display: flex;
            flex-direction: column;
            align-items: center;
            justify-content: center;
            gap: 2px;
            padding: 6px;
            border-radius: 10px;
            border: 1px solid var(--sb-border);
            cursor: pointer;
        }
        .sb-book-old {
            background: var(--sb-old);
        }
        .sb-book-new {
            background: var(--sb-new);
        }
        .sb-book-name {
            font-size: 13px;
            font-weight: 600;
            text-align: center;
            line-height: 1.2;
            color: var(--sb-text);
        }
        .sb-book-chapters {
            font-size: 11px;
            color: var(--sb-muted);
        }
        .sb-page .sb-chapter-grid {
            min-height: 240px;
        }
        .sb-chapter {
            flex: 1;
            align-self: stretch;
            width: 100%;
            height: 100%;
            display: flex;
            align-items: center;
            justify-content: center;
            border-radius: 10px;
            border: 1px solid var(--sb-border);
            background: var(--sb-surface);
            cursor: pointer;
        }
        .sb-chapter.active {
            background: var(--sb-accent);
            border-color: var(--sb-accent);
        }
        .sb-chapter-text {
            font-size: 16px;
            color: var(--sb-text);
        }
        .sb-chapter.active .sb-chapter-text {
            color: var(--sb-accent-text);
            font-weight: 700;
        }
        /* Reading screen (Stage 3 M4): the header stays 56 px, the swipe panel under it
           takes the rest of the shell height and holds the virtualized verse feed. */
        .sb-reading {
            height: calc(var(--sb-vh, 100vh) - var(--sb-bar, 0px) - env(safe-area-inset-top, 0px)
                - env(safe-area-inset-bottom, 0px));
            box-sizing: border-box;
            position: relative;
            display: flex;
            flex-direction: column;
            overflow: hidden;
            background: var(--sb-bg);
            color: var(--sb-text);
        }
        .sb-reading .sb-header {
            height: 56px;
            flex-shrink: 0;
            box-sizing: border-box;
            padding: 0 8px;
        }
        .sb-swipe {
            height: calc(var(--sb-vh, 100vh) - var(--sb-bar, 0px) - env(safe-area-inset-top, 0px)
                - env(safe-area-inset-bottom, 0px) - 56px);
            flex-shrink: 0;
            box-sizing: border-box;
            position: relative;
            /* No text selection in the swipe zone yet: the pan recognizer owns horizontal
               drags. Drag selection is a desktop M5 item (open question 89). */
            user-select: none;
        }
        /* Plain repeater as well (open question 92): the verse feed is a scrolling list
           whose rows size to their text; only the fill and block layout stays here. */
        .sb-reading .sb-verses {
            width: 100%;
            height: 100%;
            box-sizing: border-box;
        }
        .sb-reading .sb-verses [part="item"] {
            display: block;
        }
        .sb-line {
            width: 100%;
            box-sizing: border-box;
            padding: 0 48px;
        }
        .sb-line.narrow {
            padding: 0 16px;
        }
        .sb-line.narrow .sb-reading-heading {
            padding: 12px 0 12px 0;
        }
        .sb-reading-heading {
            width: 100%;
            max-width: 720px;
            margin-inline: auto;
            box-sizing: border-box;
            padding: 20px 0 10px 0;
            display: flex;
            flex-direction: column;
            gap: 2px;
        }
        .sb-reading-title {
            font-weight: 800;
            line-height: 1.25;
            color: var(--sb-text);
        }
        .sb-reading-chapter {
            font-size: 13px;
            color: var(--sb-muted);
        }
        .sb-verse {
            width: 100%;
            max-width: 720px;
            margin-inline: auto;
            box-sizing: border-box;
            padding: 6px 0;
            display: flex;
            flex-direction: row;
            align-items: flex-start;
            gap: 10px;
            cursor: pointer;
        }
        .sb-verse-num {
            width: 24px;
            flex-shrink: 0;
            padding-top: 5px;
            font-size: 11px;
            line-height: 1.3;
            color: var(--sb-muted);
        }
        .sb-verse-text {
            flex: 1;
            min-width: 0;
            color: var(--sb-text);
        }
        /* Study mode (Stage 3 M5): the header gains the Reading / Study switch, the body splits
           into the feed and the verse panel, and the verse text becomes selectable on desktop.
           The margins, verse numbers and the heading keep user-select: none, so a drag there
           still starts the chapter swipe instead of a selection. Footnote markers stay inside
           the selectable inline flow: AwAUI 0.3.4 needs that flow intact for touch handles. */
        .sb-mode-switch {
            display: flex;
            flex-direction: row;
            gap: 6px;
            flex-shrink: 0;
        }
        /* The interlinear switch: a 40 px tap target of its own in the reading chrome; on a
           narrow window it sits in a 40 px row above the feed (no room for a third pill in the
           360 px header row). */
        .sb-mode-switch.narrow .pill {
            padding: 4px 8px;
            font-size: 12px;
        }
        .sb-interlinear-toggle {
            min-height: 40px;
            box-sizing: border-box;
            display: flex;
            align-items: center;
            padding: 0 12px;
            white-space: nowrap;
        }
        .sb-int-bar {
            display: flex;
            flex-direction: row;
            align-items: center;
            justify-content: flex-end;
            height: 40px;
            flex-shrink: 0;
            box-sizing: border-box;
            padding: 0 16px;
            background: var(--sb-bg);
        }
        /* Interlinear verses (Stage 3 M6 integration): one row per verse of the feed, the
           drawn surface of the verse at the width the composer laid it out for (inline
           width/height from the screen). No transform and no padding of its own: the painter
           converts a tap from the window with the surface rect alone, and the row keeps the
           text rows' line box around it. */
        .sb-interlinear {
            margin-inline: auto;
            padding: 8px 0;
            min-height: 40px;
            box-sizing: content-box;
            user-select: none;
        }
        /* Word card of a tapped original word: an absolute node of the reading screen at the
           bottom, a bottom sheet on a narrow window, a centred card on a wide one. */
        .sb-word-anchor {
            position: absolute;
            left: 0;
            right: 0;
            bottom: 12px;
            display: flex;
            flex-direction: row;
            justify-content: center;
            box-sizing: border-box;
            padding: 0 12px;
        }
        .sb-word-card {
            width: 100%;
            max-width: 520px;
            box-sizing: border-box;
            padding: 8px 16px 16px 16px;
            display: flex;
            flex-direction: column;
            gap: 6px;
            border-radius: 14px;
            background: var(--sb-surface);
            border: 1px solid var(--sb-border);
            color: var(--sb-text);
        }
        .sb-word-head {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 8px;
        }
        .sb-word-ref {
            flex: 1;
            min-width: 0;
            font-size: 13px;
            color: var(--sb-muted);
        }
        .sb-word-close {
            width: 44px;
            height: 44px;
            flex-shrink: 0;
            display: flex;
            align-items: center;
            justify-content: center;
            border-radius: 10px;
            font-size: 20px;
            color: var(--sb-text);
            cursor: pointer;
            user-select: none;
        }
        .sb-word-original {
            color: var(--sb-accent);
        }
        .sb-word-original.rtl {
            text-align: right;
            direction: rtl;
        }
        .sb-word-field {
            display: flex;
            flex-direction: row;
            align-items: baseline;
            gap: 8px;
        }
        .sb-word-label {
            width: 92px;
            flex-shrink: 0;
            font-size: 11px;
            color: var(--sb-muted);
        }
        .sb-word-value {
            flex: 1;
            min-width: 0;
            font-size: 14px;
            color: var(--sb-text);
        }
        .sb-word-translation {
            color: var(--sb-text);
        }
        .sb-reading.study .sb-swipe {
            user-select: text;
        }
        .sb-reading.study .sb-verse-num,
        .sb-reading.study .sb-reading-heading {
            user-select: none;
        }
        .sb-reading.study .sb-verse {
            border-left: 2px solid var(--sb-border);
            padding-left: 10px;
        }
        .sb-reading.study .sb-verse.active {
            border-left-color: var(--sb-accent);
        }
        .sb-note-mark {
            display: inline-block;
            padding: 0 4px 8px 4px;
            font-size: 72%;
            vertical-align: super;
            font-weight: 800;
            color: var(--sb-accent);
            cursor: pointer;
        }
        .sb-study-split {
            display: flex;
            flex-direction: row;
            width: 100%;
            box-sizing: border-box;
        }
        .sb-study-split.column {
            flex-direction: column;
        }
        .sb-study-feed {
            flex: 1;
            min-width: 0;
            min-height: 0;
        }
        .sb-study-divider {
            flex: 0 0 8px;
            width: 8px;
            display: flex;
            flex-direction: row;
            justify-content: center;
            align-items: stretch;
            cursor: col-resize;
            touch-action: none;
        }
        .sb-study-divider-bar {
            width: 1px;
            background: var(--sb-border);
        }
        .sb-study-panel {
            display: flex;
            flex-direction: column;
            flex-shrink: 0;
            box-sizing: border-box;
            height: 100%;
            background: var(--sb-surface);
            border-left: 1px solid var(--sb-border);
        }
        .sb-study-panel.narrow {
            border-left: 0;
            border-top: 1px solid var(--sb-border);
            border-radius: 16px 16px 0 0;
        }
        .sb-study-handle-wrap {
            display: flex;
            flex-direction: row;
            justify-content: center;
            flex-shrink: 0;
            padding: 8px 0 2px 0;
        }
        .sb-study-handle {
            width: 40px;
            height: 4px;
            border-radius: 2px;
            background: var(--sb-border);
        }
        .sb-study-head {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 8px;
            flex-shrink: 0;
            padding: 0 12px 8px 12px;
        }
        .sb-study-ref {
            flex: 1;
            min-width: 0;
            font-size: 16px;
            font-weight: 700;
            color: var(--sb-text);
        }
        .sb-study-tabs {
            flex-shrink: 0;
            box-sizing: border-box;
            padding: 0 8px;
        }
        .sb-study-close {
            width: 32px;
            height: 32px;
            flex-shrink: 0;
            display: flex;
            align-items: center;
            justify-content: center;
            border-radius: 8px;
            font-size: 20px;
            color: var(--sb-muted);
            cursor: pointer;
        }
        .sb-study-body {
            flex: 1;
            min-height: 0;
            overflow: auto;
            display: flex;
            flex-direction: column;
            gap: 10px;
            padding: 0 12px 12px 12px;
        }
        .sb-study-ref-link {
            font-size: 13px;
            font-weight: 700;
            color: var(--sb-accent);
        }
        .sb-study-verse {
            color: var(--sb-text);
        }
        .sb-study-actions {
            display: flex;
            flex-direction: row;
            flex-wrap: wrap;
            gap: 8px;
        }
        .sb-sel-actions {
            display: flex;
            flex-direction: row;
            flex-wrap: wrap;
            gap: 6px;
        }
        .sb-sel-actions .sb-study-action {
            padding: 6px 8px;
        }
        .sb-study-action {
            padding: 8px 12px;
            border-radius: 8px;
            border: 1px solid var(--sb-border);
            font-size: 13px;
            color: var(--sb-text);
            cursor: pointer;
        }
        .sb-study-card {
            display: flex;
            flex-direction: column;
            gap: 8px;
            padding: 12px;
            border-radius: 12px;
            background: var(--sb-bg);
            border: 1px solid var(--sb-border);
        }
        .sb-note-head {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 8px;
        }
        .sb-note-badge {
            width: 20px;
            height: 20px;
            flex-shrink: 0;
            display: flex;
            align-items: center;
            justify-content: center;
            border-radius: 10px;
            background: var(--sb-accent);
            color: var(--sb-accent-text);
            font-size: 11px;
            font-weight: 700;
        }
        .sb-note-kind {
            font-size: 12px;
            color: var(--sb-muted);
        }
        .sb-study-card.selected-note {
            border-color: var(--sb-accent);
        }
        .sb-note-text {
            color: var(--sb-text);
            line-height: 1.45;
        }
        .sb-note-ref {
            display: inline-block;
            color: var(--sb-accent);
            border-bottom: 1px solid var(--sb-accent);
            cursor: pointer;
        }
        .sb-xref-ref {
            cursor: pointer;
        }
        .sb-xref-ref-text {
            color: var(--sb-accent);
            border-bottom: 1px solid var(--sb-accent);
        }
        .sb-study-parallel {
            font-size: 16px;
            line-height: 1.5;
            color: var(--sb-text);
        }
        .sb-study-xrefs {
            display: flex;
            flex-direction: row;
            flex-wrap: wrap;
            column-gap: 8px;
            row-gap: 2px;
            font-size: 14px;
            line-height: 1.45;
            color: var(--sb-text);
        }
        .sb-study-picker {
            display: flex;
            flex-direction: column;
            gap: 6px;
        }
        /* Selection bubble: an absolute node of the reading screen, lifted above the verse the
           selection sits in (left/top come from the anchor rect, the screen owns the bounds). */
        .sb-sel-anchor {
            position: absolute;
        }
        .sb-sel-anchor.closed {
            display: none;
        }
        .sb-sel-popup {
            width: 276px;
            box-sizing: border-box;
            padding: 10px;
            border-radius: 12px;
            display: flex;
            flex-direction: column;
            gap: 8px;
            background: var(--sb-surface);
            border: 1px solid var(--sb-border);
        }
        .sb-sel-colors {
            display: flex;
            flex-direction: row;
            gap: 8px;
        }
        .sb-sel-swatch {
            width: 16px;
            height: 16px;
            border-radius: 8px;
            border: 1px solid var(--sb-border);
            cursor: pointer;
        }
        .sb-sel-swatch.on {
            border: 2px solid var(--sb-text);
        }
        /* User records (Stage 4 M3): painted highlight fragments, verse flags, the note
           editor overlay and the whole-verse colour picker. */
        .sb-hl-frag {
            border-radius: 3px;
            cursor: pointer;
        }
        .sb-verse-flags {
            display: flex;
            flex-direction: row;
            gap: 2px;
            flex-shrink: 0;
        }
        .sb-verse-flags:empty {
            display: none;
        }
        .sb-verse-flag {
            font-size: 11px;
            color: var(--sb-accent);
            cursor: pointer;
        }
        .sb-verse-flag.mark {
            color: var(--sb-muted);
            cursor: default;
        }
        .sb-note-overlay {
            position: absolute;
            left: 0;
            top: 0;
            right: 0;
            bottom: 0;
            display: flex;
            align-items: center;
            justify-content: center;
            background: rgba(0, 0, 0, 0.32);
            z-index: 30;
        }
        .sb-note-overlay.closed {
            display: none;
        }
        .sb-note-card {
            width: 420px;
            max-width: 92%;
            box-sizing: border-box;
            padding: 14px;
            border-radius: 12px;
            display: flex;
            flex-direction: column;
            gap: 10px;
            background: var(--sb-surface);
            border: 1px solid var(--sb-border);
        }
        .sb-note-body {
            min-height: 96px;
        }
        .sb-note-actions {
            display: flex;
            flex-direction: row;
            justify-content: flex-end;
            gap: 8px;
        }
        .sb-study-action.primary {
            background: var(--sb-accent);
            color: var(--sb-accent-text);
            border-color: var(--sb-accent);
        }
        .sb-colorpick {
            position: absolute;
            left: 0;
            top: 0;
            right: 0;
            bottom: 0;
            display: flex;
            align-items: center;
            justify-content: center;
            background: rgba(0, 0, 0, 0.32);
            z-index: 30;
        }
        .sb-colorpick.closed {
            display: none;
        }
        .sb-colorpick-card {
            padding: 14px;
            border-radius: 12px;
            display: flex;
            flex-direction: column;
            gap: 10px;
            background: var(--sb-surface);
            border: 1px solid var(--sb-border);
        }

        .sb-chips {
            display: flex;
            flex-direction: row;
            flex-wrap: wrap;
            gap: 8px;
        }
        .sb-chip {
            padding: 6px 12px;
            border-radius: 8px;
            border: 1px solid var(--sb-border);
            background: var(--sb-surface);
            cursor: pointer;
            font-size: 13px;
            color: var(--sb-text);
        }
        .sb-accent-text {
            color: var(--sb-accent);
            font-weight: 600;
        }
        /* Search (Stage 4 M2): omnibox reference card, hit list rows. */
        .sb-omnibox-card {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 8px;
            padding: 10px 12px;
            border-radius: 10px;
            border: 1px solid var(--sb-accent);
            background: var(--sb-surface);
            cursor: pointer;
            color: var(--sb-accent);
        }
        .sb-search-list {
            display: flex;
            flex-direction: column;
            gap: 2px;
        }
        .sb-search-hit {
            display: flex;
            flex-direction: column;
            gap: 2px;
            padding: 8px 10px;
            border-radius: 8px;
            cursor: pointer;
        }
        .sb-search-hit:hover {
            background: var(--sb-surface);
        }
        /* Read-aloud player (Stage 4 M5): the mini player of the reading screen, an absolute
           node at the bottom like the word card, so the verse feed and the Study heights never
           change when it appears. The bar holds the verse controls of the running session; the
           start pill and the missing-engine notice share the same anchor. */
        .sb-tts-anchor {
            position: absolute;
            left: 0;
            right: 0;
            bottom: 12px;
            display: flex;
            flex-direction: row;
            justify-content: center;
            box-sizing: border-box;
            padding: 0 12px;
        }
        .sb-tts-bar {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 2px;
            width: 100%;
            max-width: 520px;
            box-sizing: border-box;
            padding: 2px 6px;
            border-radius: 24px;
            background: var(--sb-surface);
            border: 1px solid var(--sb-border);
            color: var(--sb-text);
        }
        .sb-tts-start {
            min-height: 44px;
            box-sizing: border-box;
            padding: 0 16px;
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 8px;
            border-radius: 24px;
            background: var(--sb-surface);
            border: 1px solid var(--sb-border);
            color: var(--sb-text);
            font-size: 13px;
            cursor: pointer;
        }
        .sb-tts-btn {
            width: 44px;
            height: 44px;
            flex-shrink: 0;
            display: flex;
            align-items: center;
            justify-content: center;
            border-radius: 22px;
            color: var(--sb-text);
            cursor: pointer;
        }
        .sb-tts-btn.primary {
            color: var(--sb-accent);
        }
        .sb-tts-btn.off {
            color: var(--sb-muted);
        }
        .sb-tts-label {
            flex: 1;
            min-width: 0;
            text-align: center;
            font-size: 13px;
            color: var(--sb-muted);
            white-space: nowrap;
            overflow: hidden;
            text-overflow: ellipsis;
        }
        .sb-tts-notice {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 10px;
            width: 100%;
            max-width: 520px;
            box-sizing: border-box;
            padding: 8px 8px 8px 14px;
            border-radius: 16px;
            background: var(--sb-surface);
            border: 1px solid var(--sb-border);
            color: var(--sb-text);
        }
        .sb-tts-notice-text {
            flex: 1;
            min-width: 0;
            font-size: 13px;
            line-height: 1.35;
            color: var(--sb-text);
        }
        .sb-tts-notice-action {
            min-height: 40px;
            box-sizing: border-box;
            padding: 0 12px;
            display: flex;
            align-items: center;
            justify-content: center;
            border-radius: 10px;
            border: 1px solid var(--sb-border);
            background: var(--sb-accent);
            color: var(--sb-accent-text);
            font-size: 13px;
            white-space: nowrap;
            cursor: pointer;
        }
        .sb-tts-notice-action.plain {
            background: var(--sb-surface);
            color: var(--sb-text);
        }
        /* Two panes (Stage 4 M9, ADR 0034): side by side on a wide window, one visible pane
           plus the selector on a narrow one. Each column owns a compact header with the module
           and passage identity (ADR 0037), and the feed fills what the header leaves. */
        .sb-panes-row {
            display: flex;
            flex-direction: row;
            flex: 1;
            min-height: 0;
            height: calc(var(--sb-vh, 100vh) - var(--sb-bar, 0px) - env(safe-area-inset-top, 0px)
                - env(safe-area-inset-bottom, 0px) - 56px);
        }
        .sb-pane-slot {
            min-width: 0;
            min-height: 0;
            display: flex;
            flex-direction: column;
        }
        .sb-pane-column {
            display: flex;
            flex-direction: column;
            flex: 1;
            min-width: 0;
            min-height: 0;
            height: 100%;
        }
        .sb-reading.split .sb-pane-column .sb-swipe,
        .sb-reading.split .sb-pane-column .sb-pane-body {
            height: auto;
            flex: 1;
            min-height: 0;
        }
        .sb-pane-header {
            display: flex;
            flex-direction: row;
            align-items: center;
            gap: 8px;
            padding: 6px 16px;
            min-height: 36px;
            box-sizing: border-box;
            border-bottom: 1px solid var(--sb-border);
            background: var(--sb-surface);
            color: var(--sb-text);
            flex-shrink: 0;
        }
        .sb-pane-header.compact {
            padding: 4px 12px;
            min-height: 32px;
        }
        .sb-pane-header.active {
            border-bottom-color: var(--sb-accent);
        }
        .sb-pane-module {
            font-size: 13px;
            font-weight: 700;
            color: var(--sb-accent);
            white-space: nowrap;
            overflow: hidden;
            text-overflow: ellipsis;
        }
        .sb-pane-passage {
            flex: 1;
            min-width: 0;
            font-size: 13px;
            color: var(--sb-muted);
            white-space: nowrap;
            overflow: hidden;
            text-overflow: ellipsis;
        }
        .sb-pane-controls {
            display: flex;
            flex-direction: row;
            gap: 6px;
            flex-shrink: 0;
        }
        .sb-split-divider {
            width: 1px;
            flex-shrink: 0;
            background: var(--sb-border);
        }
        .sb-pane-selector {
            display: flex;
            flex-direction: row;
            gap: 8px;
            padding: 8px 12px;
            box-sizing: border-box;
            background: var(--sb-bg);
            border-bottom: 1px solid var(--sb-border);
            flex-shrink: 0;
        }
        .sb-pane-selector .pill {
            overflow: hidden;
            text-overflow: ellipsis;
            white-space: nowrap;
            max-width: 50%;
        }
        .sb-pane-notice {
            padding: 8px 16px;
            box-sizing: border-box;
            font-size: 13px;
            color: var(--sb-accent-text);
            background: var(--sb-accent);
            flex-shrink: 0;
        }
        .sb-history-nav {
            display: flex;
            flex-direction: row;
            gap: 4px;
            margin-left: 6px;
            flex-shrink: 0;
        }
        .sb-history-nav .pill.off {
            color: var(--sb-muted);
        }
        .sb-strong-overlay {
            position: absolute;
            left: 0;
            top: 0;
            right: 0;
            bottom: 0;
            display: flex;
            align-items: flex-end;
            justify-content: center;
            background: rgba(0, 0, 0, 0.32);
            z-index: 34;
        }
        .sb-strong-overlay.closed {
            display: none;
        }
        .sb-strong-sheet {
            width: 100%;
            max-width: 640px;
            height: 65%;
            box-sizing: border-box;
            padding: 20px;
            display: flex;
            flex-direction: column;
            gap: 8px;
            background: var(--sb-surface);
            border: 1px solid var(--sb-border);
            border-radius: 14px 14px 0 0;
            overflow: hidden;
        }
        .sb-strong-code {
            font-size: 20px;
            font-weight: 700;
            color: var(--sb-accent);
        }
        .sb-strong-word {
            font-size: 16px;
            color: var(--sb-text);
        }
        .sb-strong-find {
            align-self: flex-start;
            min-height: 36px;
            padding: 6px 14px;
            display: flex;
            align-items: center;
            gap: 6px;
            border-radius: 8px;
            background: var(--sb-accent);
            color: var(--sb-accent-text);
            font-size: 13px;
            cursor: pointer;
            flex-shrink: 0;
        }
        .sb-strong-body {
            flex: 1;
            min-height: 0;
            overflow: auto;
            display: flex;
            flex-direction: column;
            padding-top: 8px;
        }
        .sb-strong-entry {
            font-size: 16px;
            font-weight: 700;
            color: var(--sb-text);
            padding-top: 8px;
        }
        .sb-strong-line {
            display: flex;
            flex-direction: column;
            gap: 2px;
            padding-top: 8px;
        }
        .sb-strong-label {
            font-size: 12px;
            font-weight: 600;
            color: var(--sb-muted);
        }
        .sb-strong-text {
            font-size: 13px;
            color: var(--sb-text);
            line-height: 1.35;
        }
        .sb-strong-def {
            font-size: 13px;
            color: var(--sb-text);
            line-height: 1.35;
            padding-top: 2px;
        }
        .sb-strong-missing {
            font-size: 13px;
            color: var(--sb-muted);
        }
        /* Keyboard focus ring for the interactive divs (see Div.cs): the same accent outline
           the framework draws for real buttons, or the cards would swallow Tab focus invisibly. */
        div:focus-visible {
            outline: 2px solid var(--sb-accent);
            /* Negative offset pulls the ring INSIDE the border box: a positive one is clipped
               by the overflow:clip of the items repeaters (book/chapter tiles showed only the
               corner pixels of the ring). */
            outline-offset: -2px;
        }
        span:focus-visible, text:focus-visible {
            outline: 2px solid var(--sb-accent);
            outline-offset: -1px;
        }
        /* The interlinear word surface is a canvas element and one tab stop per verse;
           without this rule Tab onto it showed no ring at all. */
        canvas:focus-visible {
            outline: 2px solid var(--sb-accent);
            outline-offset: -2px;
        }
        """;
}
