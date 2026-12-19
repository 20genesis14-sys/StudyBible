using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using StudyBible.Core;

namespace StudyBible.Data;

/// <summary>
/// Canonical sbm-chapter-dump-v1 serializer used only for the Rust byte-parity oracle.
/// Newlines are LF; strings are UTF-8 with a tiny JSON-like escape set.
/// </summary>
public static class CanonicalDump
{
    private static readonly IComparer<string> Utf8ByteOrder = Comparer<string>.Create(CompareUtf8);

    public static string Chapter(ModuleReader reader, string bookCode, ushort chapterNumber)
    {
        var chapter = reader.ReadChapter(bookCode, chapterNumber);
        if (chapter is null)
        {
            throw ModuleException.BadFormat($"no chapter {bookCode} {chapterNumber}");
        }
        var meta = reader.Meta;
        var outText = new StringBuilder(64 * 1024);
        outText.Append("sbm-chapter-dump-v1\n");
        outText.Append("module id=").Q(meta.Id)
            .Append(" title=").Q(meta.Title)
            .Append(" language=").Q(meta.Language)
            .Append(" direction=").Q(meta.Direction)
            .Append(" versification=").Q(meta.Versification)
            .Append(" name_profile=").Q(meta.NameProfile)
            .Append(" book_order=").Q(meta.BookOrder)
            .Append(" version=").Q(meta.Version)
            .Append(" required=").Q(string.Join(',', meta.Required))
            .Append(" span_pack=").Append(reader.HasSpanPack ? "1" : "0")
            .Append('\n');
        foreach (var pair in meta.Raw.OrderBy(p => p.Key, Utf8ByteOrder))
        {
            outText.Append("meta ").Q(pair.Key).Append('=').Q(pair.Value).Append('\n');
        }
        foreach (var book in reader.Books)
        {
            outText.Append("book ").Q(book.Code)
                .Append(" id=").Append(book.BookId.ToString(CultureInfo.InvariantCulture))
                .Append(" ord=").Append(book.Order.ToString(CultureInfo.InvariantCulture))
                .Append(" title=").Q(book.Title)
                .Append('\n');
        }
        foreach (var header in reader.ReadBookHeaders(bookCode))
        {
            outText.Append("header ").Q(header.Key).Append('=').Q(header.Value).Append('\n');
        }
        outText.Append("chapter ").Q(bookCode).Append(' ').Append(chapterNumber.ToString(CultureInfo.InvariantCulture)).Append('\n');
        var rawVerses = reader.ReadRawVerseTexts(bookCode, chapterNumber);
        foreach (var pair in rawVerses)
        {
            outText.Append("rawverse ").Append(pair.Key.ToString(CultureInfo.InvariantCulture)).Append(' ').Q(pair.Value).Append('\n');
        }

        ushort? currentVerse = null;
        var spanCount = 0;
        for (var blockIndex = 0; blockIndex < chapter.Blocks.Count; blockIndex++)
        {
            var block = chapter.Blocks[blockIndex];
            outText.Append("block ").Append(blockIndex.ToString(CultureInfo.InvariantCulture)).Append(' ').Q(block.Marker).Append('\n');
            foreach (var span in block.Spans)
            {
                spanCount++;
                switch (span)
                {
                    case Span.Verse verse:
                        currentVerse = verse.Number;
                        outText.Append("span v num=").Append(verse.Number.ToString(CultureInfo.InvariantCulture))
                            .Append(" verse=").Append(verse.Number.ToString(CultureInfo.InvariantCulture)).Append('\n');
                        break;
                    case Span.Text text:
                        outText.Append("span t verse=").Append(VerseTag(currentVerse))
                            .Append(" style=").Q(text.Style)
                            .Append(" attrs=").Q(text.Attrs)
                            .Append(" text=").Q(text.Content)
                            .Append('\n');
                        break;
                    case Span.Note note:
                        outText.Append("span n kind=").Append(note.KindChar)
                            .Append(" verse=").Append(VerseTag(currentVerse))
                            .Append(" caller=").Q(note.Caller)
                            .Append(" attrs=").Q(note.Attrs)
                            .Append(" text=").Q(note.Content)
                            .Append('\n');
                        break;
                }
            }
        }
        outText.Append("stats blocks=").Append(chapter.Blocks.Count.ToString(CultureInfo.InvariantCulture))
            .Append(" spans=").Append(spanCount.ToString(CultureInfo.InvariantCulture))
            .Append(" rawverses=").Append(rawVerses.Count.ToString(CultureInfo.InvariantCulture))
            .Append('\n');
        outText.Append("end\n");
        return outText.ToString();
    }

    private static int CompareUtf8(string left, string right)
    {
        var leftBytes = Encoding.UTF8.GetBytes(left);
        var rightBytes = Encoding.UTF8.GetBytes(right);
        var shared = Math.Min(leftBytes.Length, rightBytes.Length);
        for (var i = 0; i < shared; i++)
        {
            if (leftBytes[i] != rightBytes[i])
            {
                return leftBytes[i].CompareTo(rightBytes[i]);
            }
        }
        return leftBytes.Length.CompareTo(rightBytes.Length);
    }

    private static string VerseTag(ushort? verse) =>
        verse?.ToString(CultureInfo.InvariantCulture) ?? "-";

    private static StringBuilder Q(this StringBuilder builder, string value)
    {
        builder.Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': builder.Append("\\\\"); break;
                case '"': builder.Append("\\\""); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (c < ' ')
                    {
                        builder.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(c);
                    }
                    break;
            }
        }
        builder.Append('"');
        return builder;
    }
}
