using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Router;
using AwAUI.UI;
using StudyBible.Core;
using StudyBible.Data;
using StudyBible.UI.AwAUI;

namespace StudyBible.AppHost;

// Strong's dictionary card (Stage 4 M4 part 2): the bottom-sheet overlay of the oracle
// showStrongCard (apps/studybible-flutter/lib/reader/reader_dialogs.dart:860). The header —
// code, word, the «All occurrences» action — renders immediately; the body loads in the
// background like the oracle's FutureBuilder and shows the loading line until it lands.
// Sections of the oracle card: the extended step-lexicon entries (key · lemma · xlit, the
// STEPBible gloss, sense label, semantic domain, the LXX equivalents and the full defs)
// when the step lexicon modules are installed, otherwise the classic merged article
// (lemma · xlit · pron, part of speech, definition, def bullets, derivation, KJV), and the
// «no lexicon entry» notice when neither answers. The entity and context-sense sections of
// the oracle need the step-orig-idx/knowledge tables and are not part of this milestone
// (OPEN-QUESTIONS 151). The pure parts — the staleness gate and the node view — sit beside
// the component so the tests drive the same rules without mounting the shell.
internal sealed class StrongCardOverlay : Component
{
    /// <summary>The raw strong string of the tap, e.g. «G3056» or «H430 H1254».</summary>
    public string Strong = string.Empty;

    /// <summary>The surface word under the tap, shown quoted in the header.</summary>
    public string Word = string.Empty;

    /// <summary>Attribute string of the tapped word («lemma="…" morph="…"»), source of the morphology section.</summary>
    public string Attrs = string.Empty;

    /// <summary>True when the extended step-lexicon sections are attempted (the oracle passes a module path).</summary>
    public bool Extended = false;

    /// <summary>True shows the «All occurrences» button (the oracle onFindVerses callback).</summary>
    public bool AllowFindVerses = false;

    /// <summary>Closes the overlay (removes it from the host screen tree).</summary>
    public Action? OnClose = null;

    /// <summary>The host services (ReaderSession.Services); null degrades to the embedded classic.</summary>
    public Func<AppServices?>? Services = null;

    private readonly State<bool> _loading = new(true);
    private readonly State<StrongCardData?> _data = new(default(StrongCardData));
    private readonly StrongCardLoadGate _gate = new();

    protected override void OnMount()
    {
        base.OnMount();
        _gate.Mount();
        StartLoad();
    }

    protected override void OnUnmount()
    {
        _gate.Unmount();
        base.OnUnmount();
    }

    // One background load per mount; a stale completion never overwrites a newer one.
    private void StartLoad()
    {
        var seq = _gate.Next();
        string strong = Strong;
        string attrs = Attrs;
        bool extended = Extended;
        var services = Services;
        _ = Task.Run(() =>
        {
            StrongCardData data = StrongCards.Load(services?.Invoke(), strong, attrs, extended);
            if (_gate.IsCurrent(seq))
            {
                _data.Value = data;
                _loading.Value = false;
            }
        });
    }

    protected override Node Build()
    {
        Router router = this.UseRouter();
        return StrongCardView.Build(
            Strong, Word, AllowFindVerses, _loading.Value, _data.Value,
            () => OnClose?.Invoke(),
            () => OnFind(router));
    }

    // Oracle onFindVerses: the sheet closes itself first, then the reader/search host opens
    // the search screen with the FIRST normalized code — the reverse-Strong result list there
    // is the «all occurrences» surface (reader_dialogs.dart:920-934).
    private void OnFind(Router router)
    {
        OnClose?.Invoke();
        _ = router.GoAsync(StrongCards.SearchLocation(Strong));
    }
}

/// <summary>
/// Staleness gate of the card load: only the completion of the newest load lands, and never
/// after an unmount. Pure, so the tests pin the rule without the component runtime.
/// </summary>
internal sealed class StrongCardLoadGate
{
    private int _seq;
    private volatile bool _alive;

    public void Mount()
    {
        _alive = true;
    }

    public void Unmount()
    {
        _alive = false;
        Interlocked.Increment(ref _seq);
    }

    /// <summary>Ticket of a new load; older tickets become stale.</summary>
    public int Next() => Interlocked.Increment(ref _seq);

    /// <summary>True when the completion of this ticket may be applied.</summary>
    public bool IsCurrent(int seq) => _alive && seq == Volatile.Read(ref _seq);
}

