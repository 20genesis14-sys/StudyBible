using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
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
// (OPEN-QUESTIONS 145).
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

    private readonly State<bool> _loading = new(true);
    private readonly State<StrongCardData?> _data = new(default(StrongCardData));
    private int _seq;
    private volatile bool _alive;

    protected override void OnMount()
    {
        base.OnMount();
        _alive = true;
        StartLoad();
    }

    protected override void OnUnmount()
    {
        _alive = false;
        base.OnUnmount();
    }

    // Oracle onFindVerses: the sheet closes itself first, then the reader/search host opens
    // the search screen with the FIRST normalized code — the reverse-Strong result list there
    // is the «all occurrences» surface (reader_dialogs.dart:920-934).
    private void OnFind(Router router)
    {
        string code = StrongCards.FirstCode(Strong) ?? Strong.Trim();
        OnClose?.Invoke();
        _ = router.GoAsync(StudyBibleRoutes.SearchPath + "?q=" + Uri.EscapeDataString(code));
    }

    // One background load per mount; a stale completion never overwrites a newer one.
    private void StartLoad()
    {
        var seq = Interlocked.Increment(ref _seq);
        string strong = Strong;
        string attrs = Attrs;
        _ = Task.Run(() =>
        {
            StrongCardData data = StrongCards.Load(ReaderSession.Services, strong, attrs, Extended);
            if (_alive && seq == Volatile.Read(ref _seq))
            {
                _data.Value = data;
                _loading.Value = false;
            }
        });
    }

    protected override Node Build()
    {
        var sheet = new Div { Class = "sb-strong-sheet", OnClick = ev => ev.StopPropagation() };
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
                    OnClick = _ => OnClose?.Invoke(),
                },
            },
        });
        // Header of the oracle card: the code and the word, outside the loading state — they
        // are visible immediately, before any dictionary query lands.
        sheet.Children.Add(new Text(Strong) { Class = "sb-strong-code" });
        sheet.Children.Add(new Text("«" + Word.Trim() + "»") { Class = "sb-strong-word" });
        Router router = this.UseRouter();
        if (AllowFindVerses)
        {
            sheet.Children.Add(new Div
            {
                Class = "sb-strong-find",
                AriaLabel = Localization.Tr("Все вхождения", "All occurrences"),
                Children = new NodeList
                {
                    new Text(Localization.Tr("Все вхождения", "All occurrences")),
                },
                OnClick = _ => OnFind(router),
            });
        }
        var body = new Div { Class = "sb-strong-body" };
        if (_loading.Value)
        {
            body.Children.Add(new Text(Localization.Tr("Загружаю словарь…", "Loading lexicon…")) { Class = "sb-strong-missing" });
        }
        else if (_data.Value is { } data)
        {
            BuildBody(body, data);
        }
        sheet.Children.Add(body);
        return new Div
        {
            Class = "sb-strong-overlay",
            Children = { sheet },
            OnClick = _ => OnClose?.Invoke(),
        };
    }

    private void BuildBody(Div body, StrongCardData data)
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
                "Нет статьи " + Strong + " в словаре.",
                "No lexicon entry for " + Strong + ".")) { Class = "sb-strong-missing" });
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
