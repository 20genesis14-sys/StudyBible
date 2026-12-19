// Port of the shaping boundary of crates/studybible-text (shape.rs) as an interface.
// The shaper itself is NOT ported — it lives in AwAUI.Text; UI.AwAUI provides the adapter.
// All glyph values are in font units (upem), y-axis UP (harfrust convention), so that
// golden fixtures from harfrust compare directly; adapters flip signs internally if needed.
using System.Collections.Generic;

namespace StudyBible.Core;

public enum ShapeScript
{
    Cyrillic,
    Greek,
    Hebrew,
    Other,
}

public readonly record struct ShapedGlyph(
    uint GlyphId,
    uint Cluster,
    int XAdvance,
    int YAdvance,
    int XOffset,
    int YOffset);

public sealed record ShapedWord(int Advance, IReadOnlyList<ShapedGlyph> Glyphs);

public interface ITextShaper
{
    /// Units per em of a registered font. Font ids are owned by the adapter.
    int UnitsPerEm(uint fontId);

    /// Shape one word. The word is never split before shaping.
    ShapedWord Shape(uint fontId, string text, ShapeScript script, bool rightToLeft);
}
