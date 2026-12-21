using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using StudyBible.Core;

namespace StudyBible.Data;

/// <summary>One def row of the step lexicon (lex_def): source, license and the definition text.</summary>
public sealed record StrongLexDef(string Source, string License, string Definition);

/// <summary>
/// One LXX equivalent of a Hebrew base (lex_lxx, DECISIONS «D — LXX equivalents»): the Greek
/// number as «G2316», the occurrence count n, the source bitmask src and the target entry's
/// lemma/xlit/gloss when the lexicon carries one (empty strings when it does not).
/// </summary>
public sealed record StrongLxxEquivalent(string Greek, long Count, long Source, string Lemma, string Xlit, string Gloss);

/// <summary>
/// One entry of the extended step lexicon (strongs-step/strongs-step-ru lex table) with its
/// definition rows and, for Hebrew bases, the LXX equivalents — the entries_json shape of the
/// oracle query_lex_and_entity (module.rs).
/// </summary>
public sealed record StrongLexEntry(
    string Key,
    string Estrong,
    string Base,
    string Lemma,
    string Xlit,
    string Pos,
    string Gloss,
    string SenseLabel,
    string SenseDomain,
    string Relation,
    string Related,
    string Ustrong,
    long Conf,
    IReadOnlyList<StrongLexDef> Defs,
    IReadOnlyList<StrongLxxEquivalent> Lxx);

/// <summary>One morphological code expansion (morph table): short and long gloss.</summary>
public sealed record StrongMorphEntry(string Code, string Short, string Long);

/// <summary>
/// Classic Strong dictionary (lexicon.dart): the embedded English Open Scriptures base with
/// the optional Russian overlay merged over it. Loading is lazy and one-time per instance —
/// the JSON parse of ~14.3k entries is the memory ceiling (bounded, no per-lookup growth).
/// Thread safety: the parse runs inside a lock; the merged table is immutable afterwards.
/// </summary>
public sealed class ClassicStrongLexicon : IStrongDictionary
{
    private readonly object _gate = new();
    private readonly string _englishJson;
    private readonly string? _russianJson;
    private Dictionary<string, StrongArticle>? _table;
    private bool _russianApplied;

    /// <summary>
    /// A lexicon over explicit JSON texts: <paramref name="englishJson"/> the base,
    /// <paramref name="russianJson"/> the overlay or null. Parsing happens on the first lookup.
    /// </summary>
    public ClassicStrongLexicon(string englishJson, string? russianJson)
    {
        _englishJson = englishJson ?? throw new ArgumentNullException(nameof(englishJson));
        _russianJson = russianJson;
    }

    /// <summary>
    /// The production lexicon: embedded English base plus the Russian overlay read from
    /// {dataDirectory}/dictionaries/strongs_ru.json when the file exists (user data —
    /// never bundled, exactly like the oracle's lexicon_ru_io).
    /// </summary>
    public static ClassicStrongLexicon CreateDefault(string? dataDirectory)
    {
        string? ru = null;
        if (!string.IsNullOrEmpty(dataDirectory))
        {
            var path = Path.Combine(dataDirectory, "dictionaries", "strongs_ru.json");
            if (File.Exists(path))
            {
                try
                {
                    ru = File.ReadAllText(path);
                }
                catch (Exception)
                {
                    // The oracle (lexicon_ru_io) catches every overlay read error and stays
                    // on the English dictionary; an unreadable overlay never takes it down.
                    ru = null;
                }
            }
        }
        return new ClassicStrongLexicon(StrongDictionaryAsset.EnglishJson(), ru);
    }

    public bool HasRussian
    {
        get
        {
            EnsureLoaded();
            return _russianApplied;
        }
    }

    public int Count
    {
        get
        {
            EnsureLoaded();
            return _table!.Count;
        }
    }

    public StrongArticle? Find(string key)
    {
        EnsureLoaded();
        return _table!.TryGetValue(key, out var article) ? article : null;
    }

