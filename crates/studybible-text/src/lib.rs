//! `studybible-text` — собственный текстовый движок StudyBible
//! (ADR 0021): модель токенов и связей оригинал↔перевод, шейпинг
//! целых слов harfrust'ом с кэшем, ярусный composer.
//!
//! Вертикальный срез этапов 0–2b: книга Руфь/Иона из ru_rob (USFM
//! с `\zaln`-выравниванием), двухъярусная раскладка главы в боксы,
//! дальше боксы рисует Flutter `CustomPainter`.

pub mod bidi;
pub mod layout;
pub mod model;
pub mod shape;

pub use bidi::{Run, ScriptClass, split_runs, trim_trailing_ws_end, visual_order};
pub use layout::{ChapterLayout, LayoutConfig, Tier, WordBox, hit_test, layout_chapter};
pub use model::{AlignUnit, Book, Lang, Token, TokenId, Verse, parse_usfm};
pub use shape::{FontSet, ShapedWord, Shaper};

