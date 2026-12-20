using System;
using System.Linq;
using System.Globalization;
using StudyBible.Core;
using StudyBible.Data;

// Console smoke host: exercises the ported domain end-to-end and is the
// NativeAOT publish target proving the toolchain (arch doc §4 step 1).
if (args.Length == 4 && args[0] == "dump")
{
    using var module = ModuleReader.Open(args[1]);
    Console.Write(CanonicalDump.Chapter(module, args[2], ushort.Parse(args[3], CultureInfo.InvariantCulture)));
    return 0;
}
if (args.Length == 3 && args[0] == "ta")
{
    // M1 oracle mirror of crates packoracle "ta": canonical token/alignment lines
    // for chapters 1..50 — diffed byte-for-byte against the Rust Module::tokens/alignment output.
    static string Esc(string s) => s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n");
    using var module = ModuleReader.Open(args[1]);
    var book = args[2];
    for (ushort ch = 1; ch <= 50; ch++)
    {
        var tokens = module.ReadTokens(book, ch);
        var align = module.ReadAlignment(book, ch);
        if (tokens.Count == 0 && align.Count == 0)
        {
            continue;
        }
        foreach (var t in tokens)
        {
            Console.WriteLine($"T {ch} {t.Verse} {t.Seq} {Esc(t.Surface)} {Esc(t.Lemma)} {Esc(t.Strong)} {Esc(t.Morph)} {Esc(t.Gloss)}");
        }
        foreach (var a in align)
        {
            Console.WriteLine($"A {ch} {a.Verse} {a.TokenSeq} {a.Block} {a.Span}");
        }
    }
    return 0;
}
if (args.Length == 3 && args[0] == "mkfts")
{
    // M5 reproducible index builder: unpack a copy of the source module and add the
    // embedded FTS5 table per docs/spec/05-module-format-v1.md (book/chapter/verse
    // UNINDEXED, norm = for_search of the collapsed verse text, tokenize unicode61).
    Console.WriteLine(FtsIndexTool.Build(args[1], args[2]));
    return 0;
}
if (args.Length >= 3 && args[0] == "fts")
{
    var limit = args.Length > 3 ? int.Parse(args[3], CultureInfo.InvariantCulture) : 20;
    using var module = ModuleReader.Open(args[1]);
    foreach (var hit in FtsSearch.Search(module, args[2], limit))
    {
        Console.WriteLine($"{hit.Book} {hit.Chapter}:{hit.Verse} {hit.Snippet}");
    }
    return 0;
}
if (args.Length >= 2 && args[0] == "ftsverify")
{
    var limit = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 100000;
    using var module = ModuleReader.Open(args[1]);
    return FtsVerify.Run(module, limit);
}
if (args.Length == 4 && args[0] == "ftsbench")
{
    using var module = ModuleReader.Open(args[1]);
    Console.WriteLine(FtsVerify.Bench(module, args[2], int.Parse(args[3], CultureInfo.InvariantCulture)));
    return 0;
}
if (args.Length == 5 && args[0] == "layers")
{
    // M8 real-module layer demo: one batched chapter load of layer.xrefs + layer.compare.
    using var xrefs = ModuleReader.Open(args[1]);
    using var compare = ModuleReader.Open(args[2]);
    var registry = new StudyBible.App.ContributionRegistry();
    var pipeline = new StudyBible.App.ChapterDataPipeline(registry);
    pipeline.RegisterLayer(new StudyBible.App.XrefsLayer(), order: 20);
    pipeline.RegisterLayer(new StudyBible.App.CompareLayer(), order: 10);
    var source = new StudyBible.App.ModuleLayerDataSource(xrefs, compare);
    var data = pipeline.LoadAsync(
        new StudyBible.App.ChapterRef(args[3], int.Parse(args[4], CultureInfo.InvariantCulture)),
        new[] { "layer.xrefs", "layer.compare" }, source, System.Threading.CancellationToken.None).GetAwaiter().GetResult();
    var xr = (System.Collections.Generic.IReadOnlyList<(ushort Verse, string Text)>)data.Layers["layer.xrefs"]["xrefs"]!;
    var cv = (System.Collections.Generic.IReadOnlyDictionary<ushort, string>)data.Layers["layer.compare"]["compare-verses"]!;
    Console.WriteLine($"layers: queries={data.QueryCount} xrefs={xr.Count} compare-verses={cv.Count} reads={source.ReadsExecuted}");
    foreach (var row in xr.Take(3))
    {
        Console.WriteLine($"xref {data.Chapter}:{row.Verse} {row.Text}");
    }
    return 0;
}
if (args.Length == 5 && args[0] == "layernav")
{
    // M8 cancellation demo over REAL modules: fast navigation GEN 1→2→3 with a deliberate
    // per-need delay (harness only) so the stale batches die observably mid-pass.
    using var xrefs = ModuleReader.Open(args[1]);
    using var compare = ModuleReader.Open(args[2]);
    var registry = new StudyBible.App.ContributionRegistry();
    var pipeline = new StudyBible.App.ChapterDataPipeline(registry);
    pipeline.RegisterLayer(new StudyBible.App.XrefsLayer(), order: 20);
    pipeline.RegisterLayer(new StudyBible.App.CompareLayer(), order: 10);
    var source = new StudyBible.App.ModuleLayerDataSource(xrefs, compare, perNeedDelay: int.Parse(args[4], CultureInfo.InvariantCulture));
    var loader = new StudyBible.App.ChapterNavigationLoader(pipeline, source, new[] { "layer.xrefs", "layer.compare" });
    var book = args[3];
    var t1 = loader.NavigateAsync(new StudyBible.App.ChapterRef(book, 1));
    var t2 = loader.NavigateAsync(new StudyBible.App.ChapterRef(book, 2));
    var t3 = loader.NavigateAsync(new StudyBible.App.ChapterRef(book, 3));
    System.Threading.Tasks.Task.WhenAll(t1, t2, t3).GetAwaiter().GetResult();
    var finalChapter = loader.Data?.Chapter.ToString() ?? "none";
    Console.WriteLine($"layernav: started={loader.Started} completed={loader.Completed} cancelled={loader.Cancelled} discarded={loader.Discarded} final={finalChapter} reads={source.ReadsExecuted}");
    return loader.Data?.Chapter.Chapter == 3 && loader.Completed == 1 ? 0 : 1;
}
var catalog = BookCatalog.Builtin;
var rsc = Versification.Builtin("rsc")!;
var org = Versification.Builtin("org")!;
var reference = ReferenceParse.Parse("Ин 3:16", NameProfile.Synodal, rsc, catalog);
Console.WriteLine($"ref: {reference.Osis(catalog)} vrs={reference.VersificationKey}");
var converted = reference.Convert(rsc, org)!;
Console.WriteLine($"org: {converted.Osis(catalog)}");
Console.WriteLine($"norm: {Normalize.ForSearch("Ёлка ИЕГОВА мой мои")}");
Console.WriteLine($"books: {catalog.Books.Count}, rsc skipped: {rsc.Skipped.Count}");
// Tier-composer path inside the AOT binary: AwAUI shaper behind the Core interface.
var shaper = new StudyBible.UI.AwAUI.AwAuiTextShaper();
byte[] fontBytes;
using (var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("StudyBible.Smoke.NotoSerifHebrew.ttf")!)
using (var ms = new System.IO.MemoryStream())
{
    stream.CopyTo(ms);
    fontBytes = ms.ToArray();
}
shaper.AddFont(0, fontBytes);
var shaped = shaper.Shape(0, "בְּ⁠רֵאשִׁ֖ית", ShapeScript.Hebrew, true);
Console.WriteLine($"shape: advance={shaped.Advance} glyphs={shaped.Glyphs.Count} upem={shaper.UnitsPerEm(0)}");

var acc = DictAccentor.Builtin;
Console.WriteLine($"accent: {acc.AccentText("В начале сотворил Бог небо и землю.")}");
return 0;
