#!/usr/bin/env python3
"""Перепривязка слоя engbsb-strongs к обновлённому тексту BSB-2025.

Слой адресует слова перевода индексами токенизатора w1. Между редакцией
eBible-2022 (старый engbsb) и USFM-2025 изменилось ~2.4 тыс. стихов —
индексы слов в них сдвинулись, поэтому ссылки пересаживаются через
выравнивание слов (LCS): совпавшие слова наследуют ссылку со своим
payload (ref/strong/conf/flags/source), несовпавшие — в квитанцию.

Особый случай: надписания псалмов. В старом модуле заголовок — стих 0,
в новом он слит со стихом 1 — для таких глав выравнивается конкатенация
[v0 + v1] → новый v1.

Вход:  старый модуль (bak-2022), новый модуль, старый слой .sbz.
Выход: <слой>.sb со ссылками на новые w1 + receipt JSON.

Установка результата (проверено 19.10.2026):
    studybible module reindex <out-слой>.sb --out <данные>/modules/<id>-strongs.sbz
`rehash` не нужен: у слоя нет потока чтения, поэтому content_hash пустой
по построению (e3b0c442…). `reindex` добавит индекс и `links_extra`,
упакует в SBZ1/zstd, сделает бэкап заменяемого файла и напечатает
квитанцию с применимостью target_hash.
"""

import difflib
import json
import sqlite3
from pathlib import Path

import zstandard

DATA = Path(r"C:\StudyBible-data")
OLD_MOD = DATA / "modules" / "engbsb.sb.bak-2022"
NEW_MOD = DATA / "modules" / "engbsb.sb"
OLD_LAYER = DATA / "modules" / "engbsb-strongs.sbz"
OUT_LAYER = DATA / "work" / "strongs" / "layers" / "out" / "engbsb-strongs.sb"
RECEIPT = DATA / "work" / "strongs" / "layers" / "receipt-rebind-bsb2025.json"

# Токенизатор w1 (точная копия crates/studybible-core/src/text.rs::words):
# слова — непробельные куски; краевые не-буквы/не-цифры снимаются;
# куски без букв/цифр не считаются.
_NONALNUM = "".join(c for c in map(chr, range(0x10000)) if not c.isalnum())


def w1(text: str) -> list[str]:
    return [w for w in (t.strip(_NONALNUM) for t in text.split()) if w]


def norm(w: str) -> str:
    return w.lower().replace("\u2019", "'").replace("\u2018", "'")


def load_verses(path: Path) -> dict[tuple[str, int, int], str]:
    con = sqlite3.connect(path)
    id2c = {b: c for b, c in con.execute("select book_id, code from books")}
    return {
        (id2c[b], ch, v): t
        for b, ch, v, t in con.execute(
            "select book_id, chapter, verse, text from verses"
        )
    }


def align(old: list[str], new: list[str]) -> dict[int, int]:
    """Совпавшие позиции old_i → new_j (LCS + добивка внутри replace-блоков)."""
    if old == new:
        return {i: i for i in range(len(old))}
    sm = difflib.SequenceMatcher(
        None, [norm(w) for w in old], [norm(w) for w in new], autojunk=False
    )
    out = {}
    replaces = []
    for tag, i1, i2, j1, j2 in sm.get_opcodes():
        if tag == "equal":
            out.update({i1 + k: j1 + k for k in range(i2 - i1)})
        elif tag == "replace":
            replaces.append((i1, i2, j1, j2))
    # Добивка «replace»-блоков равной длины: попарное совпадение
    # нормированных форм (перестановки/переупорядочивания не ловим).
    for i1, i2, j1, j2 in replaces:
        if i2 - i1 == j2 - j1:
            for k in range(i2 - i1):
                if norm(old[i1 + k]) == norm(new[j1 + k]):
                    out[i1 + k] = j1 + k
    return out


