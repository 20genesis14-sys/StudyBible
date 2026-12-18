# Инвентарь переносимости Rust-ядра на C# — 2026-12-18

Дата: 2026-12-18. Источник: веерные flash-аудиты из `.empryo/tmp/flash-audit/` (параллельные read-only линии по исходникам StudyBible и AwAUI), перенесены в документацию без сокращений — это полные отчёты, не резюме. Подготовка к Этапу 1 .NET-миграции.

**Точность и известные поправки** (по независимой проверке выборки, см. `FLASH-AUDIT-REVIEW-2026-12-18.md`): фактическая точность **80%** (12/15 верно, 3 неточно, 0 выдумано). Три известные поправки:

1. **`orig_idx.rs` — SQL-driven, не «почти без sqlite»**: SQL — основной доступ к индексу (`idx_fwd`, `idx_dict`, `idx_post`, `idx_off`, `books`, `verses`); зависимость занижена в rust-inv-3.
2. **Evidence в awaui-screens-4 местами слишком категоричен** — напр. Zlib назван «единственным inflate», но `DeflateStream` есть также в `ColorGlyphs.cs` и `X11Png.cs` (сами verdicts `no` при этом верны).
3. **Notes в tests-dart-2 иногда идеализируют переносимость** — напр. `reader_workspace_test` назван «без Flutter вообще», но модель `extends ChangeNotifier` и зовёт bridge persistence (verdict `port` при этом разумен).

Структурированные данные (per-file / per-need классификации) лежат рядом в `flash-audit-json/` — rust-inv-1.json … rust-inv-4.json.

---

## Оглавление

