//! Разбор OSIS: минимальные документы, краевые случаи и круговая запись.

use studybible_convert::osis;
use studybible_core::text::{Chapter, Span};

/// Поток главы для сравнения: хвостовые пробелы промежутков не значимы
/// (разметка исходника их даёт или не даёт), пустые текстовые — пропускаются.
fn canon(ch: &Chapter) -> Vec<(String, Vec<String>)> {
    ch.blocks
        .iter()
        .map(|b| {
            let spans = b
                .spans
                .iter()
                .filter_map(|s| match s {
                    Span::Verse(n) => Some(format!("v{n}")),
                    Span::Text { text, style, attrs } => {
                        let t = text.trim_end();
                        (!t.is_empty()).then(|| format!("t:{style}|{attrs}|{t}"))
                    }
                    Span::Note {
                        kind, caller, text, ..
                    } => Some(format!("n:{kind}:{caller}:{text}")),
                })
                .collect();
            (b.marker.clone(), spans)
        })
        .collect()
}

/// Минимальный модуль: вехи стихов и глав, абзац, сноска, перекрёстная ссылка.
const GEN: &str = r#"<?xml version="1.0" encoding="UTF-8"?>
<osis xmlns="http://www.bibletechnologies.net/2003/OSIS/namespace">
<osisText osisIDWork="Gen" osisRefWork="Bible" xml:lang="ru">
<header><work osisWork="Gen"><title>Ген</title></work></header>
<div type="book" osisID="Gen">
<title type="main">Бытие</title>
<chapter osisID="Gen.1" sID="Gen.1"/>
<div type="section"><title>Сотворение мира</title>
<p><verse osisID="Gen.1.1" sID="Gen.1.1"/>В начале сотворил Бог небо и землю.<verse eID="Gen.1.1"/>
<verse osisID="Gen.1.2" sID="Gen.1.2"/>Земля же была<note type="x-footnote" n="+">Сноска о земле.</note> безвидна и пуста.<verse eID="Gen.1.2"/></p>
<p><verse osisID="Gen.1.3" sID="Gen.1.3"/>И сказал Бог: да будет свет.<note type="crossReference" n="-"><reference osisRef="Gen.1.1">Быт 1:1</reference></note><verse eID="Gen.1.3"/></p>
</div>
<chapter eID="Gen.1"/>
</div>
</osisText></osis>"#;

#[test]
fn roundtrip_osis() {
    let a = osis::parse(GEN).unwrap().remove(0);
    let b = osis::parse(&a.to_osis()).unwrap().remove(0);
    assert_eq!(a.code, b.code);
    assert_eq!(a.header, b.header);
    assert_eq!(
        a.chapters.iter().map(canon).collect::<Vec<_>>(),
        b.chapters.iter().map(canon).collect::<Vec<_>>(),
        "круговая запись сохраняет поток"
    );
}
