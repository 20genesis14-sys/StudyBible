# Архитектурный анализ оригинала StudyBible и предложения для первого порта на C# (.NET 11 + AwAUI)

> **Дата:** 2026-12-18  
> **Статус:** аналитическое предложение к Этапу 1 миграции (код не изменялся; документ самодостаточен для независимого ревью вторым советником).  
> **Базовые источники:** исходный код `crates/`, `apps/studybible-flutter/rust/src/api/`, `apps/studybible-flutter/lib/`; `docs/DECISIONS.md`; `docs/adr/0001–0044`; `docs/plans/DOTNET-MIGRATION-ASSESSMENT-2026-12-17.md`; `docs/plans/FUTURE-FEATURES-DOTNET-ERA-2026-12-16.md`; `docs/migration/{RUST-INVENTORY,AWAUI-SCREENS-AUDIT,TEST-CATALOG,FLASH-AUDIT-REVIEW}-2026-12-18.md`; отчёты разведки `docs/experiments/` (golden-gate, AOT-аудит и эмпирика, memory-gate, iOS/Linux→Win/Wine зонды, csharpc feasibility/defects, ARM32, F-Droid, AwAUI a11y и карта кода).

---

## 0. Зафиксированные рамки и горизонт развития

Решение владельца о миграции и стеке **принято и не оспаривается** — вся архитектура проектируется внутри этих рамок:

- **Стек:** **.NET 11 + NativeAOT** на всех целевых платформах (Windows, Linux, macOS, Android, iOS через net11 preview workload до переезда на net12; Web — на этапе 5). Графика, текст и UI — **AwAUI**.
  > Примечание (2026-12-19): в upstream AwAUI уже есть бэкенд HarmonyOS NEXT (`src/Mobile/AwAUI.HarmonyOS`, OHOS NDK через P/Invoke, без JNI) — HarmonyOS можно считать возможным дополнительным таргетом-кандидатом; нами не проверялось, ничего не собиралось и не запускалось (DECISIONS.md, 2026-12-19).
- **Главный актив, переезжающий без изменений:** SQLite-модули `.sb`/`.sbz` (схема v1 + `span_pack`/`token_pack`/`align_pack`/`xrefs_pack`), слои `*-strongs`, `xrefs-consensus`, `step-orig-idx`, `knowledge.sb`, `semantic-vec`, пользовательская база `userdata.db` (схема v4), таблицы профилей/версификаций (`data/`), шрифты OFL, золотые фикстуры (`data/tests/`, `crates/studybible-text/tests/golden/`), оффлайн-конвертеры (`studybible-convert` + `studybible-cli` на ПК) и Python-пайплайн `tools/strongs/`.
- **Четыре неизменных принципа** (`docs/DECISIONS.md`, `DOTNET-MIGRATION-ASSESSMENT-2026-12-17.md` §5):
  1. **Эталонное качество текста везде на любом языке** (иврит с никудом и кантилляцией/теамим, политонический греческий, смешанный BiDi — одинаковый рендер на всех ОС).
  2. **Безупречная скорость** (глава ≤ 50 мс, поиск ≤ 200 мс, холодный старт ≤ 1 с, память ≤ 150 МБ при одном открытом переводе).
  3. **Полная кастомизируемость** (Workspace → Pane → Layer, «текст над текстом», плагины).
  4. **Опорный принцип:** UI заменяем, ядро от него не зависит (критически важно при `bus factor = 1` и возрасте AwAUI ~1 месяц).
- **Горизонт будущих фич (закладывать в границы уже сейчас, реализовывать по этапам):**
  - Формат модулей **v2** (ADR 0018) и обобщение модели контента за пределы Библии (`section → subsection → unit`).
  - **Система расширений** (ADR 0009, 0020): `ContributionRegistry` + лестница движков `data | ui (декларативный DSL) | web`.
  - **Тематический / семантический поиск** (F1 `topic-idx` без dense-векторов + `semantic-vec` на `harrier-270m` int8, ADR 0044).
  - **Древо знаний** (F2 `knowledge.sb`, 14 554 сущности, entity-link `{...}`, хронология, атлас, ADR 0024/0026).
  - **Синхронизация через папку** immutable event-batch'ами (ADR 0040), полная кастомизация раскладки (ADR 0014), аудио-библии с таймкодами и позднее возвращение нейромодели автоударений.

---

## 1. Глубокая оценка архитектуры оригинала (Rust + Flutter)

Текущее приложение состоит из ~14.4K строк Rust в `crates/` (без `studybible-convert` и `bakeoff` — ~9.7K), ~5.0K строк бизнес-логики в `apps/studybible-flutter/rust/src/api/` (плюс 3.9K автогена FRB) и ~31.5K строк ручного Dart в `apps/studybible-flutter/lib/` (плюс 6.7K автогена FRB).

```mermaid
flowchart TD
  subgraph Dart["Flutter / Dart (~31.5K строк + 6.7K FRB)"]
    UI["15 экранов + ReadingScreen + 6 part-файлов (8 551 строк)"]
    Globals["Глобальные синглтоны: state.dart, data.dart, userDataBus, contributions"]
    Dup["Дубликаты домена для Web: vrs_parser, search_norm, frag, orig_idx_reader, refs"]
    BridgeD["native_bridge_io (907) / native_bridge_web (1 694)"]
  end

  subgraph BridgeR["Rust FFI-мост (apps/.../rust/src/api, 5 004 строк)"]
    ApiMod["api/module.rs (2 615): LRU-кэш, слои strongs/xrefs, @lex/@entity DSL, хронология"]
    ApiSem["api/semantic.rs (1 170): весь движок тематического поиска"]
    ApiOrig["api/orig_idx.rs (439): индекс оригинала"]
    ApiUd["api/userdata.rs (556) + voice.rs (42) + experimental.rs (281)"]
  end

  subgraph Crates["Rust Workspace (crates/)"]
    Core["studybible-core (1 618): чистый домен, 0 IO"]
    Store["studybible-store (6 604): SQLite v1, pack, FTS5, userdata, disk LRU"]
    Text["studybible-text (1 102): прототип USFM + harfrust + 2-ярусный layout"]
    Accent["studybible-accent (406): tract-onnx + yo/lexicon"]
  end

  UI --> Globals --> BridgeD
  UI --> Dup
  BridgeD -->|FRB FFI| BridgeR
  BridgeR --> Store --> Core
  BridgeR --> Text
  BridgeR --> Accent
```

### 1.1 Что в оригинале удачно — обязательно сохранить

