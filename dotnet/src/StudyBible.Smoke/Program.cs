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
    return;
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
