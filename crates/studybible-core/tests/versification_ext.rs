//! Версификации — краевые случаи разбора `.vrs` и перевода стихов.

use studybible_core::{BookCode, VerseKey, Versification};

fn k(b: &str, c: u16, v: u16) -> VerseKey {
    VerseKey::new(BookCode::new(b).unwrap(), c, v)
}

#[test]
fn mappings() {
    let rsc = Versification::builtin("rsc").unwrap();
    let org = Versification::builtin("org").unwrap();

    // Стих без явного соответствия — тот же номер.
    assert_eq!(rsc.to_org(k("GEN", 1, 1)), vec![k("GEN", 1, 1)]);

    // Пс 22:1 rsc → Пс 23:1 org.
    assert_eq!(rsc.to_org(k("PSA", 22, 1)), vec![k("PSA", 23, 1)]);
    // Обратно: Пс 23:1 org → Пс 22:1 rsc.
    assert_eq!(rsc.from_org(k("PSA", 23, 1)), vec![k("PSA", 22, 1)]);

    // Преобразование rsc → org напрямую.
    assert_eq!(rsc.convert(org, k("PSA", 22, 1)), vec![k("PSA", 23, 1)]);
    // Преобразование в ту же версификацию — идентичность.
    assert_eq!(rsc.convert(rsc, k("GEN", 1, 1)), vec![k("GEN", 1, 1)]);

    // Сегмент переносится на результат маппинга: Пс 22:1a rsc → Пс 23:1a org.
    let seg_a = VerseKey::with_segment(BookCode::new("PSA").unwrap(), 22, 1, 1);
    assert_eq!(
        rsc.convert(org, seg_a),
        vec![VerseKey::with_segment(
            BookCode::new("PSA").unwrap(),
            23,
            1,
            1
        )]
    );
    // И обратно из org в rsc сегмент сохраняется.
    let org_a = VerseKey::with_segment(BookCode::new("PSA").unwrap(), 23, 1, 1);
    assert_eq!(
        org.convert(rsc, org_a),
        vec![VerseKey::with_segment(
            BookCode::new("PSA").unwrap(),
            22,
            1,
            1
        )]
    );
}

#[test]
fn vul_dag_mappings_fixed() {
    // Вопрос 10: опечатки апстрима vul.vrs исправлены локально
    // (строки помечены «# исправлено StudyBible»).
    let vul = Versification::builtin("vul").unwrap();
    let org = Versification::builtin("org").unwrap();
    // Исправленные соответствия разобраны — в skipped их нет.
    assert!(
        !vul.skipped()
            .iter()
            .any(|s| s.contains("DAG 3:52") || s.contains("DAG 13") || s.contains("DAG 14"))
    );
    // DAG 3:52-53 → S3Y 1:30-31 (Песнь трёх отроков); стих 52
    // входит и в предыдущий диапазон 3:24-52 → S3Y 1:1-29.
    assert_eq!(
        vul.to_org(k("DAG", 3, 52)),
        vec![k("S3Y", 1, 29), k("S3Y", 1, 30)]
    );
    assert_eq!(vul.to_org(k("DAG", 3, 53)), vec![k("S3Y", 1, 31)]);
    // DAG 13 ↔ SUS 1 — постиховое соответствие 1:1-63.
    assert_eq!(vul.to_org(k("DAG", 13, 63)), vec![k("SUS", 1, 63)]);
    // DAN 13 — латинское имя Сусанны, у vul тоже отображается в SUS.
    assert_eq!(
        vul.from_org(k("SUS", 1, 63)),
        vec![k("DAN", 13, 63), k("DAG", 13, 63)]
    );
    // DAG 14 ↔ BEL 1 — 1:1-42.
    assert_eq!(vul.to_org(k("DAG", 14, 42)), vec![k("BEL", 1, 42)]);
    // Сквозная конверсия vul → org не теряет стихи Даниила-греческого.
    assert_eq!(vul.convert(org, k("DAG", 13, 63)), vec![k("SUS", 1, 63)]);
}