1. [Участок 1: studybible-core + studybible-text + studybible-accent](#part-1)
2. [Участок 2: studybible-store](#part-2)
3. [Участок 3: api-мост (flutter rust/src/api)](#part-3)
4. [Участок 4: studybible-convert + studybible-cli + text-layout-bakeoff](#part-4)

---

## <a name="part-1"></a>Участок 1: studybible-core + studybible-text + studybible-accent

23 файла, 3103 строки (src + tests + examples).

## По категориям

| category | files | lines |
|---|---|---|
| pure-logic | 16 | ~2050 |
| data-pipeline | 4 | ~640 |
| platform | 3 | ~104 |
| sqlite | 0 | 0 |
| ffi | 0 | 0 |

sqlite/ffi в этом участке нет — rusqlite и flutter_rust_bridge живут в других крейтах.

## По сложности порта на C#

| difficulty | files |
|---|---|
| trivial | 7 (lib.rs×3, speech, probe_width, dump, main.rs, text.rs test) |
| easy | 5 (normalize, book, references_ext, fixtures, versification_ext) |
| medium | 8 (frag, text, reference, versification, model, golden, vrs_golden, accent test) |
| hard | 3 |

## Самое сложное

1. **studybible-text/src/shape.rs + layout.rs (hard)** — завязаны на `harfrust` (Rust-порт HarfBuzz): шейпинг слов в единицах upem, кэш, двухъярусный composer с переносом. В .NET нужен HarfBuzzSharp/SkiaSharp; без эквивалентного шейпера паритет с Flutter-рендером не получить.
2. **studybible-accent/src/lib.rs (hard)** — `tract_onnx` инференс ONNX-модели RUAccent: Tensor API, input_outlets по именам графа, softmax по logits. Портируется на Microsoft.ML.OnnxRuntime, но API-слой придётся переписывать.
3. **studybible-text/src/model.rs (medium)** — ручной побайтовый разбор USFM `\zaln` с UTF-8 slicing; в C# (UTF-16 строки) нужны Rune/Span-приёмы.
4. **studybible-core/src/versification.rs (medium)** — самая хитрая чистая логика: .vrs-парсер с неравными диапазонами (zip по порядку), VerseMap-исключения, перенос сегмента a..z при convert.

## Заметки

- Ядро (studybible-core) — чистый домен без IO: все данные вшиты через `include_str!` (books.tsv, .vrs, verse_map.tsv). Порт = механический перенос структур + парсеров.
- Тесты data-pipeline (fixtures, vrs_golden, golden, accent) читают файлы — в C# это просто File.ReadAllText, но vrs_golden/golden содержат ручную JSON-сериализацию.
- `frag.rs` и `model.rs` оперируют байтовыми смещениями UTF-8 — при порте на C# держать UTF-16/Rune-представление согласованным.


## <a name="part-2"></a>Участок 2: studybible-store

Всего: 19 файлов, ~6584 строки. Крейт целиком — SQLite-хранилище модулей `.sb`/`.sbz` + пользовательская БД + поиск.

## Распределение по категориям

| category | файлов | строк |
|---|---|---|
| sqlite | 10 | ~5900 |
| data-pipeline | 2 | ~558 |
| platform | 2 | ~307 |
| pure-logic | 5 | ~219 |

## Распределение по сложности порта

| port_difficulty | файлов |
|---|---|
| trivial | 2 (lib.rs, tests/it/main.rs) |
| easy | 4 (hash, sbz, pack-тест, derive) |
| medium | 8 (cache, module-тесты, pack-тесты, userdata-тесты, open_rss) |
| hard | 5 (module.rs, search.rs, userdata.rs, search-тест, upgrade_restore-тест) |

## Топ-5 сложных мест

1. **src/module.rs (1936)** — ядро: полная схема SQLite (15+ таблиц), ModuleWriter с транзакцией и content_hash, `Module::open_bytes` через unsafe `sqlite3_malloc`+`deserialize` (в C# — `SqliteConnection` на `byte[]` через `sqlite3_deserialize` или временный файл), defensive PRAGMAs, FTS5-таблица `fts` в `build_search_index`, читатели chapter/tokens/alignment/variants/xrefs/links с pack-fallback.
2. **src/search.rs (1142)** — FTS5: внешний кэш `.idx` vs встроенный `fts`, `parse_query` (слова/фразы/префикс/glob), `search_notes` со сканом spans и конверсией стихов через Versification, обратный поиск по Стронгу: `strong_chain` фолбэки + `strong_fast_rows` GLOB-паттерны по индексам `links`/`links_extra` + `strong_scan` по 4 источникам данных. Самая хрупкая семантика.
3. **src/userdata.rs (1087)** — пользовательская БД: WAL/busy_timeout, миграции схемы 1→4 (ALTER TABLE + backfill_canon через Versification), tombstones/rev/device, zip+JSON экспорт/импорт, merge, relink с canon-диапазонами.
4. **tests/it/userdata_upgrade_restore.rs (326)** — тесты миграций: эталон для проверки порта схемы userdata.
5. **tests/it/search.rs (219)** — регрессионный набор FTS5/strong-поиска; без него порт поиска не проверить.

## Критичные для порта места

- **FTS5**: `CREATE VIRTUAL TABLE fts USING fts5(..., tokenize='unicode61')` — module.rs:952, search.rs:325. Microsoft.Data.Sqlite включает FTS5, но `snippet()` и MATCH-синтаксис надо проверить.
- **Миграции**: только userdata.rs (схема 1→4); схема модуля версионируется через `meta`/`application_id`, миграций нет — старые таблицы просто опциональны.
- **Бинарные pack-форматы**: pack.rs — LEB128 varint + пул строк; байт-в-байт портится, тесты round-trip есть.
- **mmap/дисковый кэш**: module.rs:1126 `PRAGMA mmap_size=8MiB` (в C# игнорируется или задаётся так же); cache.rs — LRU-кэш `.sb` с atomic rename; open_bytes — deserialize в память (для .sbz без дисковой копии).
- **GLOB vs LIKE**: search.rs:1005-1010 — быстрый путь strong-поиска опирается на то, что префиксный GLOB идёт по индексу, а LIKE — нет. Поведение SQLite одинаково в Microsoft.Data.Sqlite.


## <a name="part-3"></a>Участок 3: api-мост (flutter rust/src/api)

Файлы: module.rs, semantic.rs, userdata.rs, orig_idx.rs, experimental.rs, voice.rs. Всего 4980 строк, ~4700 — реальная логика (тесты ~280 строк в semantic/module/orig_idx/userdata).

| file | lines | category | difficulty | %logic |
|---|---|---|---|---|
| module.rs | 2614 | sqlite | hard | ~95 |
| semantic.rs | 1052 | data-pipeline | hard | ~75 (250 строк тестов/зондов) |
| userdata.rs | 555 | sqlite | medium | ~92 |
| orig_idx.rs | 438 | data-pipeline | medium | ~93 |
| experimental.rs | 280 | pure-logic | medium | ~100 |
| voice.rs | 41 | platform | trivial | ~100 |

## frb-специфика
Минимальна: 2 упоминания frb в module.rs (комментарии), 3 `#[frb(sync)]` в userdata.rs, ноль в остальных. frb_generated.rs исключён. Async-сигнатуры (`pub async fn`) — единственная «мостовая» черта везде; в C# мапятся в Task почти 1:1.

## semantic.rs — карта блоков
- `match_terms` (192–321, **hard**): разбор запроса → Matches{content_anchor, terms, tmpl}. Точная фраза, слова (exact → stem-алиасы `term_stem` → prefix LIKE для опечаток), шаблон «префикс{X}суффикс», английский стеммер rust_stemmers.
- `STOP`/`FN_EXTRA`/`is_fn` (137–187, trivial код / **курируемые данные**): два списка функциональных слов (EN+RU). Критично: FN применяется только к доказательствам (якорь+FTS), не к извлечению терминов — функциональные слова валидные term_norm.
- `query_vector` (325–371, medium): декод блобов vec_term/vec_tmpl (dequant), взвешенное среднее + L2-норма (без неё косинус сжат в 2–3 раза).
- `fused_candidates_full` (383–564, **hard**): 4 канала — постинги A, семантические соседи C (expand_sem), FTS по исходному запросу, D-косинус; нормировка + возврат абсолютных max для порога пустой выдачи.
- `search_ranked` (631–794, **hard**): алиасы term_alias (шаг 12), реранк, порог пустой выдачи; общий код API и eval-тестов.
- Формат-декодинг индекса (rvarint/decode_pairs/dequant, 27–89) — механический порт.

## Риски порта
- module.rs `query_lex_and_entity` (~420 строк): плотный парсинг DSL-запросов карточек + сопоставление морфем по wid — самый хрупкий блок участка.
- orig_idx.rs `occurrences_from_idx`: delta-декодинг постингов + versification-склейка.
- experimental.rs — временный API (exp_*), контракт ExpFlatChapterLayout проектировался под мост; при порте стоит редизайнить, а не копировать.


## <a name="part-4"></a>Участок 4: studybible-convert + studybible-cli + text-layout-bakeoff

27 .rs файлов, ~7 800 строк. Оба крейта остаются на ПК (решение владельца);
bakeoff — экспериментальный стенд, вероятно умрёт.

## Сводка по категориям

| Категория | Файлов | Строк | Состав |
|---|---|---|---|
| data-pipeline | 9 | ~3 900 | все конвертеры форматов + CLI-билды слоёв |
| sqlite | 2 | ~705 | mybible.rs (читает *.SQLite3), inject_xrefs.rs (переписывает .sb через rusqlite) |
| platform | 6 | ~3 300 | main.rs CLI, speech.rs TTS, bakeoff: refs/parley/cosmic/bakeoff-тест |
| pure-logic | 10 | ~460 | lib.rs-объявления, тесты, model/corpus bakeoff |

## Самое тяжёлое для порта

- `osis.rs` (695) — самый сложный парсер: OSIS-вехи sID/eID, вложенные div, roundtrip-запись.
- `mybible.rs` (604) — SQLite + HTML-подобная разметка стихов + таблица номеров книг.
- `main.rs` (1984) — оркестратор всего CLI: конвертеры, поиск, TTS, .sb через rusqlite.
- `strongs_layer.rs` (287) — выравнивание спанов bsb_tables по токенизатору w1.
- bakeoff `refs/parley_impl/cosmic_impl` — привязка к harfrust/parley/cosmic-text, портировать нечего: стенд умрёт.

## Заметки

- convert — библиотека, по doc-comment lib.rs «используется консольной и настольной оболочками, на мобильных — напрямую»; если мобильное приложение когда-либо понадобится, портировать придётся osis/usfm/zefania/biblequote/tsv (data-pipeline) и mybible (sqlite).
- Общий тип `usfm::Book`/`normalize` — точка схождения всех конвертеров; портировать его первым.
- Тесты it/* — чистая проверка, порт не нужен.

