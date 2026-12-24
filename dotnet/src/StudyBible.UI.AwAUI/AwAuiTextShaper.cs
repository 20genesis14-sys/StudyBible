// Thin adapter of AwAUI.Text onto StudyBible.Core.ITextShaper.
// NFC-normalizes at the data boundary (UnicodeNormalization.ComposeNfc — pure C#,
// InvariantGlobalization-safe), shapes at size = upem so logical pixels equal font
// units, and flips the y-axis: AwAUI is y-down, the interface contract is harfrust y-up.
using System;
using System.Collections.Generic;
using AwAUI.Text;
using AwAUI.Text.OpenType;
using AwAUI.Text.Shaping;
using AwAUI.Unicode;
using StudyBible.Core;

namespace StudyBible.UI.AwAUI;

public sealed class AwAuiTextShaper : ITextShaper
{
    /// <summary>Entries one generation holds: more than a long chapter's distinct word forms
    /// plus the nearby chapters of a reading session, without growing across a library scan.
    /// This is an entry-count bound, not a byte cap: the spread of the nine scene-end samples is
    /// ~366.6-414.5 B/entry (incl. before full-oshb 414.5 B/entry, raw-cache-probe.txt:6); paired
    /// after full-oshb 393.9 B/entry gives 16 384 x 393.9 B ~= 6.15 MiB, inside 5.7-6.5 MiB of
    /// managed memory at the 2 x 8192 ceiling, and even if
    /// every entry were one of the shipped originals' longest 25-glyph words it would be
    /// ~12-13 MiB.</summary>
    public const int GenerationCapacity = 8192;

    private readonly Dictionary<uint, OpenTypeFace> _faces = new();
    private Dictionary<Key, ShapedWord> _cache = new();
    private Dictionary<Key, ShapedWord> _previous = new();

    public ulong CacheHits { get; private set; }
    public ulong CacheMisses { get; private set; }

    /// <summary>Shaped words the cache holds, both generations.</summary>
    public int CacheCount => _cache.Count + _previous.Count;

    public void AddFont(uint fontId, byte[] ttfBytes)
    {
        _faces[fontId] = OpenTypeFace.Load(ttfBytes);
        // Cached shapes carry the face's glyph ids and advances, so any font registration
        // drops both generations for every face (fonts are registered once at process start).
        _cache.Clear();
        _previous.Clear();
    }

    public int UnitsPerEm(uint fontId) => _faces[fontId].Metrics.UnitsPerEm;

    public ShapedWord Shape(uint fontId, string text, ShapeScript script, bool rightToLeft)
    {
        var resolvedScript = script switch
        {
            ShapeScript.Hebrew => Script.Hebrew,
            ShapeScript.Greek => Script.Greek,
            _ => Script.Cyrillic,
        };
        var key = new Key(fontId, text, resolvedScript, rightToLeft);
        if (_cache.TryGetValue(key, out var hit))
        {
            CacheHits++;
            return hit;
        }
        if (_previous.Remove(key, out hit))
        {
            CacheHits++;
            Admit(key, hit);
            return hit;
        }
        CacheMisses++;
        var face = _faces[fontId];
        string nfc = UnicodeNormalization.ComposeNfc(text);
        var request = new ShapeRequest(nfc.AsSpan(), face, face.Metrics.UnitsPerEm)
        {
            Script = resolvedScript,
            RightToLeft = rightToLeft,
        };
        var run = OpenTypeShaper.Instance.Shape(in request);
        var glyphs = new List<ShapedGlyph>(run.Glyphs.Length);
        int advance = 0;
        for (int i = 0; i < run.Glyphs.Length; i++)
        {
            int xa = (int)Math.Round(run.Advances[i].X);
            // harfbuzz-compatible fallback for space separators missing from the font cmap:
            // harfbuzz synthesizes their advance from Unicode em ratios (U+2009 thin space =
            // upem/5, confirmed against the Rust crate's harfrust output on the ruth fixture),
            // while AwAUI substitutes a wider fallback. The tier composer joins surplus original
            // words into clusters with U+2009, so this edge is on the golden path.
            int cl = run.Clusters[i];
            if (cl >= 0 && cl < nfc.Length && nfc[cl] >= '\u2000' && nfc[cl] <= '\u200A'
                && !face.TryGetGlyph(nfc[cl], out _))
            {
                int upem = face.Metrics.UnitsPerEm;
                xa = nfc[cl] switch
                {
                    '\u2000' or '\u2002' => upem / 2,
                    '\u2001' or '\u2003' => upem,
                    '\u2004' => upem / 3,
                    '\u2005' => upem / 4,
                    '\u2006' => upem / 6,
                    '\u2009' => upem / 5,
                    '\u200A' => upem / 10,
                    _ => upem / 4, // U+2007 figure / U+2008 punctuation — best-effort, unused in our pipeline
                };
            }
            // y-axis inversion vs AwAUI (y-down) to match the harfrust y-up contract
            int ya = -(int)Math.Round(run.Advances[i].Y);
            int xo = (int)Math.Round(run.Offsets[i].X);
            int yo = -(int)Math.Round(run.Offsets[i].Y);
            glyphs.Add(new ShapedGlyph(run.Glyphs[i], (uint)run.Clusters[i], xa, ya, xo, yo));
            advance += xa;
        }
        var shaped = new ShapedWord(advance, glyphs);
        Admit(key, shaped);
        return shaped;
    }

    // Two generations keep the cache bounded: filling the current one demotes the last, so the
    // words on screen are never evicted by the ones scrolled past. A hit in the older generation
    // is promoted without shaping again (same policy as InterlinearWordLayouts).
    private void Admit(Key key, ShapedWord shaped)
    {
        if (_cache.Count >= GenerationCapacity)
        {
            _previous.Clear();
            (_previous, _cache) = (_cache, _previous);
        }
        _cache[key] = shaped;
    }

    private readonly record struct Key(uint Font, string Text, Script ResolvedScript, bool RightToLeft);
}
