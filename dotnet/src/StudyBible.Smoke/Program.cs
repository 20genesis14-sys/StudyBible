using System;
using StudyBible.Core;

// Console smoke host: exercises the ported domain end-to-end and is the
// NativeAOT publish target proving the toolchain (arch doc §4 step 1).
var catalog = BookCatalog.Builtin;
var rsc = Versification.Builtin("rsc")!;
var org = Versification.Builtin("org")!;
var reference = ReferenceParse.Parse("Ин 3:16", NameProfile.Synodal, rsc, catalog);
Console.WriteLine($"ref: {reference.Osis(catalog)} vrs={reference.VersificationKey}");
var converted = reference.Convert(rsc, org)!;
Console.WriteLine($"org: {converted.Osis(catalog)}");
Console.WriteLine($"norm: {Normalize.ForSearch("Ёлка ИЕГОВА мой мои")}");
Console.WriteLine($"books: {catalog.Books.Count}, rsc skipped: {rsc.Skipped.Count}");
var acc = DictAccentor.Builtin;
Console.WriteLine($"accent: {acc.AccentText("В начале сотворил Бог небо и землю.")}");