1. **Чистота домена `studybible-core` (1 618 строк).** Единственная внешняя зависимость — `unicode-normalization`. Запрет `std::fs` и `std::thread::sleep` зафиксирован механически (`crates/studybible-core/clippy.toml`). Профили книг (`books.tsv`), 6 версификаций (`.vrs`) и `verse_map.tsv` вшиты как данные, а не захардкожены логикой.
2. **Стеко-нейтральные контракты данных и золотые оракулы.** Схема `.sb` v1 с опциональными таблицами, флагом `meta.required="pack"`, varint-упаковкой (`pack.rs`), defensive SQLite (`SQLITE_DBCONFIG_DEFENSIVE`, `trusted_schema=OFF`), тонким индексом `step-orig-idx` и золотыми фикстурами (`data/tests/vrs_golden.json`, `references.tsv`, `versification.tsv`, `crates/studybible-text/tests/golden/*.txt`) делают порт проверяемым побайтово и попиксельно.
3. **Контентная привязка выделений `frag` (`{exact, pre, post}`)** и схема `userdata.db` v4 с `tombstones`/`rev`/`device` и `relink` по каноническим диапазонам. Выделения переживают смену движка рендера и обновления модулей.
4. **Правильная концептуальная иерархия UI-состояния (ADR 0014, 0019, 0020):**
   - **App** владеет единым TTS, журналом истории и кэшем модулей;
   - **Workspace** (`ReaderWorkspace`) владеет стеком позиций (до 250 шагов, персистентным) и раскладкой панелей;
   - **Pane** — лишь проекция позиции с `link_group` для синхронизации (не копия читалки);
   - **Layer** — точка расширения с декларативными потребностями в данных (`needsData`) и вечным `typeId` (`ContributionRegistry`, soft-skip неизвестных);
   - **`UserDataBus`** — легковесная шина с областью `(module, book, chapter)` для точечной инвалидации без полных перечиток.
5. **Политика тестов ADR 0042:** компактный критический набор (цель ~100 высокоценных контрактных тестов вместо 500 медленных, бенчмарки вынесены из обычного прогона).

### 1.2 Что в оригинале неудачно — перепроектировать при порте

1. **«Толстый мост» вместо тонкого FFI (`apps/studybible-flutter/rust/src/api/`, 5 004 строки).**
   - Вопреки ADR 0001 («binding is single and thin»), именно в слое FFI осела критическая бизнес-логика: кэш соединений и LRU-политика (`api/module.rs:53–390`), поиск/проверка/инъекция слоёв `*-strongs` и `xrefs` (`api/module.rs:691–1226`), **420-строчный разбор карточек лексикона и `knowledge.sb`** (`query_lex_and_entity`, `api/module.rs:1316–2045`), весь **тематический поиск** (`api/semantic.rs`, 1 170 строк) и весь **индекс оригинала** (`api/orig_idx.rs`, 439 строк).
   - **Хак `@-команд` поверх `chapter_doc`** (`api/module.rs:1229–1251`): `@lex:`, `@entity:`, `@dict_glosses:`, `@book_chronology:`, `@visual_aid:`, `@layer_status:` мультиплексированы в строковый параметр `book` исключительно чтобы не перегенерировать `frb_generated`. В C# это нужно заменить нормальными типизированными контрактами.
   - **11 глобальных процессных `static LazyLock<Mutex<...>>` / `OnceLock`** (`MODULES`, `USERDATA`, `XREF_LAYER`, `XREF_PANEL`, `CACHE_PINNED`, `CACHE_BUDGET`, `LAYER_STATUS`, `ACCENTOR`, `BOOK`, `FONTS`, `SHAPER`) — скрытое состояние, ломающее изоляцию тестов и будущий multi-window.
2. **Номинальность «портов и адаптеров».** В `studybible-core` существует ровно **один** `trait` (`Speech`, 3 метода, `speech.rs:23`), в `studybible-store` — **ноль** `trait`'ов. `studybible-store` жёстко спаян с `rusqlite` и `std::fs`, поэтому при появлении Web пришлось писать второй параллельный бэкенд в Dart, а для будущего v2 (ADR 0018) нет готовой точки подмены.
3. **Шесть дублирующих реализаций домена между Rust и Dart (налог Web + FFI):**
   - `versification.rs` (328) ↔ `vrs_parser.dart` (216);
   - `normalize.rs` + `search.rs` ↔ `search_norm.dart` (222);
   - `frag.rs` (97) ↔ `frag.dart` (150);
   - `orig_idx.rs` (439) ↔ `orig_idx_reader.dart` (171);
   - `book.rs` (`books.tsv`) ↔ таблицы `kCatalog`/`kShortName*` в `data.dart` (~330 строк);
   - `reference.rs` (222) ↔ отдельный парсер `refs.dart` (481), живущий только в Dart.  
   Единый C#-рантайм на всех платформах (включая WASM) полностью устраняет это расслоение.
