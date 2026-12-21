using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using StudyBible.Data;

// M5 verification harness: FTS hit-sets against the scan oracle, plus latency bench.
public static class FtsVerify
{
    // Russian query set: plain word, yo-folded pair, word forms, phrase, prefix,
    // multiword AND, glob (scan path), absent word.
    public static readonly string[] Queries =
    {
        "\u0431\u043e\u0433",
        "\u0441\u0432\u0435\u0442",
        "\u0441\u0432\u0435\u0442*",
        "\"\u0432 \u043d\u0430\u0447\u0430\u043b\u0435 \u0441\u043e\u0442\u0432\u043e\u0440\u0438\u043b \u0431\u043e\u0433\"",
        "\u0431\u043e\u0433 \u043d\u0435\u0431\u043e",
        "\u0437\u0435\u043c\u043b*",
        "\u0441\u0432*\u0442",
        "\u0435\u0433\u043e",
        "\u0432\u0441\u0451",
        "\u0432\u0441\u0435",
        "\u043c\u043e\u0438 \u043c\u043e\u0439",
        "\u0430\u0430\u0430\u0430\u0430\u0430\u043d\u0435\u0442",
    };

    public static int Run(ModuleReader module, int limit)
    {
        var fails = 0;
        foreach (var query in Queries)
        {
            var fts = FtsSearch.Search(module, query, limit);
            var scan = FtsSearch.ScanOracle(module, query, limit);
            var ftsKeys = Keys(fts);
            var scanKeys = Keys(scan);
            var onlyFts = ftsKeys.Except(scanKeys).Take(3).ToList();
            var onlyScan = scanKeys.Except(ftsKeys).Take(3).ToList();
            var ok = onlyFts.Count == 0 && onlyScan.Count == 0;
            if (!ok) { fails++; }
            Console.WriteLine($"{(ok ? "MATCH" : "DIFF")} query={query} fts={fts.Count} scan={scan.Count}");
            if (!ok)
            {
                if (onlyFts.Count > 0) { Console.WriteLine("  only-fts: " + string.Join(", ", onlyFts)); }
                if (onlyScan.Count > 0) { Console.WriteLine("  only-scan: " + string.Join(", ", onlyScan)); }
            }
        }
        Console.WriteLine(fails == 0 ? "verify: all queries MATCH" : $"verify: {fails} DIFF");
        return fails == 0 ? 0 : 1;
    }

    public static string Bench(ModuleReader module, string query, int runs)
    {
        var cold = Time(() => FtsSearch.Search(module, query, 20));
        var samples = new List<double>();
        var details = new List<string>();
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < runs; i++)
        {
            var g0 = GC.CollectionCount(0);
            var g1 = GC.CollectionCount(1);
            var g2 = GC.CollectionCount(2);
            var sample = Time(() => FtsSearch.Search(module, query, 20));
            samples.Add(sample);
            details.Add($"{sample:F1}/g{GC.CollectionCount(0)-g0}.{GC.CollectionCount(1)-g1}.{GC.CollectionCount(2)-g2}");
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;
        samples.Sort();
        var median = samples[samples.Count / 2];
        var p95 = samples[(int)Math.Ceiling(samples.Count * 0.95) - 1];
        return $"bench query={query} runs={runs} cold={cold:F3}ms median={median:F3}ms p95={p95:F3}ms min={samples[0]:F3}ms max={samples[^1]:F3}ms alloc={allocated / (double)runs / 1024 / 1024:F1}MiB/run samples={string.Join(',', details)}";
    }

    private static double Time(Action action)
    {
        var sw = Stopwatch.StartNew();
        action();
        sw.Stop();
        return sw.Elapsed.TotalMilliseconds;
    }

    private static HashSet<string> Keys(List<FtsHit> hits)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var h in hits)
        {
            set.Add($"{h.Book} {h.Chapter}:{h.Verse}");
        }
        return set;
    }
}
