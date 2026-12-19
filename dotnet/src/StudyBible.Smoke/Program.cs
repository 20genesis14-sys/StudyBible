using System;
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