4. **Псевдо-декомпозиция читалки через `part of`.** `reading_screen.dart` (1 925) + 6 `part`-файлов (`chapter_renderer.dart` 2 789, `reader_chrome.dart` 1 666, `reader_controller.dart` 991, `pane_controller.dart` 524, `reader_pane.dart` 475, `reader_line.dart` 181) = **8 551 строка одной единицы компиляции** с общими приватными полями `_ReadingScreenState`. `ContributionRegistry` добавлен поздно и реально используется только в одной точке (`reader_chrome.dart:673`), а не управляет конвейером рендера слоёв.
5. **Утечка UI-фреймворка в модели и глобальные синглтоны в Dart.** `Settings`, `ReadProgress`, `Notes`, `ReadingHistory`, `ReaderWorkspace`, `UserDataBus` наследуют `Flutter ChangeNotifier` и живут как глобальные переменные (`state.dart`, `data.dart`, `userdata_bus.dart`). Даже чисто-логический `ReaderWorkspace` оказался связан с `package:flutter/foundation.dart` и bridge persistence (отмечено в `FLASH-AUDIT-REVIEW-2026-12-18.md`, поправка #3).
6. **Опасная граница кодировок UTF-8 ↔ UTF-16.** В `.sb` таблице `span_pack` поля `(start, len)` — это **байтовые смещения UTF-8** внутри `verses.text` (`crates/studybible-store/src/module.rs:598`); `frag.rs` тоже возвращает байтовые смещения UTF-8. В C# строки хранятся в UTF-16 (`string`/`char`). Без жёсткого инварианта «UTF-8 срезы разрешаются в `ReadOnlySpan<byte>` строго внутри `Data`-адаптера до декодирования в `string`» порт гарантированно получит тихие сдвиги на кириллице, греческом и иврите.
7. **Хак хранения настроек и workspace в таблице записей `userdata.db`** (`kind=mark, module='settings', book='SET'/'WS'`). Для обратной совместимости с существующей `userdata.db` v4 физический формат хранения **нужно сохранить**, но спрятать за отдельными интерфейсами `ISettingsStore` и `IWorkspaceStore` на уровне адаптера, чтобы домен и UI не знали о «фиктивных закладках».

---

## 2. Центральный вопрос: делать всё модулями или иначе?

Прежде чем сравнивать стили, разделим два смысла слова «модуль»:
- **Модули данных (`.sb`/`.sbz`):** формат поставки текстов, словарей, слоёв и индексов — остаётся неизменным.
- **Модульность кода:** как организованы проекты (`.csproj`), зависимости, границы фич и точки расширения в C#-кодовой базе.

Ниже разобраны 4 архитектурных стиля с учётом лучших практик .NET 11 + NativeAOT и кроссплатформенных приложений (VS Code, Obsidian, Avalonia/Uno, Functional Core / Imperative Shell, Modular Monolith + Vertical Slices).

### 2.1 Сравнение архитектурных стилей

| Критерий | A. Зеркало Rust-крейтов (8–12 `.csproj` по техслоям) | B. Плоский монолит (1 `.csproj` + хосты) | **C. Модульный монолит (4 сборки) + вертикальные срезы + `ContributionRegistry` (Рекомендуемый)** | D. Микроядро + plugin-first фичи (VS Code / Eclipse style) |
|---|---|---|---|---|
| **Физическая структура** | `Core`, `Store`, `Text`, `Accent`, `Search`, `Semantic`, `OrigIdx`, `Knowledge`, `Workspace`, `UI`… | Один `StudyBible.csproj` на весь код | **4 библиотеки:** `Core`, `Data`, `App`, `UI.AwAUI` + тонкие хосты платформ | `Contracts` + `Host` + 10–15 отдельных feature-модулей с манифестами |
| **Заменяемость UI (опорный принцип)** | Да, но размыта между `Text`/`Workspace`/`UI` | **Нет** — `using AwAUI.*` быстро просочится в домен | **Да, механически** (тест ссылок `.csproj`: `Core`/`Data`/`App` не видят `AwAUI.*`) | Да |
| **Совместимость с NativeAOT** | Повышенный налог аннотаций тримминга и дублей DTO на стыках | Хорошая, но тяжело локализовать AOT-дефекты | **Отличная:** один AOT-чистый `Core`, локализованный AOT-контракт `Data`, строгий запрет `AwAUI.Mvvm` в `UI.AwAUI` | **Конфликт:** `AssemblyLoadContext` для динамических плагинов в NativeAOT не работает |
| **Готовность к будущим фичам (v2, плагины, F1/F2, sync)** | Средняя: старая нарезка отражает границы FFI/Cargo, а не домены (`api/` раздут) | Слабая: всё сцеплено, тяжело менять v1→v2 | **Высокая:** узкие порты (`IModuleReader`, `ISearchEngine`, `IKnowledgeStore`, `IUserDataStore`) + реестр контрибьюций для слоёв/панелей/действий | Максимальная для внешних плагинов, но избыточная для базового каркаса |
| **Цена поддержки (1 владелец + ИИ-агенты)** | Высокая: много `.csproj`, частые кросс-проектные правки, длиннее контекст | Минимальная вначале, высокая на 30K+ строк | **Оптимальная:** правка одной фичи живёт в одном вертикальном срезе, компилятор держит 4 жёстких барьера | Очень высокая: +30–50% церемонии до первой читаемой главы (ловушка Eclipse из ADR 0020) |
| **Скорость тестов и сборки** | Медленнее из-за графа MSBuild | Быстро, но тесты тянут UI-граф | **Мгновенные** unit-тесты `Core` и `App` без SQLite/UI; отдельные контракт-тесты `Data` | Средняя |

### 2.2 Почему «зеркалить все Rust-крейты 1-в-1» — ошибка

1. **Старая нарезка возникла из ограничений Rust/FFI, а не предметной области.** `studybible-accent` стал отдельным крейтом, чтобы изолировать `tract-onnx` от конфликта с `sherpa-onnx` (комментарий в `crates/studybible-accent/Cargo.toml:12`) — в новой версии нейромодель вообще отложена. `studybible-text` возник как экспериментальный обход закрытого текстового пайплайна Flutter через `harfrust` — в новом стеке шейпер уже внутри `AwAUI.Text`. А 5 000 строк реальной логики (`semantic`, `orig_idx`, `knowledge`, `lexicon`, `layers`) вообще не попали в крейты и застряли в `apps/studybible-flutter/rust/src/api/`.
2. **Лишние границы сборок в .NET вредны при NativeAOT и работе с агентами.** Каждая лишняя сборка вынуждает открывать `public` внутренние типы, плодить мапперы DTO и тащить дублирующие настройки тримминга.
3. **При этом «полная немодульность» (Вариант B) недопустима:** при `bus factor = 1` у AwAUI и вероятности смены UI-оболочки (например, на Avalonia UI) граница «ядро без UI» должна охраняться **компилятором** (отдельным `.csproj`), а не договорённостью в голове.

### 2.3 Рекомендуемая архитектура: Модульный монолит (4 сборки) + Вертикальные срезы + Точечное микроядро (`ContributionRegistry`)

```mermaid
flowchart TB
  subgraph Hosts["Тонкие платформенные хосты (50–300 строк каждый)"]
    HDesktop["StudyBible.Desktop\n(Win / Linux / macOS)"]
    HAndroid["StudyBible.Android\n(Activity, SAF, MediaSession, TTS)"]
    HiOS["StudyBible.iOS\n(Metal, AVSpeech, AudioSession)"]
    HWeb["StudyBible.Web (Этап 5)\n(WASM, OPFS)"]
  end

  subgraph UI["StudyBible.UI.AwAUI — заменяемая оболочка"]
    Screens["Экраны .awaui + State&lt;T&gt; (без строкового AwAUI.Mvvm)"]
    Canvas["DrawingSurface: интерлинеар + flat-строки + кастомный тулбар выделения"]
    ShaperAdapter["AwAuiTextShaper : ITextShaper (обёртка AwAUI.Text + NFC)"]
  end

  subgraph App["StudyBible.App — вертикальные срезы (0 ссылок на AwAUI.*)"]
    Slices["Features/\nReader · Interlinear · Compare · Search · TopicSearch\nLexicon · Knowledge · Notes · Plans · Modules · Voice · Extensions"]
    WS["Workspace: ReaderWorkspace, WorkspaceConfig, ContributionRegistry, UserDataBus"]
    Composer["TierComposer (бывш. studybible-text/layout + model) поверх ITextShaper"]
    Batch["ChapterDataPipeline: сбор needsData слоёв в 1 батч на главу"]
  end

  subgraph Data["StudyBible.Data — адаптеры хранения v1 (0 ссылок на AwAUI.*)"]
    Sbz["Modules/: .sb/.sbz (ZstdSharp.Port), pack, disk LRU, UTF-8→UTF-16 декодер"]
    Fts["Search/: FTS5, notes, strong fast-path"]
    Sem["Semantic/: semantic-vec + будущий F1 topic-idx"]
    Orig["OrigIdx/: step-orig-idx (varint postings)"]
    Know["Knowledge/: knowledge.sb (F2 сущности, связи, хронология)"]
    Ud["UserData/: userdata.db v1→v4, ZIP/MD, Settings/WS адаптеры, хуки ADR 0040"]
    Layers["Layers/: автообнаружение и инъекция *-strongs / xrefs / BAB"]
  end

  subgraph Core["StudyBible.Core — Functional Core (0 IO, 0 SQLite, 0 UI)"]
    Domain["BookCatalog · Versification · VerseMap · Reference · Normalize\nText/w1 · Frag · Speech + DictAccentor · ContentCoords"]
    Ports["Узкие порты:\nIModuleReader · IModuleCatalog · IUserDataStore · ISearchEngine\nITopicSearchEngine · IKnowledgeStore · IOrigIndex · ITextShaper\nISpeechEngine · IAccentor · ISettingsStore · IWorkspaceStore"]
  end

  Hosts --> UI
  Hosts --> App
  Hosts --> Data
  UI --> App
  UI --> Core
  App --> Core
  Data --> Core
```

**Ключевые архитектурные правила и лучшие практики для .NET 11 + NativeAOT:**

1. **Направление зависимостей строго однонаправленное (Clean/Hexagonal):** `Core` не зависит ни от кого; `Data` и `App` зависят только от `Core`; `UI.AwAUI` зависит от `App` и `Core`; платформенные хосты выполняют **Composition Root** (собирают граф зависимостей на старте). **Никаких глобальных `static`-синглтонов** — всё состояние процесса (`AppSession`) создаётся явно, что даёт 100% изоляцию тестов и готовит multi-window.
2. **Внутри `App` и `Data` — вертикальные срезы по фичам (Vertical Slice Architecture),** а не «горизонтальные помойки» `Services/` + `Models/` + `Helpers/`. Когда правится «поиск» или «заметки», все связанные типы, запросы и сценарии лежат в одной папке `Features/Search/` и `Data/Search/`.
3. **Functional Core / Imperative Shell + Data-Oriented Design для текста:**
   - Все вычисления координат, нормализации, `frag`, `w1`, ярусного layout и батч-композиции главы — чистые детерминированные функции над неизменяемыми структурами (`readonly record struct`, `ReadOnlySpan<char>`, `ArrayPool<T>`).
   - Уходит 8 551-строчный монолит `ReadingScreen`: вместо `part`-файлов с общими полями — независимые `WorkspaceState`, `PaneState`, `ChapterPipeline`, `TierComposer`, `SelectionController`, `PageSwipeController` и тонкие `.awaui`-представления.
4. **Прямой конвейер слоёв (`ContributionRegistry` + `ChapterDataPipeline`) с Дня 1:**
   - Встроенные слои (`layer.compare`, `layer.footnotes`, `layer.xrefs`, `layer.strongs`, `layer.interlinear`, `layer.bab`, `layer.knowledge`) регистрируются через `IContributionRegistry` с вечными `typeId` (правило SMAPI, ADR 0020) и декларируют `ChapterDataNeeds`.
   - Загрузчик собирает потребности активных слоёв в **один батч на главу**, а рендерер строит неизменяемый `ChapterViewModel` — без `setState`-штормов и без флагов в монолите.
   - Базовый каркас (стек навигации, TTS, рендер текстового потока, панели) остаётся вне реестра — ловушка Eclipse исключена.
5. **AOT-дисциплина с первой строки (подтверждено эмпирически `AWAUI-AOT-EMPIRICAL-2026-12-18.md`):**
   - **Полный запрет строкового `AwAUI.Mvvm`** (`PropertyPath`, `Binding.Attach`, `ObservableStateAdapter`, строковые `SortDescription`) и `AutoGenerateColumns` в `DataGrid` — они **молча** возвращают `null`/пустоту под NativeAOT! Реактивность UI — только идиоматичные для AwAUI `State<T>` / `Computed<T>` + `.awaui` source generator.
   - **Компиляционный DI или ручной Composition Root** (никакого reflection-сканирования сборок).
   - **Source-generated `System.Text.Json`** (`[JsonSerializable]`) для всех JSON-контрактов (`WorkspaceConfig`, `Settings`, `userdata` export/import, `plans.json`, `strongs.json`).
   - **Прямой `Microsoft.Data.Sqlite`** без EF Core / Dapper.
6. **Уточнение модели плагинов под NativeAOT (важная поправка к `FUTURE-FEATURES-DOTNET-ERA`):**
   - В документе `FUTURE-FEATURES-DOTNET-ERA-2026-12-16.md` для десктопа упоминался `AssemblyLoadContext`. **В выбранном стеке NativeAOT `AssemblyLoadContext` невозможен** (в бинарнике нет JIT и IL-загрузчика).
   - Это делает стратегию ADR 0020 **единственно верной и кроссплатформенной**: внешние плагины = `engine: "data"` (`.sbz` + `manifest.json`) и `engine: "ui"` (декларативный JSON-DSL + узкие запросы к `Core`/`Data`, которые рендерит наш собственный AwAUI-код). Такой плагин работает идентично на Windows, Linux, Android, iOS (без нарушения правил App Store) и Web, и не требует рефлексии.
7. **Задел под формат v2 (ADR 0018) и внебиблейские корпуса без переусложнения:**
   - Порт `IModuleReader` оперирует каталогом разделов модуля (`ModuleCatalog`), а не захардкоженным 66-книжным каноном; конкретная SQLite-реализация (`SqliteModuleReader`) живёт в `StudyBible.Data`. Когда измерения потребуют v2, добавляется `StudyBible.Data.V2` под тот же `IModuleReader` + общие контракт-тесты.

---

## 3. Оценка первого шага миграции (предложение владельца)

Предложение владельца: взять участок **`core + text + accent`** (минимум SQLite), поднять **`csharpc`-скелет**, портировать один модуль и прогнать тесты из каталога, чтобы проверить конвейер конец-в-конец.

Разберём предложение по частям на основе фактов из разведки.

### 3.1 `csharpc`-скелет — **НЕ рекомендуется** как скелет Этапа 1

Идея проверить нативный конвейер конец-в-конец правильная, но **`csharpc` проверяет не наш конвейер** и привносит чужие дефекты в критический путь:

| Факт из разведки | Последствие для Этапа 1 |
|---|---|
| **Принятый стек — `.NET 11 + NativeAOT`**, а вердикт `CSHARPC-ANDROID-FEASIBILITY-2026-12-18.md` §8 прямо говорит: *«использовать csharpc сейчас — нет, как основную ставку; ставить миграцию — неоправданный риск»* | Скелет на `csharpc` придётся выбросить или переписывать под MSBuild/ILCompiler, как только дойдём до SQLite, NuGet и AwAUI |
| **3 дефекта P0** воспроизводятся прямо на нашей Linux-машине (`CSHARPC-DEFECTS-2026-12-18.md`): отравленный кэш `~/.cache/csharpc` без версии clang (#1), сломанный `SiblingClang()` на bare soname → конфликт clang-23 vs LLVM-18 (#2), отказ линковки потоков на `ld.bfd` из-за TLS-символа `__csp_tl_owned_mutexes` (#3) | Агенты потеряют дни на обходы дефектов 2-месячного компилятора вместо отладки конвейера StudyBible |
| **Дефект P2 #9** (необъяснённый флип `GC.ReRegisterForFinalize` от раскладки стековых кадров) и **отсутствие ICU на Android** (`DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1` как единственный обход; `OperatingSystem.IsAndroid() => false`) | StudyBible критически зависит от Unicode-нормализации/глобализации (иврит, греческий, русский поиск); инвариантный режим ломает реальные сценарии |
| **`csharpc` не проверяет реальные риски нашего стека:** trimming/NativeAOT в `ILCompiler`, `Microsoft.Data.Sqlite` + `ZstdSharp.Port`, source-генератор `.awaui`, `AwAUI.Text`, iOS/Linux→Win сборки | Ложное ощущение «конвейер проверен», притом что ни один боевой узел не задействован |

**Разумная роль `csharpc`:** оставить его в режиме **неблокирующего наблюдаемого датчика** (отдельный 15-строчный smoke-скрипт раз в 1–2 месяца: «компилируется ли чистый `StudyBible.Core` под `csharpc`?»), но **скелет решения строить сразу на штатном `.NET 11` SDK + `PublishAot=true`**.

### 3.2 Выбор участка `core + text + accent` — разумная идея, но состав нужно скорректировать

| Крейт в предложении | Реальное состояние в коде и решениях | Вердикт для Шага 1 |
|---|---|---|
| **`studybible-core`** (1 618 строк, 0 SQLite, 1 зависимость `unicode-normalization`) | Чистый домен, 100% покрыт золотыми фикстурами (`vrs_golden.json`, `references.tsv`, `versification.tsv`, `text.rs`, плюс Dart-оракулы `refs_test.dart` и `search_norm_test.dart`) | **ДА — идеальный первый модуль.** Портировать целиком + 100% зелёный прогон каталога тестов |
| **`studybible-text`** (1 102 строки: `model.rs` 276, `shape.rs` 155, `layout.rs` 347, `golden.rs` 287) | `shape.rs` — обёртка `harfrust`; гейт Этапа 0 (`AWAUI-TEXT-GOLDEN-GATE-2026-12-18.md`) уже доказал **100% бит-в-бит паритет `AwAUI.Text.OpenTypeShaper` с `harfrust`** на NFC. А `model.rs` + `layout.rs` + `golden.rs` — живой контракт интерлинеара | **ЧАСТИЧНО И ИНАЧЕ:** `shape.rs` не портировать; портировать `model.rs` + `layout.rs` за портом `ITextShaper`, подключить адаптер `AwAUI.Text` (с NFC) и закрыть `gen-1-1.txt`, `jhn-1-1.txt`, `ruth-ch1-layout.txt` |
| **`studybible-accent`** (319 строк + тест) | По решению владельца (`DOTNET-MIGRATION-ASSESSMENT-2026-12-17.md`, вводная №5) **нейромодель отложена** на поздний этап; на паритете — словарные ударения + ё-словарь. В коде `Accentor::new` жёстко требует `tract_onnx` и `accent.onnx` | **НЕТ в полном виде.** Не тащить `Microsoft.ML.OnnxRuntime` ради отложенной фичи. Перенести только **словарную часть** (`yo_words.tsv` + `lexicon.tsv` + `PronounceDict` из `lib/voice/pronounce.dart`, ~120 строк чистого C#) за интерфейсом `IAccentor` |

### 3.3 Что упущено в идее «только без SQLite»

Если Шаг 1 вообще не касается `.sbz`/SQLite и `AwAUI.Headless`, мы не проверим **главные технические швы миграции**:
1. Декодинг UTF-8 срезов `span_pack` (`Microsoft.Data.Sqlite` + `ZstdSharp.Port`) под **NativeAOT trimming** (0 предупреждений `IL2xxx`/`IL3xxx`).
2. Работу **полного боевого тулчейна**: `.NET 11` + `PublishAot=true` (linux-x64 и android-arm64) + `AwAUI` source-gen + `AwAUI.Headless` PNG-рендер (тулчейн уже установлен и проверен в `AWAUI-TOOLCHAIN-SETUP-2026-12-19.md`).

Поэтому в лучшем варианте первого шага к `Core` + `TierComposer` добавляется **минимальный read-only срез `Data`** (открытие 1 главы из реального `russyn.sbz`), прогоняемый сквозь NativeAOT и headless-рендер.

---

## 4. Предлагаемые варианты решения (архитектура + Шаг 1)

### Вариант 1 (РЕКОМЕНДУЕМЫЙ — сильнейший): «Модульный монолит (4 сборки) + Сквозной вертикальный пилот-конвейер на .NET 11 NativeAOT»

**Архитектура:** 4 библиотеки (`StudyBible.Core`, `StudyBible.Data`, `StudyBible.App`, `StudyBible.UI.AwAUI`) + тонкие платформенные хосты, вертикальные срезы внутри, узкие порты в `Core`, встроенный `ContributionRegistry` + `ChapterDataPipeline`.

**Состав Шага 1 (оценка: 1–1.5 недели):**
1. **Скелет `.NET 11` solution** (`dotnet/StudyBible.sln`, `Directory.Build.props`, `global.json`):
   - `<PublishAot>true</PublishAot>`, `<IsAotCompatible>true</IsAotCompatible>`, `<WarningsAsErrors>` на все `IL2xxx`/`IL3xxx`.
   - Автоматический **архитектурный тест зависимостей** (30 строк): сборки `Core`, `Data`, `App` не имеют ссылок на `AwAUI.*` и `Microsoft.Data.Sqlite` (кроме `Data`).
2. **Полный порт `StudyBible.Core`** (1 618 строк Rust → C#):
   - `BookCatalog` (`books.tsv`), `Versification` + `VerseMap` (6 `.vrs`), `Reference` (объединив лучшие правила `reference.rs` и `refs.dart`), `Normalize.ForSearch`, `Chapter`/`Block`/`Span` + `Words` (`w1`), `Frag` (с явной конверсией UTF-8/UTF-16), `Speech.Speakable` + словарный `DictAccentor : IAccentor` (`yo_words.tsv`, `lexicon.tsv`, `PronounceDict`).
   - **Порт тестов-оракулов из каталога:** `vrs_golden.json` (100% построчное совпадение), `references.tsv`, `versification.tsv`, `text.rs`, `refs_test.dart`, `search_norm_test.dart`, `plans_test.dart`, тесты `DictAccentor`.
3. **Порт ярусного композера (`TierComposer`) поверх `ITextShaper`** + тонкий адаптер `AwAuiTextShaper` (с обязательной NFC-нормализацией):
   - Перенос `model.rs` и `layout.rs` (включая `hit_test` и `stack_id`), отказ от `shape.rs`/`harfrust`.
   - **Контракт-гейт:** 100% прохождение золотых фикстур `gen-1-1.txt`, `jhn-1-1.txt`, `ruth-ch1-layout.txt` в CI.
4. **Минимальный сквозной smoke-срез «`.sbz` → глава → NativeAOT → PNG»:**
   - В `StudyBible.Data` — только открытие `.sbz` (`ZstdSharp.Port`, потоково, `PRAGMA mmap_size=0`), чтение 1 главы (`verses` + `span_pack` с UTF-8-срезом до декодинга в `string`) и базовый FTS5-запрос (проверка `snippet()`/`MATCH` в `Microsoft.Data.Sqlite`).
   - Публикация **NativeAOT** (`linux-x64` + `android-arm64`) с проверкой **0 IL-предупреждений** + прогон `AwAUI.Headless` рендера 1 стиха Быт 1:1 и 1 главы Руфь 1 в PNG (по рецепту `AWAUI-TOOLCHAIN-SETUP-2026-12-19.md`).
5. **Опциональный датчик `csharpc`** (вне критпути): отдельный скрипт `scripts/probe-csharpc-core.sh`, не входящий в CI/сборку.

| Плюсы | Минусы и компромиссы |
|---|---|
| За 1–1.5 недели проверяет **реальный** сквозной конвейер (`.sbz` → `Core` → `AwAUI.Text` → `Headless PNG` → `NativeAOT` Linux+Android) | Чуть шире минимального объёма (касается 1 файла SQLite-ридера и headless-рендера на Шаге 1) |
| Сразу ловит и фиксирует главные швы: UTF-8 `span_pack`, NFC в `AwAUI.Text`, trimming `Microsoft.Data.Sqlite` + `ZstdSharp.Port` | Требует фиксации базовых портов (`IModuleReader`, `ITextShaper`) чуть раньше, чем перенесён весь `store` (приемлемо: интерфейсы узкие, эволюционируют дёшево) |
| Ноль выброшенной работы: ни `csharpc`-костылей, ни отложенного `OnnxRuntime` | Не закрывает iOS `AwAUI.iOS` на реальном симуляторе (выносится отдельным облачным прогоном Devin на старте Этапа 2) |

---

### Вариант 2 (Консервативный / минимальный Шаг 1): «Чистый `Core` + `TierComposer` на .NET 11 NativeAOT (строго без SQLite и без UI-рендера)»

**Архитектура:** та же 4-сборочная модульная структура, что в Варианте 1.  
**Отличие только в объёме Шага 1 (оценка: 3–5 дней):**
- Создаётся `.NET 11` solution (`StudyBible.Core` + `StudyBible.Tests` + консольный NativeAOT smoke-бинарь).
- Портируется `StudyBible.Core` + `DictAccentor` + `TierComposer` + адаптер `AwAUI.Text` (только консольный вызов `OpenTypeShaper` без окон/headless-хоста).
- Прогоняются все чистые тесты из каталога (`vrs_golden`, `references`, `versification`, `text`, `refs`, `search_norm`, `gen-1-1`, `jhn-1-1`, `ruth-ch1-layout`) в обычном `dotnet test` и под NativeAOT-консолью.
- SQLite/`.sbz` и `AwAUI.Headless` откладываются на Шаг 2 (порт `StudyBible.Data`).

| Плюсы | Минусы и компромиссы |
|---|---|
| Максимально быстрая и чистая первая итерация (3–5 дней), минимальный риск застрять на инфраструктуре | **Откладывает проверку самых опасных швов** (SQLite + ZstdSharp.Port под NativeAOT trimming, UTF-8 `span_pack`, `.awaui` source-gen) на следующий шаг |
| Ближе всего к исходной интуиции владельца («сначала совсем без SQLite»), но очищена от ловушек `csharpc` и ONNX | Может создать иллюзию гладкости до столкновения с мобильным NativeAOT + SQLite |

---

### Вариант 3 (Плагинно-ориентированный / микроядерный): «`Contracts` + `Host` + изолированные Feature-пакеты с Дня 1»

**Архитектура:** выделяется стабильный пакет `StudyBible.Contracts`, а каждая подсистема (Reader, Interlinear, Compare, Search, Semantic, Lexicon, Knowledge, Notes, Plans, Voice) проектируется как изолированный `IFeatureModule` с декларативным манифестом и событийной шиной, даже для встроенных фич.  
**Шаг 1:** проектирование `StudyBible.Contracts`, шины событий, хоста модулей + порт `Core` как первого пакета.

| Плюсы | Минусы и компромиссы |
|---|---|
| Принудительная максимальная декомпозиция; идеально, если над проектом работает несколько независимых команд | **Чрезмерная сложность** для 1 владельца + ИИ-агентов: +3–4 недели на инфраструктуру до первой главы |
| Очень чистый трамплин для внешней экосистемы расширений | Прямо противоречит правилу ADR 0020 («"Everything is a contribution" rejected — ловушка Eclipse») и ограничениям NativeAOT (нет динамической загрузки `.dll`) |
| — | Высокий риск спроектировать неправильные границы контрактов *до* того, как в руках будет живая читалка на AwAUI |

### Сводное сравнение вариантов

| Ось оценки | Вариант 1 (Модульный монолит + сквозной пилот) | Вариант 2 (Чистый Core-пилот) | Вариант 3 (Микроядро / Plugin-first) | Предложение «как есть» (`core+text+accent` + `csharpc`) |
|---|---|---|---|---|
| Проверка **реального** боевого конвейера | **Полная** (`.sbz` + Core + AwAUI + NativeAOT) | Частичная (без SQLite и UI) | Слабая на старте (много каркаса) | **Нет** (`csharpc` ≠ NativeAOT, нет SQLite/UI) |
| Срок первого шага | **1–1.5 нед.** | **3–5 дн.** | 3–4 нед. | 1–2 нед. (с риском увязнуть в P0-багах `csharpc`) |
| Количество выброшенного кода | **0%** | **0%** | 10–25% (переделка ранних контрактов) | **30–50%** (`csharpc`-скелет + `OnnxRuntime` + `shape.rs`) |
| Готовность к roadmap (v2, DSL-плагины, F1/F2, sync) | **Высокая** (порты + `ContributionRegistry`) | **Высокая** (та же архитектура) | Максимальная (ценой ранней сложности) | Не определена |
| Риск на Этапе 1 | **Низкий (контролируемый)** | Минимальный на Шаге 1, перенесён на Шаг 2 | Высокий (over-engineering) | **Высокий** |

**Сильнейшее решение — Вариант 1.** Если владелец хочет максимально быстрый первый коммит на 3–5 дней — допустим **Вариант 2 строго как подэтап 1a**, немедленно переходящий в smoke-срез Варианта 1 (подэтап 1b) до начала массового порта `StudyBible.Data` и экранов.

---

## 5. Как уложить перенос в принципы: критические проверки и карта рисков

### 5.1 Принцип 1: Эталонное качество текста везде на любом языке

| Риск / требование | Доказанная база | Что спроектировать / проверить в первую очередь |
|---|---|---|
| **NFD-деградация в `AwAUI.Text`** | `AWAUI-TEXT-GOLDEN-GATE-2026-12-18.md`: на NFC 100% бит-в-бит с `harfrust`; на NFD Ин 1:1 даёт 92 vs 70 глифов (−0.45% ширины) | Жёсткое правило на границе `StudyBible.Data` / `AwAuiTextShaper`: **NFC-нормализация** (`string.Normalize(NormalizationForm.FormC)`) входных текстовых прогонов при загрузке/импорте; тест на NFD→NFC паритет в CI |
| **Сдвиги UTF-8 (`span_pack`) ↔ UTF-16 (`string`)** | `crates/studybible-store/src/module.rs:598`, `frag.rs:14` | В `StudyBible.Data` декодировать срезы `(start, len)` строго по `ReadOnlySpan<byte>` UTF-8 `verses.text` до преобразования в `string`; в `Core` явно типизировать диапазоны (`Utf16Range`, `Utf8Range`); порт `frag`-тестов на иврите, греческом и русском с диакритикой |
| **Регрессии молодого шейпера при обновлениях AwAUI** | AwAUI 0.2.x, частые релизы, `bus factor = 1` | Golden-тесты `gen-1-1.txt` (никуд+теамим), `jhn-1-1.txt` (политонический), `ruth-ch1-layout.txt` (интерлинеар) — **обязательный гейт CI** при любом обновлении версии AwAUI; сохранять абстракцию `ITextShaper` (страховка под `HarfBuzzSharp`) |
| **Скрипты вне зоны `OpenTypeShaper` (Indic/Thai/Tibetan)** | `AWAUI-CODEBASE-MAP-2026-12-18.md`: `OpenTypeShaper.cs:23` не маршрутизирует Indic/USE | Зафиксировать как известное ограничение; если появятся модули на деванагари/тайском — сменный `ITextShaper` закроет это без переделки `Core`/`App` |
| **Выделение текста + кастомный тулбар + конфликт со свайпом** | `AWAUI-SCREENS-AUDIT-2026-12-18.md` ч. 2: `TextSelection` умеет только `Ctrl+C`; `DragSession` идёт мимо `GestureArena` | Спроектировать `SelectionController` в `App` + кастомный попап-тулбар («Выделить / Заметка / Закладка / Теги») поверх `SelectionVersion`/`TryGetSelectionRange`; ранний прогон на телефоне PKJ110 на конфликт `PanGestureRecognizer` ↔ `TextSelection.DragSession` |

### 5.2 Принцип 2: Безупречная скорость (≤ 50 мс глава, ≤ 200 мс поиск, ≤ 1 с старт, ≤ 150 МБ RAM)

| Риск / требование | Доказанная база | Что спроектировать / проверить в первую очередь |
|---|---|---|
| **Утечка видимой памяти через `PRAGMA mmap_size` на Android** | `DOTNET-MEMORY-GATE-2026-12-18.md`: `mmap=256MiB` ухудшает PSS на **+5.1–5.9 МБ** без пользы (`lmkd` бьёт по PSS) | В `StudyBible.Data`: на Android жёстко **`PRAGMA mmap_size = 0`**, `PRAGMA cache_size = -2000` (2 МБ), LRU в managed-куче максимум 1–3 материализованные главы |
| **Падение нативного `ZstdSharp` на Android и пик распаковки (+25 МБ)** | `DOTNET-MEMORY-GATE-2026-12-18.md`: нативный `ZstdSharp 0.7.2` даёт `DllNotFoundException`; пик +25 МБ на распаковке | Использовать только **`ZstdSharp.Port`** (чистый managed), потоковую распаковку в дисковый кэш (ADR 0039) через `ArrayPool<byte>` малыми чанками; проверить пик PSS под **NativeAOT** (где нет Mono-невозврата памяти) |
| **Интерлинеар на длинной главе > 50 мс** | `DOTNET-MIGRATION-ASSESSMENT-2026-12-17.md` §5: 337 слов без виртуализации = 55.7 мс; на Web дерево элементов даёт 11 fps (`34b92df6`) | **Виртуализация интерлинеара по стихам с Дня 1** (`ItemsRepeater`/`Virtualizer`); единая модель плоских строк (flat rows + `DrawingSurface`) как опция для длинных глав (`Пс 119`) и база для Web (Этап 5); на старте Этапа 2 — A/B-замер `DrawingSurface` glyph-cache на PKJ110 |
| **Тормоза от перевёрстки при TTS-подсветке и выделении стиха** | Проблема Flutter (ADR 0030) | Использовать инкрементальные пути `AwAUI.Text` (`Recolor`/`Restyle` без перелayout'а) и `PaintVersion` на `DrawingSurface` |
| **Тихий отказ рефлексии под NativeAOT** | `AWAUI-AOT-EMPIRICAL-2026-12-18.md`: `AwAUI.Mvvm` и `DataGrid` молча выдают `null`/0 колонок | `<WarningsAsErrors>` на `IL2xxx`/`IL3xxx`, запрет строкового `AwAUI.Mvvm`, source-gen `System.Text.Json`, compile-time/ручной DI, AOT smoke-прогон в CI |
| **Незрелость `net11` NativeAOT на iOS и ARM32** | `IOS-NATIVEAOT-PROBE-2026-12-18.md` (штатный `publish` сломан, работает `build`; `AwAUI.iOS` ещё не прогнан); `ARM32-RUNTIMES-2026-12-17.md` (`android-arm` NativeAOT — `experimental`) | Зафиксировать обходной скрипт сборки iOS до `net12`; прогнать минимальный `AwAUI.iOS` на симуляторе (Devin macOS) до массового переноса экранов; для `armeabi-v7a` проверить живой запуск (или иметь осознанную политику по arm32) |

### 5.3 Принцип 3: Полная кастомизируемость и задел на будущий roadmap

| Направление | Что заложить уже на Этапе 1 |
|---|---|
| **Workspace → Pane → Layer (ADR 0014, 0019)** | `WorkspaceConfig`, `PaneConfig`, `LayerConfig`, `ReaderWorkspace` (стек 250 позиций), `UserDataBus` живут в `StudyBible.App` на чистом C# (0 ссылок на AwAUI), сериализуются через source-gen JSON и сохраняются за `IWorkspaceStore` |
| **Система дополнений (ADR 0009, 0020)** | `IContributionRegistry` с неизменными `typeId` и soft-skip неизвестных; `ChapterDataPipeline` реально собирает `needsData` активных слоёв в 1 батч; внешние плагины проектируются под **NativeAOT-совместимую лестницу `data` (`.sbz`) + `ui` (декларативный JSON-DSL)**, без `AssemblyLoadContext` |
| **Формат модулей v2 и внебиблейские тексты (ADR 0018)** | `IModuleReader` работает через каталог разделов модуля (не привязан к 66 книгам и не светит `SqliteConnection` наружу); `StudyBible.Data` — сменная реализация v1 |
| **Тематический поиск F1 + Древо знаний F2 (ADR 0024, 0026, 0044)** | Отдельные порты `ITopicSearchEngine` (перекрывает и `semantic-vec`, и будущий vector-free `topic-idx` / `harrier-270m`), `IKnowledgeStore` (`knowledge.sb`, сущности, связи, хронология) и `IOrigIndex` (`step-orig-idx`) — никакого `@lex:`/`@entity:` мультиплексирования |
| **Синхронизация через папку (ADR 0040)** | `IUserDataStore` сохраняет совместимость с `userdata.db` v4 (`rev`, `device`, `tombstones`), а мутации проходят через единый слой команд, к которому позже без переписывания подключается журнал immutable event-batch'ей |
| **Аудио и будущая нейро-акцентуация** | Интерфейсы `ISpeechEngine` и `IAccentor` в `Core`; в v1 `DictAccentor` (ё + лексикон + `PronounceDict`), позже подключается ONNX-адаптер; модель главы допускает опциональные таймкод-метки |

### 5.4 Опорный принцип (заменяемость UI) и внешние ограничения

1. **Изоляция от AwAUI (`bus factor = 1`):**
   - Механический архитектурный тест в `StudyBible.Tests`: `Core`, `Data`, `App` не ссылаются на `AwAUI.*`. При форс-мажоре (заморозка AwAUI) переписывается только `StudyBible.UI.AwAUI` (~25–30% кодовой базы, например на Avalonia UI).
   - Держать зафиксированную версию AwAUI + локальный patch-queue (включая 13-строчный патч TalkBack из `AWAUI-A11Y-2026-12-16.md`) и обязательное правило для ИИ-агентов читать `/home/ged300/oss-lab/awaui-tools/docs-packs/rules.txt` (anti-hallucination спецификация AwAUI).
2. **Внешний стратегический риск — официальный F-Droid (`FDROID-DOTNET-2026-12-17.md`, `FDROID-DOTNET-WORKAROUNDS-2026-12-17.md`):**
   - Пронести классический `.NET for Android` в официальный `f-droid.org` сейчас политически невозможно (нет .NET workload в source-build, NuGet не в списке доверенных источников, 0 .NET-приложений в каталоге).
   - Благодаря воспроизводимой сборке и единому ключу подписи разработчика (`AllowedAPKSigningKeys: 34be45e3…360494`), обновление существующих пользователей `dev.studybible` через альтернативный F-Droid-репозиторий / IzzyOnDroid / GitHub Releases технически не ломает данные и апгрейды — но этот канал дистрибуции нужно зафиксировать в продуктовом решении отдельно, чтобы не заблокировать релиз Этапа 4.

---

## 6. Чек-лист готовности к старту Этапа 1

Если принимается **Вариант 1**, старт Этапа 1 сводится к 5 проверяемым артефактам:

1. `dotnet/StudyBible.sln` с 4 библиотеками (`Core`, `Data`, `App`, `UI.AwAUI`), `PublishAot=true`, `IL2xxx`/`IL3xxx` как ошибки и зелёным тестом границ зависимостей.
2. `StudyBible.Core` (включая `DictAccentor`) + 100% зелёные оракулы `vrs_golden.json`, `references.tsv`, `versification.tsv`, `text.rs`, `refs`, `search_norm`, `plans`.
3. `TierComposer` за `ITextShaper` + `AwAuiTextShaper` (NFC) + 100% зелёные `gen-1-1.txt`, `jhn-1-1.txt`, `ruth-ch1-layout.txt`.
4. Smoke-срез `StudyBible.Data`: открытие `russyn.sbz` (`ZstdSharp.Port`, `mmap_size=0`), декодинг 1 главы + `span_pack` (UTF-8 → UTF-16), 1 FTS5-запрос — под `linux-x64` и `android-arm64` NativeAOT с 0 предупреждений триммера.
5. `AwAUI.Headless` PNG-рендер Быт 1:1 и Руфь 1 (подтверждение рабочего конвейера до пикселя).
