using System.Collections.Generic;
using System.Linq;
using System.Text;
using StudyBible.Core;
using Xunit;

namespace StudyBible.Tests;

/// <summary>
/// Versification golden oracle: canonical snapshot of to_org/from_org over all
/// .vrs mapping lines plus selective cross-conversions — data/tests/vrs_golden.json,
/// compared line by line (100%). Port of tests/it/vrs_golden.rs: the same file is
/// checked by the Rust and Dart ports, so any port divergence surfaces at once.
/// </summary>
public class VrsGoldenTests
{
    private static string FmtKey(VerseKey k) => $"{k.Book} {k.Chapter}:{k.Verse}";

    private static string JsonEscape(string s)
    {
        var outSb = new StringBuilder(s.Length + 2);
        foreach (var c in s)
        {
            switch (c)
            {
                case '"': outSb.Append("\\\""); break;
                case '\\': outSb.Append("\\\\"); break;
                case '\n': outSb.Append("\\n"); break;
                case '\t': outSb.Append("\\t"); break;
                default:
                    if (c < 0x20)
                    {
                        outSb.Append($"\\u{(int)c:x4}");
                    }
                    else
                    {
                        outSb.Append(c);
                    }
                    break;
            }
        }
        return outSb.ToString();
    }

    private static string JsonList(IReadOnlyList<string> v) =>
        "[" + string.Join(", ", v.Select(s => $"\"{JsonEscape(s)}\"")) + "]";

    private static List<(string From, string To, VerseKey Key)> CrossQueries()
    {
        VerseKey K(string b, ushort c, ushort v) => new(BookCode.Create(b), c, v);
        var outList = new List<(string, string, VerseKey)>();
        foreach (var ch in new ushort[] { 89, 90, 141, 142 })
        {
            const int max = 25; // upper scan bound; surplus verses are simply dropped
            for (ushort v = 0; v <= max; v++)
            {
                outList.Add(("rsc", "eng", K("PSA", ch, v)));
                outList.Add(("eng", "rsc", K("PSA", ch, v)));
            }
        }
        foreach (var (c, v) in new[] { (3, 52), (3, 53), (13, 1), (13, 63), (14, 42) })
        {
            outList.Add(("vul", "org", K("DAG", (ushort)c, (ushort)v)));
            outList.Add(("org", "vul", K("DAG", (ushort)c, (ushort)v)));
        }
        foreach (var v in new ushort[] { 29, 30, 31 })
        {
            outList.Add(("org", "vul", K("S3Y", 1, v)));
        }
        foreach (var v in new ushort[] { 1, 63 })
        {
            outList.Add(("org", "vul", K("SUS", 1, v)));
        }
        return outList;
    }

    /// <summary>Full golden snapshot: per versification — skipped lines, to_org for all
    /// verses of mapping left sides, from_org for all verses of right sides; plus cross-conversions.</summary>
    internal static string Generate()
    {
        var outSb = new StringBuilder("{\n  \"vrs\": {\n");
        var vrsChunks = new List<string>();
        foreach (var name in Versification.BuiltinNames)
        {
            var text = EmbeddedVrsText(name);
            var v = Versification.Builtin(name)!;
            var toOrg = new SortedDictionary<string, List<string>>(System.StringComparer.Ordinal);
            var fromOrg = new SortedDictionary<string, List<string>>(System.StringComparer.Ordinal);
            foreach (var raw in text.Split('\n'))
            {
                var hash = raw.IndexOf('#');
                var line = (hash >= 0 ? raw.Substring(0, hash) : raw).Trim();
                var eq = line.IndexOf('=');
                if (eq < 0)
                {
                    continue;
                }
                var lhs = line.Substring(0, eq);
                var rhs = line.Substring(eq + 1);
                foreach (var key in Versification.Expand(lhs) ?? new List<VerseKey>())
                {
                    toOrg[FmtKey(key)] = v.ToOrg(key).Select(FmtKey).ToList();
                }
                foreach (var key in Versification.Expand(rhs) ?? new List<VerseKey>())
                {
                    fromOrg[FmtKey(key)] = v.FromOrg(key).Select(FmtKey).ToList();
                }
            }
            string MapJson(SortedDictionary<string, List<string>> m, string ind) =>
                string.Join(",\n", m.Select(kv => $"{ind}\"{JsonEscape(kv.Key)}\": {JsonList(kv.Value)}"));
            vrsChunks.Add(
                $"    \u0022{name}\u0022: {{\n      \"skipped\": {JsonList(v.Skipped.ToList())},\n" +
                $"      \"to_org\": {{\n{MapJson(toOrg, "        ")}\n      }},\n" +
                $"      \"from_org\": {{\n{MapJson(fromOrg, "        ")}\n      }}\n    }}");
        }
        outSb.Append(string.Join(",\n", vrsChunks));
        outSb.Append("\n  },\n  \"cross\": [\n");

        var lines = new List<string>();
        foreach (var (from, to, key) in CrossQueries())
        {
            var vf = Versification.Builtin(from)!;
            var vt = Versification.Builtin(to)!;
            var result = vf.Convert(vt, key).Select(FmtKey).ToList();
            lines.Add($"    {{\"from\": \"{from}\", \"to\": \"{to}\", \"key\": \"{JsonEscape(FmtKey(key))}\", \"result\": {JsonList(result)}}}");
        }
        outSb.Append(string.Join(",\n", lines));
        outSb.Append("\n  ]\n}\n");
        return outSb.ToString();
    }

    private static string EmbeddedVrsText(string name)
    {
        // The raw .vrs text as embedded in the core assembly — same bytes as data/versification/*.vrs.
        var asm = typeof(BookCatalog).Assembly;
        using var stream = asm.GetManifestResourceStream($"StudyBible.Data.{name}.vrs")!;
        using var reader = new System.IO.StreamReader(stream, Encoding.UTF8, true);
        return reader.ReadToEnd();
    }

    [Fact]
    public void Vrs_golden_matches_line_by_line()
    {
        var generated = Generate();
        var saved = TestData.Text("StudyBible.Tests.vrs_golden.json");
        if (saved != generated)
        {
            var savedLines = saved.Split('\n');
            var generatedLines = generated.Split('\n');
            for (var i = 0; i < System.Math.Min(savedLines.Length, generatedLines.Length); i++)
            {
                Assert.True(savedLines[i] == generatedLines[i],
                    $"расхождение в строке {i + 1}:\nsaved:     {savedLines[i]}\ngenerated: {generatedLines[i]}");
            }
            Assert.True(saved.Length == generated.Length,
                "разная длина эталона — перегенерируйте с VRS_GOLDEN=write");
        }
    }
}