/// <summary>
/// Node view of the Strong card — the oracle showStrongCard layout: header (code, quoted
/// word, optional «All occurrences» button) outside the loading state, then the body — a
/// loading line, the extended entries, the classic article or the «no entry» notice.
/// </summary>
internal static class StrongCardView
{
    public static Node Build(string strong, string word, bool allowFindVerses, bool loading,
        StrongCardData? data, Action close, Action find)
    {
        var sheet = new Div { Class = "sb-strong-sheet", OnClick = ev => ev.StopPropagation(), TabIndex = -1 };
        sheet.Children.Add(new Div
        {
            Class = "sb-study-head",
            Children =
            {
                new Text(Localization.Tr("Словарь Стронга", "Strong's lexicon")) { Class = "sb-study-ref" },
                new Div
                {
                    Class = "sb-study-close",
                    AriaLabel = Localization.Tr("Закрыть", "Close"),
                    Children = new NodeList { new Text("×") },
                    OnClick = _ => close(),
                },
            },
        });
        // Header of the oracle card: the code and the word, outside the loading state — they
        // are visible immediately, before any dictionary query lands.
        sheet.Children.Add(new Text(strong) { Class = "sb-strong-code" });
        sheet.Children.Add(new Text("«" + word.Trim() + "»") { Class = "sb-strong-word" });
        if (allowFindVerses)
        {
            sheet.Children.Add(new Div
            {
                Class = "sb-strong-find",
                AriaLabel = Localization.Tr("Все вхождения", "All occurrences"),
                Children = new NodeList
                {
                    new Text(Localization.Tr("Все вхождения", "All occurrences")),
                },
                OnClick = _ => find(),
            });
        }
        var body = new Div { Class = "sb-strong-body" };
        if (loading)
        {
            body.Children.Add(new Text(Localization.Tr("Загружаю словарь…", "Loading lexicon…")) { Class = "sb-strong-missing" });
        }
        else if (data is not null)
        {
            BuildBody(body, strong, data);
        }
        sheet.Children.Add(body);
        return new Div
        {
            Class = "sb-strong-overlay",
            Children = { sheet },
            OnClick = _ => close(),
            TabIndex = -1,
        };
    }

    private static void BuildBody(Div body, string strong, StrongCardData data)
    {
        // Morphology of the tapped word (oracle extMorphs) comes before the article sections.
        foreach (var m in data.Morphs)
        {
            AddLine(body, Localization.Tr("Морфология", "Morphology"), m.Code + ": " + (m.Long.Length > 0 ? m.Long : m.Short));
        }
        if (data.Entries.Count > 0)
        {
            foreach (var entry in data.Entries)
            {
                string head = string.Join("  ·  ", new[] { entry.Key, entry.Lemma, entry.Xlit }.Where(s => s.Length > 0));
                body.Children.Add(new Text(head) { Class = "sb-strong-entry" });
                if (entry.Gloss.Length > 0)
                {
                    AddLine(body, Localization.Tr("Краткое толкование (STEPBible)", "STEPBible Gloss"), entry.Gloss);
                }
                if (entry.SenseLabel.Length > 0)
                {
                    AddLine(body, Localization.Tr("Метка значения", "Sense label"), entry.SenseLabel);
                }
                if (entry.SenseDomain.Length > 0)
                {
                    AddLine(body, Localization.Tr("Семантический домен (UBS, CC BY-SA 4.0)", "Semantic domain (UBS, CC BY-SA 4.0)"), entry.SenseDomain);
                }
                if (entry.Lxx.Count > 0)
                {
                    AddLine(body, Localization.Tr("Как передано в LXX", "Rendered in the LXX as"), LxxText(entry.Lxx));
                }
                foreach (var def in entry.Defs)
                {
                    AddLine(body, def.Source + " (" + def.License + ")", def.Definition);
                }
            }
            return;
        }
        if (data.Article is not { } article)
        {
            body.Children.Add(new Text(Localization.Tr(
                "Нет статьи " + strong + " в словаре.",
                "No lexicon entry for " + strong + ".")) { Class = "sb-strong-missing" });
            return;
        }
        string lemmaRow = string.Join("  ·  ", new[] { article.Lemma, article.Xlit, article.Pron }.Where(s => s.Length > 0));
        if (lemmaRow.Length > 0)
        {
            body.Children.Add(new Text(lemmaRow) { Class = "sb-strong-entry" });
        }
        if (article.Pos.Length > 0)
        {
            AddLine(body, Localization.Tr("Часть речи", "Part of speech"), article.Pos);
        }
        if (article.Expl.Length > 0)
        {
            AddLine(body, Localization.Tr("Определение", "Definition"), article.Expl);
        }
        foreach (var def in article.Defs)
        {
            body.Children.Add(new Text("• " + def) { Class = "sb-strong-def" });
        }
        if (article.Deriv.Length > 0)
        {
            AddLine(body, Localization.Tr("Происхождение", "Derivation"), article.Deriv);
        }
        if (article.Kjv.Length > 0)
        {
            AddLine(body, Localization.Tr("В KJV", "In KJV"), article.Kjv);
        }
    }

    // Oracle _strongLine: a small muted label over the value text.
    private static void AddLine(Div body, string label, string text)
    {
        body.Children.Add(new Div
        {
            Class = "sb-strong-line",
            Children =
            {
                new Text(label) { Class = "sb-strong-label" },
                new Text(text) { Class = "sb-strong-text" },
            },
        });
    }

    // Oracle lex_lxx row: «lemma (g) — gloss», either part dropped when empty, gloss joined with «; ».
    private static string LxxText(IReadOnlyList<StrongLxxEquivalent> lxx)
    {
        var rows = new List<string>();
        foreach (var x in lxx)
        {
            string lemma = x.Lemma.Trim();
            string g = x.Greek.Trim();
            string head = lemma.Length == 0 ? g : (g.Length == 0 ? lemma : lemma + " (" + g + ")");
            rows.Add(x.Gloss.Length > 0 ? head + " — " + x.Gloss : head);
        }
        return string.Join("; ", rows);
    }
}
