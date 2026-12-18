# Каталог тестов: что портируем на .NET, что умирает с Flutter — 2026-12-18

Дата: 2026-12-18. Источник: веерные flash-аудиты из `.empryo/tmp/flash-audit/` (параллельные read-only линии по исходникам StudyBible и AwAUI), перенесены в документацию без сокращений — это полные отчёты, не резюме. Подготовка к Этапу 1 .NET-миграции.

**Точность и известные поправки** (по независимой проверке выборки, см. `FLASH-AUDIT-REVIEW-2026-12-18.md`): фактическая точность **80%** (12/15 верно, 3 неточно, 0 выдумано). Три известные поправки:

1. **`orig_idx.rs` — SQL-driven, не «почти без sqlite»**: SQL — основной доступ к индексу (`idx_fwd`, `idx_dict`, `idx_post`, `idx_off`, `books`, `verses`); зависимость занижена в rust-inv-3.
2. **Evidence в awaui-screens-4 местами слишком категоричен** — напр. Zlib назван «единственным inflate», но `DeflateStream` есть также в `ColorGlyphs.cs` и `X11Png.cs` (сами verdicts `no` при этом верны).
3. **Notes в tests-dart-2 иногда идеализируют переносимость** — напр. `reader_workspace_test` назван «без Flutter вообще», но модель `extends ChangeNotifier` и зовёт bridge persistence (verdict `port` при этом разумен).

Структурированные данные (per-file / per-need классификации) лежат рядом в `flash-audit-json/` — tests-dart-1.json, tests-dart-2.json, tests-rust-3.json.

---

## Оглавление