def main() -> None:
    old_v = load_verses(OLD_MOD)
    new_v = load_verses(NEW_MOD)

    OUT_LAYER.parent.mkdir(parents=True, exist_ok=True)
    blob = open(OLD_LAYER, "rb").read()
    assert blob[:5] == b"SBZ1\x00", "ожидался .sbz/zstd"
    raw = zstandard.ZstdDecompressor().stream_reader(__import__("io").BytesIO(blob[5:]))
    OUT_LAYER.write_bytes(raw.read())

    layer = sqlite3.connect(OUT_LAYER)
    # book_id ↔ код — из ЦЕЛЕВОГО модуля (в слое books пустая)
    lid = {b: c for b, c in sqlite3.connect(NEW_MOD).execute(
        "select book_id, code from books")}
    code2id = {c: b for b, c in lid.items()}
    links = list(
        layer.execute(
            "select book_id, chapter, verse, word, ref, strong, conf, flags, source "
            "from links order by book_id, chapter, verse, word"
        )
    )
    meta = dict(layer.execute("select key, value from meta"))
    print(f"links: {len(links)}, old target_hash: {meta.get('target_hash', '?')[:12]}")

    by_verse: dict[tuple[str, int, int], list[tuple]] = {}
    for b, ch, v, w, ref, strong, conf, flags, source in links:
        by_verse.setdefault((lid[b], ch, v), []).append(
            (w, ref, strong, conf, flags, source)
        )

    new_links: list[tuple] = []
    stats = {"same": 0, "realigned": 0, "dropped": 0, "verses_touched": 0}
    receipt: dict[str, dict] = {}

    def emit(rows, code, ch, tv, mapping, reason):
        for w, ref, strong, conf, flags, source in rows:
            if w in mapping:
                new_links.append(
                    (code, ch, tv, mapping[w], ref, strong, conf, flags, source)
                )
                stats["realigned"] += 1
            else:
                stats["dropped"] += 1
                rec = receipt.setdefault(
                    f"{code} {ch}:{tv}", {"reason": reason, "links": 0}
                )
                rec["links"] += 1

    old_keys = set(old_v)
    merged_psalms = {
        (c, ch) for c, ch, v in old_keys if v == 0 and (c, ch, 0) not in new_v
    }

    for (code, ch, v) in sorted(old_keys):
        rows = by_verse.get((code, ch, v), [])
        if (code, ch) in merged_psalms and v <= 1:
            continue  # v0+v1 слитой главы обработаны ниже совместно
        old_words = w1(old_v[(code, ch, v)])
        if (code, ch, v) in new_v:
            new_words = w1(new_v[(code, ch, v)])
        else:
            stats["dropped"] += len(rows)
            if rows:
                receipt[f"{code} {ch}:{v}"] = {
                    "reason": "verse_missing_in_new",
                    "links": len(rows),
                }
            continue
        mapping = align(old_words, new_words)
        if old_words == new_words:
            stats["same"] += len(rows)
            for w, ref, strong, conf, flags, source in rows:
                new_links.append((code, ch, v, w, ref, strong, conf, flags, source))
        else:
            emit(rows, code, ch, v, mapping, "words_unaligned")
            stats["verses_touched"] += 1

    # Псалмы: старый v0 + v1 → новый v1. Индексы v1 сдвигаются на
    # длину слов надписания — mapping строится по объединённому списку.
    for code, ch in sorted(merged_psalms):
        rows0 = by_verse.get((code, ch, 0), [])
        off = len(w1(old_v[(code, ch, 0)]))
        rows1 = [
            (w + off, ref, strong, conf, flags, source)
            for w, ref, strong, conf, flags, source in by_verse.get((code, ch, 1), [])
        ]
        old_words = w1(old_v[(code, ch, 0)]) + w1(old_v[(code, ch, 1)])
        new_words = w1(new_v[(code, ch, 1)])
        emit(rows0 + rows1, code, ch, 1, align(old_words, new_words),
             "superscription_merge")
        stats["verses_touched"] += 1

    # страховка от коллизий: два старых слова не должны сесть на одно новое
    seen: set[tuple] = set()
    dedup: list[tuple] = []
    for row in new_links:
        key = row[:3] + (row[3],)
        if key in seen:
            stats["dropped"] += 1
            rec = receipt.setdefault(
                f"{row[0]} {row[1]}:{row[2]}", {"reason": "word_collision", "links": 0}
            )
            rec["links"] += 1
            continue
        seen.add(key)
        dedup.append(row)
    new_links = dedup

    layer.execute("delete from links")
    layer.executemany(
        "insert into links(book_id, chapter, verse, word, ref, strong, conf, "
        "flags, source) values (?,?,?,?,?,?,?,?,?)",
        [
            (code2id[c], ch, v, w, ref, strong, conf, flags, source)
            for c, ch, v, w, ref, strong, conf, flags, source in new_links
        ],
    )
    th = sqlite3.connect(NEW_MOD).execute(
        "select value from meta where key='content_hash'"
    ).fetchone()[0]
    layer.execute("update meta set value=? where key='target_hash'", (th,))
    layer.commit()
    layer.close()

    total = stats["same"] + stats["realigned"] + stats["dropped"]
    assert total == len(links), f"потеряно {len(links) - total} ссылок без учёта"

    RECEIPT.write_text(
        json.dumps({"stats": stats, "verses": receipt}, ensure_ascii=False, indent=1),
        encoding="utf-8",
    )
    print(json.dumps(stats, indent=1))
    print(f"receipt: {RECEIPT} ({len(receipt)} стихов)")
    print(f"слой: {OUT_LAYER} ({len(new_links)} ссылок), target_hash={th[:12]}")


if __name__ == "__main__":
    main()