    private void EnsureLoaded()
    {
        if (_table is not null)
        {
            return;
        }
        lock (_gate)
        {
            _table ??= Load();
        }
    }

    private Dictionary<string, StrongArticle> Load()
    {
        var table = ParseJson(_englishJson);
        Dictionary<string, StrongArticle>? ruOverlay = null;
        if (_russianJson is not null)
        {
            try
            {
                ruOverlay = ParseJson(_russianJson);
            }
            catch (Exception)
            {
                // Corrupt or truncated overlay: the oracle drops the whole overlay and stays
                // on the English dictionary (lexicon_ru_io catches read+parse errors alike).
                ruOverlay = null;
            }
        }
        if (ruOverlay is not null && ruOverlay.Count > 0)
        {
            // lexicon.dart: lexiconHasRussian = ru != null && ru.isNotEmpty — a valid but
            // EMPTY overlay («{}») merges nothing and must not flip the attribution either.
            _russianApplied = true;
            // Overlay merge of lexicon.dart: the Russian article replaces lemma/xlit/pron/expl/kjv
            // only where it carries them; defs bullets, derivation and pos always stay English.
            foreach (var (key, ru) in ruOverlay)
            {
                table.TryGetValue(key, out var en);
                table[key] = new StrongArticle(
                    key,
                    ru.Lemma.Length > 0 ? ru.Lemma : en?.Lemma ?? string.Empty,
                    ru.Xlit.Length > 0 ? ru.Xlit : en?.Xlit ?? string.Empty,
                    en?.Pos ?? string.Empty,
                    ru.Pron.Length > 0 ? ru.Pron : en?.Pron ?? string.Empty,
                    en?.Defs ?? (IReadOnlyList<string>)Array.Empty<string>(),
                    en?.Deriv ?? string.Empty,
                    ru.Expl.Length > 0 ? ru.Expl : en?.Expl ?? string.Empty,
                    ru.Kjv.Length > 0 ? ru.Kjv : en?.Kjv ?? string.Empty);
            }
        }
        return table;
    }

    /// <summary>Parse the oracle JSON shape: object keyed by the strong number, fields lemma/xlit/pos/pron/defs/deriv/expl/kjv.</summary>
    internal static Dictionary<string, StrongArticle> ParseJson(string json)
    {
        var table = new Dictionary<string, StrongArticle>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            var e = prop.Value;
            string Str(string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
            var defs = new List<string>();
            if (e.TryGetProperty("defs", out var d) && d.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in d.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String)
                    {
                        defs.Add(item.GetString() ?? string.Empty);
                    }
                }
            }
            table[prop.Name] = new StrongArticle(
                prop.Name, Str("lemma"), Str("xlit"), Str("pos"), Str("pron"), defs, Str("deriv"), Str("expl"), Str("kjv"));
        }
        return table;
    }
}

/// <summary>
/// Extended step lexicon reader (strongs-step / strongs-step-ru modules): the lex lookup
/// chain, definition rows, morph expansions and LXX equivalents of the oracle
/// query_lex_and_entity (module.rs). One instance wraps one opened lexicon module reader;
/// lookups are serialized because one ModuleReader is one SQLite connection.
/// </summary>
public sealed class StrongStepLexicon
{
    /// <summary>lex row projection of the oracle, one column list shared by every step of the chain.</summary>
    private const string LexSelect =
        "SELECT key, estrong, base, lemma, xlit, pos, gloss, sense_label, sense_domain, relation, related, ustrong, conf FROM lex WHERE key=?1";

    /// <summary>lex_def rows of the oracle LEX_DEF_QUERY: own key first, then the base's full definitions.</summary>
    private const string LexDefQuery =
        "SELECT def_source, def_license, def FROM lex_def WHERE key=?1 " +
        "OR (key=?2 AND def_source IN ('bdb-full','bdb-hebrew-aq','bdb-aramaic','abbott-smith'))";

