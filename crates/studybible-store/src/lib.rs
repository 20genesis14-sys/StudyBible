//! Хранилище StudyBible: модуль на SQLite v1 и его безопасное открытие (ADR 0003).
//!
//! Схема: `meta` (ключ–значение), `books` (коды в порядке модуля),
//! `blocks`/`spans` (поток чтения), `verses` (плоский текст стихов для кэша и вывода).
//! FTS-индекс — локальный кэш (`search.rs`); у модуля с таблицей `fts`
//! (ADR 0016) поиск идёт прямо по ней.

pub mod cache;
mod derive;
mod hash;
pub mod module;
pub mod pack;
pub mod sbz;
pub mod search;
pub mod userdata;

pub use derive::{LINKS_EXTRA_SCHEMA, ensure_search_indexes};
pub use module::{
    Alignment, Link, Mark, Meta, Module, ModuleError, ModuleWriter, Reading, Token, Variant,
    XrefTarget,
};
pub use search::{
    Hit, STRONG_FAST_EXTRA_SQL, STRONG_FAST_LINKS_SQL, STRONG_LAYER_SQL, SearchIndex, StrongHit,
};
pub use userdata::{
    Anchor, Bind, Entry, ImportStats, Kind, RelinkStats, UserData, UserError, canon_range,
};
