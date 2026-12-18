# Аудит покрытия экранов контролами AwAUI — 2026-12-18

Дата: 2026-12-18. Источник: веерные flash-аудиты из `.empryo/tmp/flash-audit/` (параллельные read-only линии по исходникам StudyBible и AwAUI), перенесены в документацию без сокращений — это полные отчёты, не резюме. Подготовка к Этапу 1 .NET-миграции.

**Точность и известные поправки** (по независимой проверке выборки, см. `FLASH-AUDIT-REVIEW-2026-12-18.md`): фактическая точность **80%** (12/15 верно, 3 неточно, 0 выдумано). Три известные поправки:

1. **`orig_idx.rs` — SQL-driven, не «почти без sqlite»**: SQL — основной доступ к индексу (`idx_fwd`, `idx_dict`, `idx_post`, `idx_off`, `books`, `verses`); зависимость занижена в rust-inv-3.
2. **Evidence в awaui-screens-4 местами слишком категоричен** — напр. Zlib назван «единственным inflate», но `DeflateStream` есть также в `ColorGlyphs.cs` и `X11Png.cs` (сами verdicts `no` при этом верны).
3. **Notes в tests-dart-2 иногда идеализируют переносимость** — напр. `reader_workspace_test` назван «без Flutter вообще», но модель `extends ChangeNotifier` и зовёт bridge persistence (verdict `port` при этом разумен).

Структурированные данные (per-file / per-need классификации) лежат рядом в `flash-audit-json/` — awaui-screens-1.json … awaui-screens-5.json.

---

## Оглавление