    private readonly object _gate = new();
    private readonly ModuleReader _module;
    private readonly bool _hasLex;
    private readonly bool _hasLexDef;
    private readonly bool _hasLexBase;
    private readonly bool _hasLexLxx;
    private readonly bool _hasMorph;

    public StrongStepLexicon(ModuleReader module)
    {
        _module = module;
        _hasLex = XrefReader.TableExists(module, "lex");
        _hasLexDef = XrefReader.TableExists(module, "lex_def");
        _hasLexBase = XrefReader.TableExists(module, "lex_base");
        _hasLexLxx = XrefReader.TableExists(module, "lex_lxx");
        _hasMorph = XrefReader.TableExists(module, "morph");
    }

    public bool HasLex => _hasLex;

    /// <summary>Port of the oracle pad_strong_4: «H430» → «H0430», suffix kept; null when the shape is not H/G + 1..4 digits.</summary>
    public static string? PadStrong4(string code)
    {
        if (code.Length < 2 || (code[0] is not ('H' or 'G')))
        {
            return null;
        }
        var rest = code.Substring(1);
        var dlen = 0;
        while (dlen < rest.Length && rest[dlen] is >= '0' and <= '9')
        {
            dlen++;
        }
        if (dlen == 0 || dlen > 4 || !uint.TryParse(rest.Substring(0, dlen), out var num))
        {
            return null;
        }
        var suffix = rest.Substring(dlen);
        return code[0] + num.ToString("D4", System.Globalization.CultureInfo.InvariantCulture) + suffix;
    }

    /// <summary>
    /// Entries for a whitespace-separated strong list (oracle: «for code in strong_raw.split_whitespace()»).
    /// Per code the chain is: exact key → pad4 key → first key of lex_base for the classical
    /// base («H0430G» for «H430»). Codes with no row are skipped, never thrown.
    /// </summary>
    public IReadOnlyList<StrongLexEntry> Entries(string strongCodes)
    {
        var result = new List<StrongLexEntry>();
        if (!_hasLex)
        {
            return result;
        }
        lock (_gate)
        {
            foreach (var code in strongCodes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                var row = LookupLexRow(code);
                if (row is null)
                {
                    continue;
                }
                result.Add(row);
            }
        }
        return result;
    }

