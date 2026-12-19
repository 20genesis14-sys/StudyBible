using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace StudyBible.Core;

/// <summary>
/// Pronunciation dictionary (ADR 0017): substitutions apply only to text going
/// into speech synthesis — the displayed verse never changes. Port of
/// lib/voice/pronounce.dart. Word-whole substitutions (never substrings):
/// «Бог» does not touch «Богослова». First-letter case is preserved.
/// </summary>
public sealed class PronounceDict
{
    private readonly Dictionary<string, string> _rules;
    private readonly Regex? _pattern;

    private PronounceDict(Dictionary<string, string> rules)
    {
        _rules = rules;
        _pattern = rules.Count == 0
            ? null
            : new Regex(string.Join("|", rules.Keys.Select(Regex.Escape)),
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    /// <summary>Baseline substitutions (ru): common names/terms where synthesizers misplace stress.</summary>
    private static readonly Dictionary<string, string> BaselineRules = new(StringComparer.Ordinal)
    {
        ["иов"] = "ио́в",
        ["авессалом"] = "авессало́м",
        ["авраам"] = "авраа́м",
        ["валаам"] = "валаа́м",
        ["валтазар"] = "валтаза́р",
        ["вифлеем"] = "вифлее́м",
        ["вирсавия"] = "вирсави́я",
        ["гавриил"] = "гаврии́л",
        ["галилея"] = "галиле́я",
        ["гедеон"] = "гедео́н",
        ["давид"] = "дави́д",
        ["египет"] = "еги́пет",
        ["елисей"] = "елисе́й",
        ["есфирь"] = "есфи́рь",
        ["иаков"] = "иа́ков",
        ["иезекииль"] = "иезеки́иль",
        ["иезавель"] = "иезаве́ль",
        ["иерусалим"] = "иерусали́м",
        ["иерихон"] = "иерихо́н",
        ["израиль"] = "изра́иль",
        ["иисус"] = "иису́с",
        ["илия"] = "или́я",
        ["иоанн"] = "иоа́нн",
        ["иордан"] = "иорда́н",
        ["иосиф"] = "ио́сиф",
        ["иоиль"] = "иои́ль",
        ["исаак"] = "исаа́к",
        ["капернаум"] = "капернау́м",
        ["мария"] = "мари́я",
        ["мардохей"] = "мардохе́й",
        ["моисей"] = "моисе́й",
        ["мелхиседек"] = "мелхиседе́к",
        ["навуходоносор"] = "навуходоно́сор",
        ["назарет"] = "назаре́т",
        ["никодим"] = "никоди́м",
        ["один"] = "оди́н",
        ["осия"] = "оси́я",
        ["павел"] = "па́вел",
        ["понтий"] = "по́нтий",
        ["самуил"] = "самуи́л",
        ["саул"] = "сау́л",
        ["силоам"] = "силоа́м",
        ["синай"] = "сина́й",
        ["сион"] = "сио́н",
        ["соломон"] = "соломо́н",
        ["фарисей"] = "фарисе́й",
        ["ханаан"] = "ханаа́н",
        ["хананей"] = "ханане́й",
        ["христос"] = "христо́с",
        ["евхаристия"] = "евхари́стия",
    };

    /// <summary>Default dictionary (baseline substitutions only).</summary>
    public static readonly PronounceDict Base = new(new Dictionary<string, string>(BaselineRules, StringComparer.Ordinal));

    /// <summary>Test constructor: a clean dictionary without baseline entries.</summary>
    public static PronounceDict Raw(Dictionary<string, string> rules) =>
        new(new Dictionary<string, string>(rules, StringComparer.Ordinal));

    /// <summary>
    /// Baseline + entries of <c>pronounce.tsv</c> content (<c>слово\tзамена</c> per line,
    /// <c>#</c> — comment). File entries override same-named baseline keys. The core does
    /// no IO: the caller (voice-pack adapter) reads the file and passes the text.
    /// </summary>
    public static PronounceDict Merged(string? pronounceTsv)
    {
        if (pronounceTsv is null)
        {
            return Base;
        }
        var rules = new Dictionary<string, string>(BaselineRules, StringComparer.Ordinal);
        foreach (var rawLine in pronounceTsv.Split('\n'))
        {
            var t = rawLine.Trim();
            if (t.Length == 0 || t.StartsWith('#'))
            {
                continue;
            }
            var tab = t.IndexOf('\t');
            if (tab <= 0)
            {
                continue;
            }
            var k = t.Substring(0, tab).Trim().ToLowerInvariant();
            var v = t.Substring(tab + 1).Trim();
            if (k.Length > 0 && v.Length > 0)
            {
                rules[k] = v;
            }
        }
        return new PronounceDict(rules);
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>Apply substitutions to <paramref name="text"/>. Whole words only; a word
    /// starting upper-case yields a capitalized replacement. Result is for synthesis only.</summary>
    public string Apply(string text)
    {
        if (_pattern is null)
        {
            return text;
        }
        return _pattern.Replace(text, m =>
        {
            // Manual word-boundary check: regex \b does not know Cyrillic.
            if (m.Index > 0 && IsWordChar(text[m.Index - 1]))
            {
                return m.Value;
            }
            if (m.Index + m.Length < text.Length && IsWordChar(text[m.Index + m.Length]))
            {
                return m.Value;
            }
            var rep = _rules[m.Value.ToLowerInvariant()];
            var head = m.Value[0];
            return char.ToLowerInvariant(head) != head
                ? char.ToUpperInvariant(rep[0]) + rep.Substring(1)
                : rep;
        });
    }
}
