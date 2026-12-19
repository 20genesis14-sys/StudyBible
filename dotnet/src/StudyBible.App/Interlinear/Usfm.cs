// Port of crates/studybible-text/src/model.rs — token model of the original<->translation
// word alignment and the USFM \\zaln parser (ru_rob, unfoldingWord CC BY-SA 4.0).
// Token ids are stable within a book (deterministic parse order).
using System.Collections.Generic;

namespace StudyBible.App.Interlinear;

public enum AlignLang
{
    Ru,
    Heb,
    Grk,
    Other,
}

public readonly record struct Token(
    uint Id,
    string Text,
    AlignLang Lang,
    string Strong,
    string Lemma,
    string Morph,
    uint Chapter,
    uint Verse,
    bool IsOriginal);

public sealed class AlignUnit
{
    public List<uint> Translations { get; } = new();
    public List<uint> Originals { get; } = new();
}

public sealed class AlignVerse
{
    public uint Chapter { get; init; }
    public uint Verse { get; init; }
    public List<uint> Tokens { get; init; } = new();
    public List<AlignUnit> Units { get; init; } = new();
}

public sealed class UsfmBook
{
    public List<Token> Tokens { get; } = new();
    public List<(uint Chapter, List<AlignVerse> Verses)> Chapters { get; set; } = new();
}

public static class UsfmParser
{
    private static readonly char[] Punct = { ',', '.', ';', ':', '?', '!', '\u2014', '\u2013', '\u00BB', '\u00AB', ')', '(', '\u2026' };

    private static bool IsPunctOnly(string s)
    {
        foreach (char c in s)
        {
            bool hit = false;
            foreach (char p in Punct)
                if (c == p) { hit = true; break; }
            if (!hit) return false;
        }
        return true;
    }

    private static string? Attr(string attrs, string key)
    {
        string pat = key + "=\"";
        int i = attrs.IndexOf(pat, System.StringComparison.Ordinal);
        if (i < 0) return null;
        i += pat.Length;
        int end = attrs.IndexOf('"', i);
        if (end < 0) return null;
        return attrs.Substring(i, end - i);
    }

    private static AlignLang LangOfStrong(string strong)
    {
        if (strong.Contains('H')) return AlignLang.Heb;
        if (strong.Contains('G')) return AlignLang.Grk;
        return AlignLang.Other;
    }

    private static void FlushVerse(uint curVs, uint curCh, List<AlignUnit> units, List<uint> verseTokens, List<AlignVerse> verses)
    {
        if (curVs == 0) return;
        verses.Add(new AlignVerse
        {
            Chapter = curCh,
            Verse = curVs,
            Tokens = new List<uint>(verseTokens),
            Units = new List<AlignUnit>(units),
        });
        units.Clear();
        verseTokens.Clear();
    }

    private static void FlushChapter(uint curCh, List<AlignVerse> verses, List<(uint, List<AlignVerse>)> chapters)
    {
        if (curCh == 0) return;
        chapters.Add((curCh, new List<AlignVerse>(verses)));
        verses.Clear();
    }

    /// Parse a ru_rob USFM book with \\zaln alignment. Nested \\zaln-s merge into the
    /// outermost anchor unit; \\w words outside \\zaln are standalone units; lone
    /// punctuation between markers glues to the previous translation token.
    public static UsfmBook Parse(string src)
    {
        var book = new UsfmBook();
        uint curCh = 0, curVs = 0;
        var units = new List<AlignUnit>();
        var verseTokens = new List<uint>();
        var verses = new List<AlignVerse>();
        var chapters = new List<(uint, List<AlignVerse>)>();
        var zalnStack = new List<int>();

        uint PushToken(string text, AlignLang lang, bool isOrig, string strong, string lemma, string morph)
        {
            uint id = (uint)book.Tokens.Count;
            book.Tokens.Add(new Token(id, text, lang, strong, lemma, morph, curCh, curVs, isOrig));
            verseTokens.Add(id);
            return id;
        }

        void GluePunct(string body)
        {
            string frag = body.Trim();
            if (frag.Length == 0 || !IsPunctOnly(frag)) return;
            if (verseTokens.Count == 0) return;
            int last = (int)verseTokens[verseTokens.Count - 1];
            if (book.Tokens[last].IsOriginal) return;
            book.Tokens[last] = book.Tokens[last] with { Text = book.Tokens[last].Text + frag };
        }

        int i = 0, n = src.Length;
        while (i < n)
        {
            if (src[i] != '\\')
            {
                int start = i;
                while (i < n && src[i] != '\\') i++;
                GluePunct(src.Substring(start, i - start));
                continue;
            }
            int mstart = i + 1;
            int j = mstart;
            while (j < n && (char.IsAsciiLetterOrDigit(src[j]) || src[j] == '*' || src[j] == '+' || src[j] == '-')) j++;
            string marker = src.Substring(mstart, j - mstart);
            int bstart = j;
            int k = bstart;
            while (k < n && src[k] != '\\') k++;
            string body = src.Substring(bstart, k - bstart);

            if (marker == "*" || marker.EndsWith('*'))
            {
                GluePunct(body);
                i = k;
                continue;
            }

            switch (marker)
            {
                case "c":
                    FlushVerse(curVs, curCh, units, verseTokens, verses);
                    curVs = 0;
                    FlushChapter(curCh, verses, chapters);
                    uint.TryParse(body.Trim(), out curCh);
                    break;
                case "v":
                    FlushVerse(curVs, curCh, units, verseTokens, verses);
                    {
                        curVs = 0;
                        int ti = 0;
                        while (ti < body.Length && char.IsWhiteSpace(body[ti])) ti++;
                        int tstart = ti;
                        while (ti < body.Length && char.IsDigit(body[ti])) ti++;
                        if (ti > tstart) uint.TryParse(body.Substring(tstart, ti - tstart), out curVs);
                    }
                    break;
                case "zaln-s":
                    {
                        string content = Attr(body, "x-content") ?? "";
                        string strong = Attr(body, "x-strong") ?? "";
                        string lemma = Attr(body, "x-lemma") ?? "";
                        string morph = Attr(body, "x-morph") ?? "";
                        var lang = LangOfStrong(strong);
                        int unitIdx;
                        if (zalnStack.Count == 0)
                        {
                            units.Add(new AlignUnit());
                            unitIdx = units.Count - 1;
                        }
                        else
                        {
                            unitIdx = zalnStack[0];
                        }
                        if (content.Length > 0)
                        {
                            uint id = PushToken(content, lang, true, strong, lemma, morph);
                            units[unitIdx].Originals.Add(id);
                        }
                        zalnStack.Add(unitIdx);
                    }
                    break;
                case "zaln-e":
                    if (zalnStack.Count > 0) zalnStack.RemoveAt(zalnStack.Count - 1);
                    break;
                case "w":
                    {
                        string w = body.TrimStart();
                        int pipe = w.IndexOf('|');
                        if (pipe >= 0) w = w.Substring(0, pipe);
                        w = w.TrimEnd();
                        if (w.Length > 0)
                        {
                            uint id = PushToken(w, AlignLang.Ru, false, "", "", "");
                            if (zalnStack.Count > 0)
                            {
                                units[zalnStack[0]].Translations.Add(id);
                            }
                            else
                            {
                                var u = new AlignUnit();
                                u.Translations.Add(id);
                                units.Add(u);
                            }
                        }
                    }
                    break;
            }
            i = k;
        }
        FlushVerse(curVs, curCh, units, verseTokens, verses);
        FlushChapter(curCh, verses, chapters);
        book.Chapters = chapters;
        return book;
    }
}
