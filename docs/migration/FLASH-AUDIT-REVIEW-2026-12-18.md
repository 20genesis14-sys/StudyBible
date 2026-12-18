# REVIEW-SAMPLE.md — проверочная выборка flash-аудитов

Проверка выполнена read-only по исходникам `/home/ged300/StudyBible/` и `/home/ged300/StudyBible/.empryo/tmp/awaui-lab/AwAUI/`.

Шкала: **верно** — verdict и суть evidence подтверждаются (незначительный сдвиг строк внутри того же символа не считался ошибкой); **неточно** — verdict частично/в целом разумен, но material detail или evidence неверен/вводит в заблуждение; **выдумано** — объект или поведение не существует либо утверждение ложно.

## Итог

Проверено **15** утверждений: **верно 12**, **неточно 3**, **выдумано 0**. Фактическая точность: **80.0%** (12/15). Полных выдумок API/файлов в выборке не найдено; ошибки — завышенная точность evidence и приуменьшение зависимостей.

## Таблица проверок

| # | JSON / объект | Утверждение flash-линии | Что найдено при проверке | Вердикт |
|---|---|---|---|---|
| 1 | `awaui-screens-1.json`, `book_grid_screen.dart`, иконки | `partial`: Lucide мала; `ArrowDown`, `Check`, `CircleCheck`, `Circle` есть, `translate/languages` нет; `Icon` принимает любой `SvgDocument` | `LucideIcons.g.cs` содержит 33 уникальные иконки + alias `MoreHorizontal`; нужные свойства: `ArrowDown` :12, `Check` :27, `CircleCheck` :45, `Circle` :48; `Translate/Languages` не найдены. `Icon(SvgDocument?)` действительно есть в `Icon.cs:18` | **верно** |
| 2 | `awaui-screens-2.json`, reading, SelectionArea | `partial`: кросс-параграфное выделение есть, но selection toolbar/custom actions не из коробки | `TextSelection.cs:13-21` описывает выделение через блоки/параграфы, `SelectedText` :98, `SelectAll` :155; встроенные действия только primary+C/A/Escape :176-199. Готового selection-toolbar нет. Generic `ContextMenu` существует, но не интегрирован с выделением, поэтому `partial` разумен | **верно** |
| 3 | `awaui-screens-3.json`, search, autocomplete | `partial`: `AutoCompleteBox` есть, но это отдельный контрол, не режим `TextBox` | `AutoCompleteBox` — отдельный `ItemsControl` (`AutoCompleteBox.cs:31`), есть `MinimumPrefixLength` :83-84, `ItemFilter` :99-103, async `ItemsSourceProvider` :105-111. `TextBox.cs` самостоятельного autocomplete не объявляет. Evidence `:31-101` немного обрезан (provider начинается после :101), но файл/смысл верны | **верно** |
| 4 | `awaui-screens-4.json`, modules, Android file picker | `yes`: SAF picker с persistable permission, MIME filters, multi-select; `.sb` не в MIME-карте, fallback `*/*` | `AndroidStorageProvider.cs:47-58` — `ACTION_OPEN_DOCUMENT`, MIME array, `EXTRA_ALLOW_MULTIPLE`, persistable flag; `ExtractFiles` берёт persistable permission :203-221. `MobilePlatformLogic.cs:34-79` не содержит `sb`; `ResolveMimeTypes` fallback `*/*` :160-198 | **верно** |
| 5 | `awaui-screens-4.json`, modules, распаковка zip | `no`: zip-распаковки нет; evidence утверждает, что `AwAUI.Imaging/Zlib.cs` — «единственный inflate» | Контрпример поиском: `ZipArchive/ZipFile` в `src/` нет, verdict `no` верен. Но «единственный inflate» неверно: `DeflateStream` также в `AwAUI.Render/Raster/ColorGlyphs.cs:687-690` и `Linux/AwAUI.X11/Input/X11Png.cs:45-48,285-288` | **неточно** |
| 6 | `awaui-screens-4.json`, licenses, system license page | `no`: аналога Flutter `showLicensePage` нет | Контрпример поиском `.cs`: `License` встречается только как обработка license-комментариев CSS и Unicode license tooling; контрола/страницы лицензий нет | **верно** |
| 7 | `awaui-screens-5.json`, history, grouped-by-date | `no`: текущий экран истории плоский, без группировки; sticky headers есть на будущее | Контрпример по `history_screen.dart:154-157`: `ListView.builder` напрямую итерирует `history.items`, никакой группировки по датам нет. Описание соответствует | **верно** |
| 8 | `rust-inv-1.json`, `studybible-text/src/shape.rs` | 154 строки, `pure-logic`, `hard`: обёртка harfrust + cache; порт требует HarfBuzz-уровня | `wc -l` = 154. Код действительно без fs/sqlite/FFI: `FontSet`, `ShapeKey`, `Shaper.cache`, `harfrust::shape` (`shape.rs:11-139`). Категория `pure-logic` defensible, а `hard` — из-за внешнего шейпера | **верно** |
| 9 | `rust-inv-2.json`, `studybible-store/src/cache.rs` | 197 строк, `platform`, `medium`: дисковый LRU cache, streaming decompress, atomic rename, ключ SHA-256/16 байт | `wc -l` = 197. Файл использует fs/File/path, temp+rename (`cache.rs:85-133`), mtime LRU (`:154-197`), ключ — первые 16 байт SHA-256 (`:65-82`) | **верно** |
| 10 | `rust-inv-3.json`, `api/orig_idx.rs` | `data-pipeline`, `medium`; «sqlite почти не трогает (только Module/conn для словаря)» | Формат-декодинг и versification описаны верно, но фраза про sqlite сильно вводит в заблуждение: SQL — основной доступ к индексу (`idx_fwd` :80-86, `idx_dict` :66-74 и :192-200, `idx_post` :202-210, `idx_off` :150-164, `books` :213-218, `verses` :264-280). Зависимость от SQLite занижена | **неточно** |
| 11 | `rust-inv-4.json`, `studybible-convert/src/mybible.rs` | 604 строки, `sqlite`, `hard`: читает MyBible SQLite + commentaries + dictionary | `wc -l` = 604. Прямые `rusqlite::Connection::open` и SELECT по `info/books/verses/stories/commentaries/dictionary` (`mybible.rs:119-186,375-583`); HTML/Strong-разметка присутствует. Категория и сложность разумны | **верно** |
| 12 | `tests-dart-1.json`, `line_cache_test.dart` | `drop`: кэш Widget-рецептов строк умрёт со Flutter-стеком | Тест действительно проверяет `ChapterLineCache` с `Widget` (`line_cache_test.dart:1-47`); реализация хранит `Map<String, Widget>` и описывает неизменяемые рецепты `ReaderLine` (`lib/reader/line_cache.dart:11-19,31`). `drop` разумен | **верно** |
| 13 | `tests-dart-2.json`, `reader_workspace_test.dart` | `port`; note: «чистая Dart-логика без Flutter вообще» | Verdict `port` разумен: test проверяет только стек `go/back/forward` (`reader_workspace_test.dart:8-22`). Но «без Flutter вообще» неверно: модель импортирует `flutter/foundation.dart`, `ReaderWorkspace extends ChangeNotifier`, а `go/back/forward` вызывают `_save()` с bridge persistence (`reader_workspace.dart:20-24,115,135-171,213-239`) | **неточно** |
| 14 | `tests-dart-2.json`, `settings_screen_test.dart` | `drop`: Flutter-specific regression layout `DropdownMenu`/`InputDecorator` | Подтверждается дословно: комментарий и widget-test про `expandedInsets`, бесконечную ширину `InputDecorator`, `FlutterError.onError` (`settings_screen_test.dart:8-25`). Для AwAUI переносить бессмысленно | **верно** |
| 15 | `tests-rust-3.json`, `studybible-text/tests/golden.rs` | `port`: golden glyph/layout fixtures, USFM parsing, hit_test — ключевой language-agnostic контракт | Подтверждается: формат golden строк `word|glyph:x_adv:y_adv:x_off:y_off=advance` (`golden.rs:44-82`), Hebrew/Greek goldens :84-107, Ruth/Jonah USFM :124-146, layout snapshot :148-187, hit_test/stack_id/slop :189-286. `port` разумен | **верно** |

## Наиболее подозрительные JSON

Точность ниже 85%, но проблема не выглядит системной выдумкой. При повторном использовании стоит перепроверять в первую очередь:

1. **`rust-inv-3.json`** — самое материальное занижение зависимости: `orig_idx.rs` фактически SQL-driven, хотя назван «почти без sqlite».
2. **`awaui-screens-4.json`** — verdicts `no` в основном верны, но evidence местами слишком категоричен («единственный inflate»).
3. **`tests-dart-2.json`** — verdicts в целом разумны, однако notes иногда идеализируют переносимость («без Flutter вообще»).

`awaui-screens-3.json` дополнительно стоит проверять на точность диапазонов строк: в выборке диапазон был обрезан, хотя файл и смысл были правильными.
