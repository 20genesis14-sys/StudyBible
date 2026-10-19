"""Чеканка собственных расширенных ключей dStrong для лексем UBS,
отсутствующих в словаре (reason=out_of_lexicon после lemma/variant путей).

Это НЕ классические номера Стронга: все строки помечаются source='ubs-ext',
flags='ubs-ext', conf=4. Диапазоны: греческие G9997+ (далее по первому
свободному номеру), еврейские H9050+. Идемпотентно: соответствие
лемма->ключ хранится в ubs-ext-keys.json и повторные запуски не дублируют.

Запускается после ubs_bind.py (нужен актуальный ubs-unbound.json); после
чеканки ubs_bind запускается повторно — новые ключи подхватываются
леммным путём с приоритетом ubs-ext над композитными леммами.
"""
from __future__ import annotations

import json
import re
import sqlite3
import sys
import unicodedata
from pathlib import Path

REPO = Path(__file__).resolve().parents[3]
sys.path.insert(0, str(Path(__file__).resolve().parent))
sys.path.insert(0, str(REPO / "tools" / "strongs" / "lexicon_ru"))
import common as C  # noqa: E402

UBSH_PATH = C.SRC / "ubs-dictionaries" / "dictionaries" / "hebrew" / "JSON" / "UBSHebrewDic-v0.9.3-en.JSON"
UBSG_PATH = C.SRC / "ubs-dictionaries" / "dictionaries" / "greek" / "JSON" / "UBSGreekNTDic-v1.1-en.JSON"
UNBOUND_JSON = C.WORK / "ubs-unbound.json"
EXT_KEYS_JSON = C.WORK / "ubs-ext-keys.json"
EN_SB = C.WORK / "strongs-step.sb"
RU_SB = C.WORK / "strongs-step-ru.sb"

G_START = 9997
H_START = 9050


def norm_lemma(s: str) -> str:
    s = unicodedata.normalize("NFD", s)
    s = "".join(ch for ch in s if unicodedata.category(ch) != "Mn")
    return re.sub(r"[\s·\-]+", "", s).lower()


def clean_gloss(u: dict) -> str:
    """Короткая глосса для карточки: первая не-плейсхолдерная gloss или
    первая фраза определения."""
    for g in u.get("glosses") or []:
        g = (g or "").strip()
        if g and not g.startswith("[") and "NO DATA" not in g.upper():
            return g.split(";")[0].strip()
    for d in u.get("defs") or []:
        d2 = re.sub(r"\{[A-Z]:([^}<]+?)(?:<[^>]*>)?\}", r"\1", d or "")
        tail = d2.rsplit("—", 1)[-1].strip()
        if tail and not tail.startswith("["):
            return tail.split(";")[0].strip()[:60]
        m = re.search(r"alternative (?:form )?of ([^,\]}(]+)", d2, re.I)
        if m:
            return f"variant of {m.group(1).strip()}"
        body = re.sub(r"^\[[^\]]*\]\s*", "", d2)
        body = re.sub(r"\s*\([^)]*\d{5,}[^)]*\)", "", body).strip()
        if body and not body.startswith("["):
            return body.split(";")[0].strip()[:60]
    return ""


def main() -> None:
    unb = json.loads(UNBOUND_JSON.read_text(encoding="utf-8"))
    ool = [u for u in unb if u.get("reason") == "out_of_lexicon"]

    # POS из сырых словарей UBS
    pos_of: dict[tuple[str, str], str] = {}
    for lang, pth in (("H", UBSH_PATH), ("G", UBSG_PATH)):
        raw = json.loads(pth.read_text(encoding="utf-8"))
        entries = raw["Entries"] if isinstance(raw, dict) else raw
        for e in entries:
            bfs = e.get("BaseForms") or []
            pos = (bfs[0].get("PartsOfSpeech") or [""])[0] if bfs else ""
            pos_of[(lang, norm_lemma(e.get("Lemma", "")))] = pos

    ext = json.loads(EXT_KEYS_JSON.read_text(encoding="utf-8")) if EXT_KEYS_JSON.exists() else {}
    dbs = [sqlite3.connect(p) for p in (EN_SB, RU_SB)]
    used = set()
    for db in dbs:
        used |= {k for (k,) in db.execute("SELECT key FROM lex")}

    def alloc(prefix: str, start: int) -> str:
        n = start
        while f"{prefix}{n}" in used:
            n += 1
        k = f"{prefix}{n}"
        used.add(k)
        return k

    minted = []
    for u in sorted(ool, key=lambda x: (x["lang"], norm_lemma(x["lemma"]))):
        lang = u["lang"]
        nl = norm_lemma(u["lemma"])
        mk = f"{lang}:{nl}"
        if mk in ext:
            key = ext[mk]["key"]
            ext[mk]["gloss"] = clean_gloss(u)
        else:
            key = alloc(lang, G_START if lang == "G" else H_START)
            ext[mk] = {"key": key, "lemma": u["lemma"], "lang": lang,
                       "gloss": clean_gloss(u), "pos": pos_of.get((lang, nl), ""),
                       "source": "ubs-ext", "lexid": u.get("lexid", "")}
        rec = ext[mk]
        row = (key, "", key, "grc" if lang == "G" else "hbo", u["lemma"], "",
               rec.get("pos", ""), rec.get("gloss", "") or clean_gloss(u),
               "", "", "", "", "", "ubs-ext", 4, "ubs-ext", "")
        for db in dbs:
            db.execute(
                "INSERT OR REPLACE INTO lex (key, estrong, base, lang, lemma, xlit,"
                " pos, gloss, sense_label, sense_domain, relation, related,"
                " ustrong, source, conf, flags, review)"
                " VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)", row)
        minted.append((key, u["lemma"], rec.get("gloss") or clean_gloss(u)))

    EXT_KEYS_JSON.write_text(
        json.dumps(ext, ensure_ascii=False, indent=1, sort_keys=True), encoding="utf-8")
    for db in dbs:
        db.commit()
        db.close()
    print(f"minted/total ubs-ext keys: {len(minted)} -> {EXT_KEYS_JSON.name}")
    for k, lem, gl in minted:
        print(f"  {k} {lem} = {gl}")


if __name__ == "__main__":
    main()
