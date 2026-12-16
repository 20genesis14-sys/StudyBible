//! Нормализованная модель результата вёрстки для сравнения движков.

/// Один глиф в визуальном порядке строки.
#[derive(Debug, Clone)]
pub struct GlyphRec {
    pub id: u32,
    /// advance в px (уже масштабирован под кегль).
    pub advance: f32,
    /// x-offset относительно точки пера в px, если движок его exposes; иначе 0.
    pub x_offset: f32,
    pub y_offset: f32,
    /// байтовое начало кластера в исходной строке абзаца, если доступно.
    pub cluster: Option<usize>,
    /// семейство шрифта, которым реально зашейплен глиф.
    pub font: String,
}

/// Ран одного шрифта/направления внутри строки, в визуальном порядке.
#[derive(Debug, Clone)]
pub struct RunRec {
    pub text_start: usize,
    pub text_end: usize,
    pub rtl: bool,
    pub font: String,
    pub glyphs: Vec<GlyphRec>,
}

#[derive(Debug, Clone)]
pub struct LineRec {
    pub text_start: usize,
    pub text_end: usize,
    /// runs в визуальном порядке (слева направо).
    pub runs: Vec<RunRec>,
}

/// Сравнение последовательности глифов с эталоном harfrust.
/// Возвращает список расхождений (пусто = паритет).
pub fn compare_glyphs(
    actual_ids: &[u32],
    actual_adv: &[f32],
    expect_ids: &[u32],
    expect_adv: &[f32],
    adv_tol: f32,
) -> Vec<String> {
    let mut out = Vec::new();
    if actual_ids.len() != expect_ids.len() {
        out.push(format!(
            "glyph count: actual {} vs expected {}",
            actual_ids.len(),
            expect_ids.len()
        ));
        return out;
    }
    for (i, ((&ai, &aa), (&ei, &ea))) in actual_ids
        .iter()
        .zip(actual_adv.iter())
        .zip(expect_ids.iter().zip(expect_adv.iter()))
        .enumerate()
    {
        if ai != ei {
            out.push(format!("glyph[{i}]: id actual {ai} vs expected {ei}"));
        }
        if (aa - ea).abs() > adv_tol {
            out.push(format!(
                "glyph[{i}]: advance actual {aa:.3} vs expected {ea:.3} (diff {:.4})",
                aa - ea
            ));
        }
    }
    out
}