    /// <summary>
    /// Morph expansions of a whitespace-separated code list (oracle: per code one row of the
    /// morph table; a missing row drops the code silently).
    /// </summary>
    public IReadOnlyList<StrongMorphEntry> Morph(string morphCodes)
    {
        var result = new List<StrongMorphEntry>();
        if (!_hasMorph)
        {
            return result;
        }
        lock (_gate)
        {
            foreach (var code in morphCodes.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            {
                using var command = _module.CreateQuery("SELECT short, long FROM morph WHERE code=?1", code);
                using var reader = command.ExecuteReader();
                if (reader.Read())
                {
                    result.Add(new StrongMorphEntry(code, Text(reader, 0), Text(reader, 1)));
                }
            }
        }
        return result;
    }

    private sealed class LexRow
    {
        public string Key = string.Empty;
        public string Estrong = string.Empty;
        public string Base = string.Empty;
        public string Lemma = string.Empty;
        public string Xlit = string.Empty;
        public string Pos = string.Empty;
        public string Gloss = string.Empty;
        public string SenseLabel = string.Empty;
        public string SenseDomain = string.Empty;
        public string Relation = string.Empty;
        public string Related = string.Empty;
        public string Ustrong = string.Empty;
        public long Conf;
    }

    private StrongLexEntry? LookupLexRow(string code)
    {
        var row = ReadLexRow(code)
            ?? (PadStrong4(code) is { } p4 && p4 != code ? ReadLexRow(p4) : null)
            ?? LookupByBase(code);
        if (row is null)
        {
            return null;
        }
        return new StrongLexEntry(
            row.Key, row.Estrong, row.Base, row.Lemma, row.Xlit, row.Pos, row.Gloss,
            row.SenseLabel, row.SenseDomain, row.Relation, row.Related, row.Ustrong, row.Conf,
            ReadDefs(row.Key, row.Base), ReadLxx(row.Base));
    }

    private LexRow? LookupByBase(string code)
    {
        // Oracle chain step 3: strip the prefix digits into the classical base number
        // («H0430G» → «H430») and take the FIRST key of lex_base for it ordered by key.
        if (!_hasLexBase || code.Length < 2 || (code[0] is not ('H' or 'G')))
        {
            return null;
        }
        var digits = new string(code.Substring(1).TakeWhile(c => c is >= '0' and <= '9').ToArray());
        if (digits.Length == 0 || !uint.TryParse(digits, out var num))
        {
            return null;
        }
        var baseKey = code[0] + num.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var find = _module.CreateQuery("SELECT key FROM lex_base WHERE base=?1 ORDER BY key LIMIT 1", baseKey);
        var key = find.ExecuteScalar() as string;
        return key is null ? null : ReadLexRow(key);
    }

    private LexRow? ReadLexRow(string key)
    {
        using var command = _module.CreateQuery(LexSelect, key);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }
        return new LexRow
        {
            Key = Text(reader, 0),
            Estrong = Text(reader, 1),
            Base = Text(reader, 2),
            Lemma = Text(reader, 3),
            Xlit = Text(reader, 4),
            Pos = Text(reader, 5),
            Gloss = Text(reader, 6),
            SenseLabel = Text(reader, 7),
            SenseDomain = Text(reader, 8),
            Relation = Text(reader, 9),
            Related = Text(reader, 10),
            Ustrong = Text(reader, 11),
            Conf = reader.IsDBNull(12) ? 10 : Convert.ToInt64(reader.GetValue(12)),
        };
    }

    private List<StrongLexDef> ReadDefs(string key, string baseKey)
    {
        var defs = new List<StrongLexDef>();
        if (!_hasLexDef)
        {
            return defs;
        }
        using var command = _module.CreateQuery(LexDefQuery, key, baseKey);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            defs.Add(new StrongLexDef(Text(reader, 0), Text(reader, 1), Text(reader, 2)));
        }
        return defs;
    }

    private List<StrongLxxEquivalent> ReadLxx(string baseKey)
    {
        // Additive lex_lxx (DECISIONS «D — LXX equivalents»): Hebrew bases only, ordered by
        // (src & 6) DESC, n DESC like the oracle; old dictionaries without the table give
        // an empty list. Each Greek number resolves its display fields through the same
        // exact → pad4 → lex_base chain the entry lookup uses.
        var result = new List<StrongLxxEquivalent>();
        if (!_hasLexLxx || !baseKey.StartsWith('H'))
        {
            return result;
        }
        using var command = _module.CreateQuery(
            "SELECT g, n, src FROM lex_lxx WHERE base=?1 ORDER BY (src & 6) DESC, n DESC", baseKey);
        var rows = new List<(long G, long N, long Src)>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add((Convert.ToInt64(reader.GetValue(0)), Convert.ToInt64(reader.GetValue(1)), Convert.ToInt64(reader.GetValue(2))));
            }
        }
        foreach (var (g, n, src) in rows)
        {
            var gkey = "G" + g.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var row = ReadLexRow(gkey)
                ?? (PadStrong4(gkey) is { } p4 && p4 != gkey ? ReadLexRow(p4) : null)
                ?? LookupByBase(gkey);
            result.Add(new StrongLxxEquivalent(gkey, n, src, row?.Lemma ?? string.Empty, row?.Xlit ?? string.Empty, row?.Gloss ?? string.Empty));
        }
        return result;
    }

    private static string Text(System.Data.Common.DbDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? string.Empty : Convert.ToString(reader.GetValue(ordinal)) ?? string.Empty;
}