1. [Часть 1: Dart-тесты логики](#part-1)
2. [Часть 2: Dart widget/integration тесты](#part-2)
3. [Часть 3: Rust-тесты](#part-3)

---

## <a name="part-1"></a>Часть 1: Dart-тесты логики

13 файлов из `apps/studybible-flutter/test/`. Итог: **port 7 · rewrite 3 · drop 3**.

## port — контракты данных/алгоритмов (7)

| file | что | ценность |
|---|---|---|
| models_test.dart | JSON-глава/модуль .sb: блоки k/m/s, стихи, сноски; verseText; дедуп ensureChapter | high |
| refs_test.dart | findRefs RU+OSIS → book code; localizeRefs; parseQueryRef | high |
| vrs_test.dart | Парсер .vrs + convert на rsc/eng/vul | high |
| vrs_golden_test.dart | Полный паритет с Rust по всем .vrs + cross-конверсии; фикстура `data/tests/vrs_golden.json` от ядра | high |
| search_norm_test.dart | normSearchQuery + parseSearchQuery; зеркало `studybible-core/tests/text.rs` | high |
| plans_test.dart | plans.json против канона 66 книг (kChapters) | medium |
| orig_idx_reader_test.dart | orig_idx (ADR 0035): varint postings, idx_off, malformed input | high |

## rewrite — логика важна, тест под Dart/FFI (3)

| file | что переписать |
|---|---|
| state_test.dart | Settings.load зависит от нативного моста; переносима только дедуп ReadingHistory.touch |
| settings_cache_test.dart | Клампы moduleCacheMb (400/100/2000) — контракт, но через rust-ffi bridge → C# settings store |
| chapter_lru_test.dart | LRU/pin/verseTextCache семантика ModuleDoc — спека поведения, переписать на C#-модель |

## drop — умрёт со стеком (3)

| file | почему |
|---|---|
| line_cache_test.dart | LRU кэша Flutter Widget-рецептов |
| book_feed_label_test.dart | widget-тест лейбла панели (BUGS 2026-11-19) |
| layout_switch_test.dart | widget-тест переключения layout (BUGS 2026-11-19) |

## Заметки для C#-порта

- `vrs_golden_test.dart` — главный артефакт: эталон `data/tests/vrs_golden.json` генерирует Rust-ядро, C#-версификационный парсер обязан воспроизвести его построчно.
- `search_norm_test.dart` и `vrs_test.dart` уже сверены с Rust-тестами — это готовые оракулы, не нужно заново выводить ожидания.
- `orig_idx_reader_test.dart` требует SQLite (в C# — Microsoft.Data.Sqlite) и сборки синтетического индекса idx_dict/idx_post/idx_off.
- `models_test.dart`: формат JSON главы (`k/m/s`, `{'v':n}`, `{'t','s','a'}`, `{'n','c','t'}`) — контракт .sb-модуля.


## <a name="part-2"></a>Часть 2: Dart widget/integration тесты

Веер: bridge, settings, reader/workspace, verse card, voice, topic search, widget smoke, bench + каталоги `split_panes/`, `back_navigation/`, `peek_probes/`.

## Сводка по вердиктам

| verdict | файлов | что это |
|---|---|---|
| port | 8 | Контракт данных/алгоритмов: bridge e2e, strict-контракт ошибок, workspaceJson roundtrip, стек ReaderWorkspace, модель WorkspaceConfig, pickVoiceBackend, semantic e2e, versification mapping, restore snapshot |
| rewrite | 9 | Поведение важно, но это UI-спека: карточка стиха, тематический поиск (widget-часть), все split_panes-сценарии кроме маппинга, back-навигация, review-пробы кэша |
| drop | 8 | Чистый Flutter: settings_screen layout, widget smoke, bench-измеритель, оба helpers.dart, все peek/recognizer-пробы, reader_review_probe |

## Ключевые находки

- **bridge_test / bridge_strict_test / topic_search_e2e_test** — самые ценные: это контракт Rust-ядра (модуль .sb, прогресс, записи, поиск, Стронг, semantic-vec). В .NET становятся спецификациями API слоя данных и golden-тестами качества поиска. `topic_search_e2e` содержит эталон: EN-запрос → Мф 7:24 в топ-5.
- **reader_workspace_test + workspace_presets_test** — чистая Dart-логика без Flutter: прямой порт в C# (стек навигации, JSON-снимок workspace с дефолтами и толерантным парсером).
- **split_panes** — ядро контракта панелей: rejoin-aligns (reference стабилен), versification mapping (rsc 23 ↔ eng 24), restore snapshot, compact selector. Всё проверяется через виджет-дерево, но assert'ы переводятся в тесты sync-движка.
- **topic_search_test.dart — смешанный**: widget-часть → rewrite, но группа `semanticVecInstalled`/`parentOfForTest`/`joinPathForTest` (строки 209–376) — чистая файловая логика, зеркало Rust `find_aux_module`. Рекомендация: выделить в отдельный port-тест, не потерять при переписывании UI.
- **back_navigation** — системный back = шаг по стеку workspace до исчерпания (high contract), стрелка шапки = вверх по иерархии (medium). Механизм PopScope/Navigator умирает, пользовательская семантика — нет.
- **peek_probes + reader_review_probe** — почти всё drop: recognizer/gesture/RenderParagraph-специфика Flutter. Исключение: `reader_real_data_review_test` несёт три переносимых контракта (коллизии ключей кэша строк между книгами, comparison без книги = settle без reload-loop, pin/unpin глав) — rewrite на уровне модели кэша.
- **bench_test** — не тест, а измеритель; сценарии замера (init моста, глава 176 стихов, фразовый поиск) — список для нового .NET bench.

## Заметки по переносу

- Все bridge-тесты требуют `STUDYBIBLE_DATA` и пропускаются без него — в .NET нужны те же фикстуры (.sb/.sbz + semantic-vec).
- Файлы `helpers.dart` в обоих каталогах — не тесты, но их шапки содержат точные спецификации сценариев; сохранить как reference при переписывании.
- Тонкость strict-контракта: «индекса нет» — легальное `Ok([])`, а не ошибка; бросок только при открывшемся, но битом индексе. Это нетривиальная семантика, которую легко потерять.


## <a name="part-3"></a>Часть 3: Rust-тесты

Файлы: `crates/studybible-accent/tests/accent.rs`, `crates/studybible-text/tests/golden.rs`, `crates/text-layout-bakeoff/tests/bakeoff.rs`, инлайн-тесты в `src/` крейтов studybible-core/store/text, тесты в `apps/studybible-flutter/rust/src/api/`.

## Сводка

| Файл | Verdict | Contract |
|---|---|---|
| accent/tests/accent.rs | rewrite | medium |
| text/tests/golden.rs | **port** | **high** |
| text-layout-bakeoff/tests/bakeoff.rs | drop | low |
| store/src/pack.rs (inline) | **port** | **high** |
| flutter api/orig_idx.rs (inline) | **port** | **high** |
| flutter api/semantic.rs (inline) | rewrite | medium |
| flutter api/module.rs (inline) | rewrite | medium |
| flutter api/userdata.rs (inline) | rewrite | low |

Итого: 3 port, 3 rewrite, 1 drop.

## Ключевое

- **golden.rs — главный контракт участка.** Золотые фикстуры `crates/studybible-text/tests/golden/{gen-1-1,jhn-1-1,ruth-ch1-layout}.txt` переезжают как есть: формат «слово|glyph_id:x_adv:y_adv:x_off:y_off=advance» и layout-снапшот `text|x|y|width` language-agnostic. Вместе с ними — USFM-фикстуры `crates/studybible-text/data/{08-RUT,32-JON}.usfm` и инварианты `hit_test`/`stack_id` (VerseNum → u32::MAX, slop-допуск).
- **pack.rs + orig_idx.rs** — бинарные форматы (.sb pack, post-delta varint индекса). Чистые функции → точные контракт-спеки; в C#-версии нужны round-trip и golden-байты, текущие тесты покрывают только отказ на усечённых данных.
- **bakeoff.rs** — одноразовый эксперимент выбора layout-движка, уже закрытый ADR 0021. Не переносить.
- **semantic.rs** — зонды против живого индекса с печатью вместо assert; ценность в зафиксированных порогах и кейсах, но как спека — переписать на детерминированные фикстуры.
- **module.rs / userdata.rs** — тестируют реализацию кэша/соединений моста, не данные. Переносить инварианты (xref на границах стихов, бюджет кэша), не код.

## Замечено вне участка

- `crates/studybible-core/tests/it/` и `crates/studybible-store/tests/it/` существуют (включая `vrs_golden.rs`, использующий `data/tests/vrs_golden.json` в корне репо) — в мой участок не входили, вероятно у других линий веера.
- В `src/` studybible-core и studybible-text инлайн-тестов нет — весь их тестовый вес в `tests/`.

