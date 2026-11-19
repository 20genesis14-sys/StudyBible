//! Разбор ссылок — краевые случаи сверх набора data/tests/references.tsv.

use studybible_core::reference::{ParseError, parse};
use studybible_core::{BookCatalog, NameProfile, Versification};

fn cat() -> &'static BookCatalog {
    BookCatalog::builtin()
}

fn syn(s: &str) -> Result<studybible_core::reference::Reference, ParseError> {
    parse(
        s,
        NameProfile::Synodal,
        Versification::builtin("rsc").unwrap(),
        cat(),
    )
}

#[test]
fn psalm_shift_rsc_to_org() {
    // Пс 22 по rsc = Пс 23 по org.
    let r = syn("Пс 22:1").unwrap();
    assert_eq!(r.osis(cat()), "Ps.22.1");
    let org = r
        .convert(
            Versification::builtin("rsc").unwrap(),
            Versification::builtin("org").unwrap(),
        )
        .unwrap();
    assert_eq!(org.osis(cat()), "Ps.23.1");

    // Пс 23 org обратно в rsc → Пс 22.
    let r = parse(
        "Ps 23:1",
        NameProfile::English,
        Versification::builtin("org").unwrap(),
        cat(),
    )
    .unwrap();
    let back = r
        .convert(
            Versification::builtin("org").unwrap(),
            Versification::builtin("rsc").unwrap(),
        )
        .unwrap();
    assert_eq!(back.osis(cat()), "Ps.22.1");
}