1. [Часть 1: навигация по книгам (home / book_grid / chapter_grid)](#part-1)
2. [Часть 2: читалка, интерлинеар, сравнение стихов](#part-2)
3. [Часть 3: поиск и словарь](#part-3)
4. [Часть 4: модули и настройки](#part-4)
5. [Часть 5: записи, история, план чтения](#part-5)

---

## <a name="part-1"></a>Часть 1: навигация по книгам (home / book_grid / chapter_grid)

Проверено 47 потребностей: **yes 38, partial 7, no 0** (по 17+15+15; partial: ActionChip/ListTile-паттерны, чип перевода, AppBar, набор иконок ×3 экрана).

## Критичные дыры (no)

Нет. Все базовые возможности покрыты.

## Частичные места (стоит знать)

- **AppBar отсутствует как контрол** — chapter_grid собирает шапку из Grid/DockPanel + ProgressBar; кастомный titlebar уже есть в samples/WorkspaceApp.
- **Готовых паттернов Flutter нет**: ListTile, ActionChip, Chip — композиция из DockPanel/WrapPanel/Badge.awaui/Button.
- **Иконки**: встроенный Lucide-набор ~33 SVG (src/AwAUI.Icons.Lucide/Icons/). Нет book, play, bookmark, history, languages/translate — но `Icon` принимает любой `SvgDocument`, иконки добавляются как SVG.
- **Material-ripple (InkWell splash)** отсутствует — только CSS `:hover`/`:active`.
- **Сетки**: `UniformGrid` (равные ячейки) + `ItemsRepeater`/`Virtualizer` (виртуализация с колонками) + CSS grid с `aspect-ratio` — GridView.builder покрывается.
- **Sticky-заголовки**: `position: sticky` реализован (LayoutMapper.cs:101, _stickyElements в RenderPipeline).
- **Bottom sheet**: `Drawer` (Shadcn) — Vaul-аналог, нижняя кромка по умолчанию, drag-to-dismiss, snap points; плюс `BottomSheetDragBehavior` и `Dialog` primitive.
- **Адаптивность**: `@media (min-width)` и `prefers-color-scheme` в MediaQuery.cs; safe-area через `env(safe-area-inset-*)`.
- **Локализация**: AwAUI.Localization (JSON/PO/XML) + `LocalizedText`.
- **Навигация**: `Router.PushAsync/GoBackAsync` + `RouterView`/`RouterLink`.
- **Реактивность**: `State<T>`/`Computed<T>`/`ObservableObject`.


## <a name="part-2"></a>Часть 2: читалка, интерлинеар, сравнение стихов

Веер «экраны-2». Источники StudyBible: reading_screen.dart + reader/*, interlinear_study_screen.dart + interlinear/*, verse_compare_screen.dart. AwAUI: .empryo/tmp/awaui-lab/AwAUI/src.

## Вердикты по экранам

| Экран | Покрытие | Главные дыры |
|---|---|---|
| reading_screen + reader/ | 13 yes / 1 partial | Кастомный тулбар выделения (TextSelection — только copy) |
| interlinear_study + interlinear/ | 6 yes / 1 partial | Perf CustomPainter-пути не измерен на устройстве |
| verse_compare | 3 yes | — |

## Критичные дыры

1. **Тулбар выделения (partial, единственная содержательная).** TextSelection (AwAUI.UI/Input/TextSelection.cs) даёт кросс-параграфное выделение, SelectedText, SelectAll, user-select CSS — но действий нет: только modifier+C копирование (TextSelection.cs:194-201). Читалке нужны «выделить цветом / заметка / закладка / теги» + frag-селекторы внутри стиха. Обход: свой попап по SelectionVersion+SelectedText+TryGetSelectionRange — реализуемо, но это кастомная работа, не контрол.

2. **Perf-паритет интерлинеара (partial).** DrawingSurface (Nodes/DrawingSurface.cs) закрывает CustomPainter+measure, PaintVersion даёт shouldRepaint-семантику. Но raster-путь AwAUI.Text paint + glyph cache на PKJ110 не измерен — нужен A/B-зонд уровня ADR 0021 до вердикта «тянет».

3. **Конфликт pan↔text-selection drag (риск, не дыра).** Flutter-версия ReaderPageSwipe использует raw Listener именно чтобы не воевать с SelectionArea. В AwAUI TextSelection.DragSession — свой pointer path вне GestureArena; надо проверить на устройстве, что PanGestureRecognizer на панели не перехватывает текстовый драг (и наоборот).

## Что подтверждено сильно

- Виртуализация: ItemsRepeater + Virtualizer (переменная высота, overscan, ScrollToIndex, GetOffsetForIndex) — полное покрытие ListView.builder + _verseItemIndex/_seekVerse.
- Rich text: Span=ElementNode с hit-test по char offset→InlineRange (TextParagraph.cs:479, RenderPipeline.Inline.cs:26) — recognizer'ы на спанах работают.
- Inline-элементы: атомарные inline-боксы как placeholders (RenderPipeline.Inline.cs:15-19) — WidgetSpan покрыт.
- Жесты: полный набор recognizers + GestureArena + VelocityTracker + платформенные pinch/swipe.
- Scroll: ScrollController (JumpTo/ScrollTo/ScrollIntoView/anchor/snap) + GridSplitter для двух панелей.
- Текст-движок: bidi, justify, FontVariation wght/opsz, FontFeature, Dotted/Dashed/Wavy, Recolor/Incremental для TTS-подсветки.
- Темизация: CSS custom properties + Fluent/Shadcn.


## <a name="part-3"></a>Часть 3: поиск и словарь

Экраны: `search_screen.dart`, `topic_search_screen.dart`, `dict_screen.dart`.
Ключевой фокус: текстовый ввод (IME, русская раскладка, автодополнение, курсор/выделение) и rich-text в результатах.

## Вердикты по потребностям

| Потребность | search | topic | dict |
|---|---|---|---|
| Поле ввода (Text/TextChanged/OnSubmit) | yes — TextBox.cs:42-84 | yes — TextBox.cs:42-53 | yes — TextBox.cs:44,79-84 |
| IME / русская раскладка | yes — InputElement.cs:97-141 + TextInputMethod на всех платформах (Win32/X11/Wayland/macOS/iOS/Android/Browser) | yes — то же | yes — то же |
| Автодополнение | partial — AutoCompleteBox.cs:31 (отдельный контрол, не режим TextBox) | partial — то же | partial — то же |
| Курсор/выделение в поле | yes — InputElement.cs:82-192 (SelectionStart/SetSelectionRange/SelectAll) | yes | yes |
| Скоупы/чипы/переключатели | partial — нет Chip/SegmentedButton; ToggleButton (Buttons.cs:50), ToggleGroup (Shadcn), Expander (Disclosures.cs:11) | n/a | n/a |
| Rich-text подсветка в результатах | yes — Span внутри Text, InlineFormattingEnabled (RenderPipeline.cs:143); <mark>/::highlight псевдоэлемента нет | yes — то же | n/a |
| Виртуализированный список | yes — ItemsRepeater/ListBox + Virtualizer (ItemsRepeater.cs:12, Virtualization/) | yes | yes |
| Служебные состояния (progress/empty/error/omnibox) | yes — Progress*, InfoBar, HyperlinkButton; Card нет — Div+CSS | yes | yes |

## Главные выводы

1. **Текстовый ввод закрыт полностью.** `TextBox` → `Input`/`TextArea` → `InputElement` — контролируемый и неуправляемый режимы, submit, placeholder, disabled. IME-мост `TextInputMethod` реализован на всех платформах (Win32, X11, Wayland, macOS, iOS, Android, HarmonyOS, Browser, Headless); текст приходит через `OnTextInput`/composition, не выводится из клавиш — русская раскладка и мёртвые клавиши работают. Курсор/выделение/SelectAll — на `InputElement` (TextBox пробрасывает `Ref` на input, TextBox.cs:67).

2. **Автодополнение — только отдельным контролом.** `AutoCompleteBox` (sync prefix filter + async `ItemsSourceProvider`, клавиатурная навигация, aria-activedescendant) покрывает потребность, но не является режимом TextBox. Для поисковых операторов/истории/подсказок Стронга — годится как замена поля; для «подсказки внутри обычного TextBox» механизма нет.

3. **Rich-text есть, семантики highlight нет.** `Span` внутри `Text` с per-element `Style` + inline formatting context дают подсветку совпадений разным стилем/цветом в одной строке. Готового `<mark>`-элемента или `::highlight` псевдоэлемента нет — только системные цвета `mark`/`marktext` (SystemColors.cs:45). Сейчас сниппеты в обоих поисках — plain text без разметки совпадений (search_screen.dart:666, topic_search_screen.dart:316), потребность латентная.

4. **Чипов и segmented-контрола нет.** Скоупы (Все/ВЗ/НЗ/Эта книга/В сносках) и переключатели вида собираются из `ToggleButton`/`ToggleGroup`/`RadioButton` + CSS; аккордеон «По книгам» — `Expander` (Disclosures.cs:11).

5. **Виртуализация и состояния — да.** `ItemsRepeater`/`ListBox`/`ItemsControl` на `VirtualizerHost` (variable-height, recycling, overscan); прогресс — `ProgressBar`/`ProgressRing`, ошибки/пустые состояния — `InfoBar` + `Button`. `Card` как контрола нет — карточки (омнибокс, «индекс не установлен») собираются из `Div` + CSS.


## <a name="part-4"></a>Часть 4: модули и настройки

Экраны: `modules_screen.dart`, `settings_screen.dart`, `licenses_screen.dart`.
AwAUI: `/home/ged300/StudyBible/.empryo/tmp/awaui-lab/AwAUI/`.

## Сводка verdicts

| Экран | yes | partial | no |
|---|---|---|---|
| modules_screen | 8 | 0 | 1 (zip-распаковка) |
| settings_screen | 13 | 1 (Escape-shortcut) | 0 |
| licenses_screen | 2 | 1 (Escape) | 1 (showLicensePage) |

## Ключевые находки

- **Файловый пикер на Android — полностью есть.** `StorageProvider.OpenFileAsync` + `AndroidStorageProvider` через `ACTION_OPEN_DOCUMENT` (SAF), persistable URI permissions, MIME-фильтры, multi-select. `src/AwAUI.Platform/StorageProvider.cs:90`, `src/Mobile/AwAUI.Android/AndroidStorageProvider.cs:34`.
- **Ловушка MIME:** расширения `.sb` нет в `s_extToMime` (`src/Mobile/Shared/MobilePlatformLogic.cs:34-78`) — для `.sb` передавать `FilePickerFileType.MimeTypes` явно или мириться с fallback `*/*`. `.zip` и `.json` уже замаплены.
- **Zip-распаковки нет** — только Zlib для картинок (`src/AwAUI.Imaging/Zlib.cs`). Парсинг zip-пачки модулей писать в приложении поверх `StorageFile.OpenReadAsync`.
- **Все контролы настроек есть:** ToggleSwitch, Slider (без divisions — snapping округлением), ToggleGroup single-select, ComboBox/DropDownButton/MenuFlyout, TimePicker, Dialog+FormValidation, CheckBox, Sheet (bottom sheet), Clipboard, FontCollection.RegisterFile/FromMemory для кастомных шрифтов, Launcher.LaunchUriAsync для https-ссылок.
- **Пробелы:** нет `showLicensePage`-аналога (системная страница лицензий пакетов — делать самим), нет Card-примитива (собирать из Border+CSS), нет app-level Shortcut/KeyBinding контрола (Escape — ручной key-event handler), нет SearchBox (TextBox+AutoCompleteBox), нет ZipArchive.

Детали по каждому need — в `awaui-screens-4.json`.


## <a name="part-5"></a>Часть 5: записи, история, план чтения

Scope: bookmarks_screen.dart, history_screen.dart, plan_screen.dart vs AwAUI sources at `.empryo/tmp/awaui-lab/AwAUI`. Read-only audit; full data in `awaui-screens-5.json`.

## bookmarks_screen.dart — Записи (bookmarks + tags + notes)

| Need | Verdict | Evidence |
|---|---|---|
| Search field w/ prefix icon + clear | yes | `AwAUI.Controls/Controls/TextBox.cs:10` |
| Tag filter chips (FilterChip selected) | partial | `Buttons.cs:50` ToggleButton only; no Chip control (chip CSS only in `AwAUI.Shadcn/Combobox.cs:37`) |
| Grouped sections by module/tag | yes | `Primitives/Virtualization/Virtualizer.cs:63` StickyIndices |
| Dense list rows (icon/title/subtitle/actions) | yes | `ListBox.cs:16`, `ItemsControl.cs:28` ItemTemplate |
| Per-row delete button | yes | `Buttons.cs:11` Button+icon (no IconButton class) |
| Swipe actions on rows | partial | `UI/Gestures/SwipeGestureRecognizer.cs:13` primitive only; no dismissible-row control. Note: current UI uses trailing delete buttons, not swipe |
| Multiline note dialog (title + 6-line body) | yes | `TextBox.cs:46` AcceptsReturn→TextArea (:65); `Primitives/Dialog/Dialog.cs:14` |
| Export popup menu (zip/md) | yes | `MenuFlyout.cs:13`, `MenuFlyoutItem` :347 |
| Copy-to-clipboard share | yes | `AwAUI.Platform/Clipboard.cs` |
| Empty states / headers | yes | composed nodes |

## history_screen.dart — История

| Need | Verdict | Evidence |
|---|---|---|
| Virtualized list | yes | `ListBox.cs:63` IsVirtualized; `ItemsRepeater.cs:124` |
| Row variants (dict/search/book) | yes | `ItemsControl.cs:28` ItemTemplate switch |
| Tap → navigation/dialog | yes | `UI/Gestures/TapGestureRecognizer.cs`, `AwAUI.Router` |
| Grouped-by-date sections | no (not needed) | `history_screen.dart:154` renders a FLAT list; no date grouping exists in UI. Sticky headers available via `Virtualizer.cs:63` if added |
| Empty state | yes | conditional node |
| AppBar + back | yes | `AwAUI.UI/Navigation` |

## plan_screen.dart — План чтения

| Need | Verdict | Evidence |
|---|---|---|
| Circular progress ring + % | yes | `ProgressRing.cs:17` (Value, ShowProgressText) |
| Linear progress bars | yes | `ProgressBar.cs:71` |
| Week strip of 7 day dots | partial | no week-strip control; `Calendar.cs:76` is month-grid only — compose manually |
| Per-reading done check + strikethrough | yes | `Buttons.cs:73` CheckBox (3-state) / ToggleButton |
| Calendar/date grid | yes | `Calendar.cs:76` Single/Multiple/Range, FirstDayOfWeek (screen doesn't use one today) |
| Plan cards + start/stop buttons | yes | `Buttons.cs:11` + styled containers |
| Reading map grouped sections w/ bars | yes | `ItemsControl.cs:41` + `ProgressBar` |
| Day rows + mark-as-read | yes | composed rows + Button |

## Gaps summary

- **No swipe-to-action/dismiss list-item control** — only `SwipeGestureRecognizer`/`PanGestureRecognizer` primitives; must be hand-composed (relevant if bookmarks migrate to swipe-delete).
- **No FilterChip/Chip control** — ToggleButton covers state; chip visuals need styling (Shadcn chip CSS exists only inside Combobox).
- **No week-strip / calendar-week view** — Calendar is month-grid; the 7-dot strip is custom composition.
- **No ListTile/ListViewItem abstraction** — all rows are ItemTemplate compositions (consistent across all three screens).
- Everything else (virtualized lists, sticky group headers, multiline TextBox, Dialog, MenuFlyout, ProgressRing/ProgressBar, CheckBox, Clipboard, Calendar) is covered by first-party controls.

