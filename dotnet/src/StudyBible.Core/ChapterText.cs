using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace StudyBible.Core;

/// <summary>Reading flow of a chapter (ADR 0007): blocks and inline spans.
/// Markers are stored as in USFM (<c>p</c>, <c>q1</c>, <c>s1</c>, <c>d</c>, <c>add</c>, <c>wj</c>, <c>nd</c>, <c>w</c>…)
/// so the USFM subset round-trips.</summary>
public sealed class Block
{
    /// <summary>USFM marker of the block; empty — continuation without an explicit marker.</summary>
    public string Marker { get; set; } = string.Empty;

    public List<Span> Spans { get; set; } = new();

    public BlockKind Kind
    {
        get
        {
            var baseMarker = Marker.TrimEnd("0123456789".ToCharArray());
            return baseMarker switch
            {
                "q" or "qr" or "qc" or "qm" or "qd" => BlockKind.Poetry,
                "s" or "ms" or "mr" or "r" or "sr" or "sp" or "cl" or "qa" or "sd" => BlockKind.Heading,
                "is" or "iis" or "imt" or "imte" or "mt" or "mte" or "ih" => BlockKind.Heading,
                "d" => BlockKind.Superscription,
                "b" => BlockKind.Blank,
                _ => BlockKind.Paragraph,
            };
        }
    }
}

public abstract record Span
{
    /// <summary>Start of a verse.</summary>
    public sealed record Verse(ushort Number) : Span;

    public sealed record Text(string Content, string Style, string Attrs) : Span;

    /// <summary>Footnote (<c>f</c>) or cross-reference (<c>x</c>).</summary>
    public sealed record Note(char KindChar, string Caller, string Content, string Attrs) : Span;
}

public sealed class Chapter
{
    public ushort Number { get; set; }

    public List<Block> Blocks { get; set; } = new();

    /// <summary>Plain verse texts of the chapter without notes and headings; the superscription is verse 0.</summary>
    public List<(ushort Number, string Text)> VerseTexts()
    {
        var outList = new List<(ushort, string)>();
        ushort? current = null;
        foreach (var block in Blocks)
        {
            var kind = block.Kind;
            if (kind == BlockKind.Heading)
            {
                continue;
            }
            if (kind == BlockKind.Superscription && current is null)
            {
                current = 0;
                outList.Add((0, string.Empty));
            }
            foreach (var span in block.Spans)
            {
                switch (span)
                {
                    case Span.Verse verse:
                        current = verse.Number;
                        outList.Add((verse.Number, string.Empty));
                        break;
                    case Span.Text text when current is not null:
                    {
                        var last = outList[^1];
                        var t = last.Item2;
                        if (t.Length > 0 && !t.EndsWith(' ') &&
                            !(text.Content.StartsWith(' ') || text.Content.StartsWith(',') || text.Content.StartsWith('.') ||
                              text.Content.StartsWith(';') || text.Content.StartsWith(':') || text.Content.StartsWith('!') ||
                              text.Content.StartsWith('?')))
                        {
                            t += " ";
                        }
                        t += text.Content;
                        outList[outList.Count - 1] = (last.Item1, t);
                        break;
                    }
                }
            }
            if (outList.Count > 0)
            {
                var last = outList[^1];
                if (last.Item2.Length > 0 && !last.Item2.EndsWith(' '))
                {
                    outList[outList.Count - 1] = (last.Item1, last.Item2 + " ");
                }
            }
        }
        for (var i = 0; i < outList.Count; i++)
        {
            outList[i] = (outList[i].Item1, TextTools.CollapseSpaces(outList[i].Item2));
        }
        // Rust: retain(|(n, t)| *n != 0 || !t.is_empty()) — drop empty superscriptions.
        outList.RemoveAll(x => x.Item1 == 0 && x.Item2.Length == 0);
        return outList;
    }

    public string? VerseText(ushort verse)
    {
        foreach (var (n, t) in VerseTexts())
        {
            if (n == verse)
            {
                return t;
            }
        }
        return null;
    }

    public ushort LastVerse() => VerseTexts().Select(x => x.Number).DefaultIfEmpty((ushort)0).Max();
}

/// <summary>Block kind for output and for verse text selection.</summary>
public enum BlockKind
{
    Paragraph,
    Poetry,
    /// <summary>Section heading — not part of verse text.</summary>
    Heading,
    /// <summary>Psalm superscription — the text of verse 0.</summary>
    Superscription,
    Blank,
}

public static class TextTools
{
    /// <summary>Word tokenizer version (ADR 0025): a markup layer binding stores
    /// the tokenizer version and applies only on a match.</summary>
    public const string WordsVersion = "w1";

    /// <summary>
    /// Tokenization <c>w1</c>: verse words for markup layers (links.word is the
    /// ordinal in this list, from zero). Tokens split on whitespace; edge
    /// punctuation is stripped, inner punctuation survives; tokens without
    /// letters/digits are not words and skip numbering.
    /// </summary>
    public static List<string> Words(string text)
    {
        var result = new List<string>();
        foreach (var token in SplitWhitespace(text))
        {
            var start = 0;
            var end = token.Length;
            while (start < end && !char.IsLetterOrDigit(token[start]))
            {
                start++;
            }
            while (end > start && !char.IsLetterOrDigit(token[end - 1]))
            {
                end--;
            }
            if (end > start)
            {
                result.Add(token.Substring(start, end - start));
            }
        }
        return result;
    }

    /// <summary>Whitespace runs → one space, no edge spaces or spaces before punctuation.</summary>
    public static string CollapseSpaces(string s)
    {
        if (s.Length == 0 || s[0] == ' ' || s[^1] == ' ')
        {
            return Collapse(s);
        }
        return IsCollapsed(s) ? s : Collapse(s);
    }

    private static string Collapse(string s)
    {
        var outSb = new StringBuilder(s.Length);
        var i = 0;
        while (i < s.Length)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i]))
            {
                i++;
            }
            if (i >= s.Length)
            {
                break;
            }
            var start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i]))
            {
                i++;
            }
            if (outSb.Length > 0 && !IsPunctuationOrCloser(s[start]))
            {
                outSb.Append(' ');
            }
            outSb.Append(s, start, i - start);
        }
        return outSb.ToString();
    }

    private static bool IsCollapsed(string s)
    {
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c != ' ')
            {
                if (char.IsWhiteSpace(c))
                {
                    return false;
                }
                continue;
            }
            if (i == 0 || i == s.Length - 1 || s[i - 1] == ' ' || IsPunctuationOrCloser(s[i + 1]))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsPunctuationOrCloser(char c) =>
        c is ',' or '.' or ';' or ':' or '!' or '?' or ')' or '»' or '”';

    internal static IEnumerable<string> SplitWhitespace(string s)
    {
        var i = 0;
        while (i < s.Length)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i]))
            {
                i++;
            }
            var start = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i]))
            {
                i++;
            }
            if (start < i)
            {
                yield return s.Substring(start, i - start);
            }
        }
    }
}
