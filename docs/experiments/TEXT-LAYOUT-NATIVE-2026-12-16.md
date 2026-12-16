# Готовые решения вёрстки текста в мире C/C++/C# — инженерный разбор

Дата: 2026-12-16. Ветка: `dev`.
Продолжение [POLYGLOT-STACKS-2026-12-16.md](POLYGLOT-STACKS-2026-12-16.md): там — обзор
классического C-стека (Часть 2), здесь — каждый кандидат доведён до уровня
«можно брать и интегрировать» или «нет, и вот почему». Рамка — принцип №1
[ADR 0021](../adr/0021-gpui-ui-track.md): паритет шейпинга на всех платформах.

Файл TEXT-LAYOUT-LANDSCAPE-2026-12-15.md в ветке `dev` отсутствует (принадлежит ветке
mito/parley-vs-cosmic-text); документ написан в основном чекауте без него.

## Метод выверки

Три класса утверждений, как в POLYGLOT-STACKS: **факт** (официальная документация или
репозиторий), **заявление поставщика**, **оценка** (экстраполяция на StudyBible).
Первоисточники: harfbuzz.github.io, freetype.org, unicode-org.github.io/icu,
github.com/HOST-Oman/libraqm, skia.googlesource.com, crates.io, docs Microsoft/Avalonia.

## Требования, напоминание

1. Вёрстка плоского текста с переносами строк.
2. Смешанный BiDi: иврит с никудом, греческий с диакритикой, русский.
3. Font fallback под контролем.
4. Пословные якоря наружу: от позиции глифа обратно к слову источника
   (подстрочник, выделение, поиск).
5. Android NDK.
6. Одинаковый шейпинг на всех платформах — принцип №1 ADR 0021.

---

## 1. HarfBuzz + FriBidi + FreeType + ICU напрямую

### Что дают именно вызовы

**Cluster mapping — факт:** `hb_shape(font, buffer, features, num_features)` возвращает
буфер, где каждый `hb_glyph_info_t` несёт:
- `codepoint` — индекс глифа в шрифте;
- `cluster` — индекс **начального символа входной строки** (байтовый/кодпоинтовый оффсет,
  который клиент сам назначил через `hb_buffer_add_*`).

Позиционирование — `hb_glyph_position_t`: `x_advance`, `y_advance`, `x_offset`, `y_offset`.
Это ровно то, что нужно для якорей: проходя глифы в визуальном порядке, по `cluster` всегда
можно вернуться к оффсету в исходном тексте, а от оффсета — к слову модели. Поведение
кластеров управляется `hb_buffer_set_cluster_level()`:
`HB_BUFFER_CLUSTER_LEVEL_MONOTONE_GRAPHEMES` (default с 8.x), `MONOTONE_CHARACTERS`,
`CHARACTERS`, `GRAPHEMES`. Для никуда важен monotone-уровень: consonant + combining marks
остаются в одном кластере, и индексы кластеров монотонны внутри рана — выделение диапазона
тривиально.

**BiDi — факт:** FriBidi API — `fribidi_get_par_embedding_levels_ex()` плюс
`fribidi_reorder_line()`. Современная альтернатива — `hb_buffer_guess_segment_properties()`
+ SheenBidi/Unicode/ICU UBA. HarfBuzz сам UBA не выполняет: клиент обязан разбить текст на
BiDi-раны и подать каждый ран в `hb_shape` с правильным direction (`HB_DIRECTION_RTL` для
иврита). Визуальный порядок после shaping строится клиентом по embedding levels.

**Переносы строк — факт:** ICU `ubrk_open(UBRK_LINE, locale, ...)` — `BreakIterator` даёт
break opportunities по UAX #14. Но сам алгоритм набора строк ICU не предоставляет: ни
greedy, ни Knuth-Plass. Android делает это в Minikin (`LineBreaker` — собственная
реализация UAX #14 + greedy с оптимизацией), Chrome — в Blink, Qt — в QTextEngine. ICU —
это только «где можно рвать», не «как набрать строку».

**Font fallback — факт:** ни HarfBuzz, ни ICU, ни FreeType fallback не делают. Это всегда
код клиента: проход по кластерам, проверка `.notdef` (gid 0), выбор следующего шрифта из
упорядоченного списка, повторный shaping рана или подрана. Именно здесь Android Minikin,
Blink и Qt несут основную сложность: fallback должен учитывать script, вариации (VS15/VS16
emoji), локаль и сохранять кластерную целостность. Зато fallback, написанный нами, — это
fallback **под полным контролем**, что и требует задача.

### Кто так делает в проде

- **Android Minikin** — ровно эта архитектура: HarfBuzz + собственный UBA + собственный
  LineBreaker + собственный FontCollection (fallback). Код открыт в AOSP.
- **Chrome/Blink** — HarfBuzz + свой LineBreaker + свой font fallback.
- **Firefox** — gfxHarfBuzzShaper + gfxFontconfig/свой fallback.
- **GTK-стек** — то же самое через Pango.
- Вывод: никто в проде не использует «сырой» HarfBuzz без 2–4 тысяч строк клея вокруг.

### Объём работы — честная оценка

Слои, которые нужно написать, чтобы получить studybible-text уровня cosmic-text:

| Слой | Строк Rust-клея (оценка) | Сложность |
|---|---:|---|
| FFI-слой: bindgen, сборка 3–4 C-библиотек под 4 ABI Android + desktop, safe-обёртки | 800–1500 | средняя, но кропотливая |
| Script itemization + BiDi-раны (itemize по script/направлению) | 300–500 | средняя |
| Font fallback с кластерной целостностью и кэшем | 500–1000 | высокая, тонкие баги |
| Line breaking: ICU-итератор → greedy/Knuth-Plass набор, justify, запреты | 500–1000 | высокая |
| Модель якорей: glyph→cluster→слово, hit-testing, выделение | 400–800 | средняя (у нас уже есть в studybible-text) |
| Кэши shaping, lifetime-мосты C↔Rust, потокобезопасность | 300–600 | высокая |
| **Итого** | **2800–5400 строк** + сборка | **6–10 недель** одного инженера |

Это в точности объём Minikin-подобного мини-движка. «500 строк клея» — миф: 500 строк
хватает на «зашейпить одну строку одним шрифтом», не на вёрстку.

### Иврит с никудом

**Факт:** иврит — родная стихия HarfBuzz: OpenType-таблицы hebr, mark/mkmk позиционирование
ниqqud через GPOS, кластеризация consonant+marks отработана на десятилетиях Mozilla/GTK/
Chrome. harfrust — форк порта того же кода, поэтому паритет шейпинга между C-стеком и
Rust-стеком высокий по построению (что и подтвердил эксперимент ADR 0021: 0.5% расхождения
и 0.00% в studybible-text на нашем корпусе).

**Лицензии:** HarfBuzz — MIT-подобная (Old MIT), FriBidi — LGPL-2.1+, FreeType — FTL/BSD,
ICU — Unicode license (permissive). LGPL FriBidi — первый подводный камень: статическая
линковка в closed-source требует либо dynamic linking, либо замены на SheenBidi (MIT/Apache).

**Вердикт по разделу:** технически всё есть, ничего не нужно изобретать. Но «готового
решения» нет — есть эталонные кирпичи, из которых движок ещё предстоит построить, и объём
этой постройки сравним с тем, что уже написано в studybible-text. Покупаем эталонный
шейпинг, платим: unsafe-границы, сборка NDK×4 ABI, две системы сборки, ручной fallback
и line breaking. Обосновано как **эталон для golden-тестов и возможный второй backend**,
не как замена.

---

## 2. skparagraph (Skia text module)

### Что это

**Факт:** `modules/skparagraph` в google/skia — полный paragraph-движок: текстовые стили,
BiDi (встроенный ICU), переносы строк (greedy + maxLines + ellipsis), placeholders,
font fallback через `SkFontMgr`, и ключевое для нас API:

```cpp
virtual std::vector<TextBox> getRectsForRange(unsigned start, unsigned end,
    RectHeightStyle, RectWidthStyle) = 0;
virtual PositionWithAffinity getGlyphPositionAtCoordinate(SkScalar dx, SkScalar dy) = 0;
virtual TextRange getWordBoundary(unsigned offset) = 0;
```

`TextBox` несёт `rect` + `direction` — то есть пословные якоря (слова в текстовых индексах
→ визуальные прямоугольники) доступны из коробки. Это единственный кандидат в обзоре,
где требование №4 выполнено **уже**.

### Кто использует в проде

**Факт:** Flutter (весь текст фреймворка), Chrome (частично), CanvasKit. Через Flutter —
весь продакшен-иврит/арабский/индийский текст миллионов приложений, включая наш текущий
билд StudyBible.

### Отделяемость, вес, ICU

**Факт:** skparagraph не поставляется отдельно; собирается только как модуль Skia через
GN. Зависимости: icu (libicuuc + icu data), HarfBuzz, FreeType (в не-default конфигурациях
можно отключать). Полная Skia .so — порядка 6–10 МБ на ABI в зависимости от обрезки;
обрезка «только skparagraph» возможна (skia_use_* gn-флаги), но никем не поддерживается
как официальный сценарий — придётся вести форк build-конфигурации.
**Оценка:** даже обрезанный вариант с ICU data — 3–5 МБ на ABI, то есть +12–20 МБ в
multi-ABI APK против ~1–2 МБ cosmic-text+swash-стека. На 4 ABI это реальная цена.

### Интеграция в Rust

**Факт:** готовых поддерживаемых биндингов нет. Есть crate `skia-safe` (Rust-обёртка над
Skia C++ API, используется в некоторых проектах), но skparagraph в нём покрыт нестабильно
и сборка тянет полную Skia через skia-bindings с prebuilt или из исходников (сборка Skia
из исходников — 20–40 минут на машине, GN+ninja+depot_tools). Через cxx возможна узкая
обёртка: `ParagraphBuilder → build → layout → getRectsForRange` — это порядка 15–20
вызовов, технически несложно. Но: C++ API Skia не стабилен по ABI, версии нужно пиннить,
обновления болезненны.

### Иврит, BiDi, fallback

Flutter-продакшен доказывает: всё работает. Fallback в skparagraph управляем через
кастомный `SkFontMgr`/`TypefaceFontProvider` — контроль есть, но гранулярность ниже, чем
при собственном fallback (порядок определяется fontmgr, вмешаться в per-cluster решения
сложнее).

### Переоценка прошлого отказа «по весу»

**Честный разбор:** прошлый отказ по весу выдерживает критику частично. Если допустить
полное переписывание и принять C++-багаж, skparagraph — действительно готовое решение
всех шести требований из коробки, включая якоря. Но вес — не только мегабайты:
1. сборка Skia из исходников или доверие prebuilt — тяжёлая инфраструктура в Rust-проекте;
2. обновления Skia = пересборка мира;
3. gn/ninja/depot_tools ломают единый cargo-мир, который был главным аргументом Rust-стека;
4. **критично:** мы уже рисуем текст в Flutter — значит паритет «Skia vs Skia» уже есть
   бесплатно; покупая skparagraph внутри Rust, мы платим вес ради повторения того, что
   у нас уже работает через Flutter engine.

**Вердикт:** готовое решение — да; для StudyBible — нет. Если когда-либо случится уход с
Flutter на собственный рендер, skparagraph становится кандидатом №1 на C++-ветке, но как
замена cosmic-text внутри Rust-ядра — покупка того, что уже имеем, за вес, которого нет.

---

## 3. Qt QTextLayout

**Факт:** полный стек (BiDi, shaping через HarfBuzz, переносы, fallback, rich text)
не отделяем от Qt: QTextLayout зависит от QtGui/QFontEngine, которые зависят от всего
QtCore. Путь «взять только текстовый движок Qt» не существует. Если случится путь Qt
целиком (см. POLYGLOT-STACKS, Qt Bridge for Rust) — там всё есть из коробки, включая
зрелый иврит. Как кандидат на «движок вёрстки для Rust» — неприменим, точка.

---

## 4. Мир C#: HarfBuzzSharp, RichTextKit, Typography

### HarfBuzzSharp

**Факт:** managed-биндинги к нативному libharfbuzz от mono (SkiaSharp-команда). Зрелые,
покрывают shaping целиком, включая `GlyphInfo.Cluster` — тот же cluster contract.
Но это только shaping: BiDi, переносы, fallback — по-прежнему на клиенте. И это C#-мир:
для StudyBible означает либо переход на .NET-стек целиком, либо двойную границу
Rust↔native↔managed, что POLYGLOT-STACKS уже отверг как неоправданное.

### RichTextKit (Topten.RichTextKit)

**Факт:** полный текстовый движок поверх SkiaSharp + HarfBuzzSharp: BiDi, переносы,
fallback, hit-testing, выделение, rich text spans. MIT. Используется в проде
(Topten-софт, часть игровых/десктопных проектов).
**Оценка:** архитектурно это ровно «skparagraph для C#-мира». Проблемы для нас:
1. отделяемость от SkiaSharp низкая — рендер-зависимость сквозная;
2. иврит с никудом не является проверенным кейсом автора — тесты проекта акцентированы
   на латиницу/арабику/CJK; никуд — экзотика, требующая собственного QA;
3. интеграция в Rust означает NativeAOT .NET внутри Rust-приложения — двойной runtime,
   который уже отвергнут.
**Вердикт:** если когда-либо случится Avalonia/C#-shell — RichTextKit первый кандидат
внутри того мира. Как замена cosmic-text — нет.

### Typography

**Факт:** чисто-C# OpenType-парсер/шейпер (layout typography). Активность низкая,
покрытие сложных скриптов неполное, зрелости прода уровня HarfBuzz нет. Не кандидат.

### Общий вывод по C#

C#-мир предлагает решения, хорошие **внутри C#-приложения**. Для Rust-ядра StudyBible
любой из них требует внедрения managed runtime — то есть решает задачу вёрстки ценой
смены архитектуры всего приложения. Не вариант.

---

## 5. Платформенные движки (Core Text, DirectWrite)

Уже отвергнуты по принципу №1 ADR 0021: каждый платформенный движок шейпит по-своему,
паритет недостижим по построению. Одной строкой: нет.

---

## 6. Экзотика, проверенная серьёзно

### libraqm (HOST-Oman) — главная находка-ловушка обзора

**Факт:** маленькая C-библиотека (MIT, ~190 КБ пакет, meson-сборка), зависит от
FreeType + HarfBuzz + FriBidi (или SheenBidi). Инкапсулирует: script itemization,
BiDi через FriBidi, shaping через HarfBuzz. API уровня «дать текст+шрифт — получить
глифы»:

```c
rq = raqm_create();
raqm_set_text(rq, text, len);
raqm_set_freetype_face(rq, face);
raqm_layout(rq);
raqm_get_glyphs(rq, &count);  // массив raqm_glyph_t: index, x/y advance/offset, cluster
```

`raqm_glyph_t.cluster` — тот же контракт оффсетов в исходный текст. Используется в проде:
GIMP, Pillow (python), ImageMagick, SuperTux. Проверена индустрией на арабском/индийских
скриптах; иврит через HarfBuzz+FriBidi наследуется корректно.

**Но — ключевое ограничение, факт:** raqm раскладывает текст **в одну строку**. Переносов
строк нет и не планируется: авторы прямо позиционируют её как «однострочный layout»,
многострочность — забота клиента (Pillow так и делает: рвёт сам). Нет переносов — нет
требования №1 из коробки. Font fallback — ограниченный: `raqm_set_freetype_face_range`
позволяет назначать разные шрифты на диапазоны, но автоматического fallback по покрытию
символов нет — клиент обязан сам знать, какой шрифт куда назначить, то есть задача №3
тоже остаётся нашей.

**Честная оценка:** raqm — это ~60% нужного: itemization+BiDi+shaping+cluster mapping
за ~200 КБ C-кода и ноль строк нашего клея. Оставшиеся 40% — переносы строк, fallback,
кэши, модель якорей, — те же самые 1500–2500 строк, что и в пути 1. При этом raqm активно
поддерживается (релизы 2024–2025), мал и читаем — она годится как **учебный эталон того,
как склеивать стек**, и как возможный быстрый backend для прототипов. Но как замена
cosmic-text она не убирает главную работу, а добавляет C-зависимости.

### Pango

**Факт:** полный движок абзацного уровня: BiDi, переносы, fallback, cluster mapping
(`pango_shape` + log_attrs), весь GNOME на нём. Зрелость эталонная, иврит — родной кейс.
**Блокеры:** glib-зависимость (GObject-модель памяти, тянет половину GNOME-стека),
LGPL, на Android NDK собираемо, но никем не поддерживается как сценарий; вес стека
glib+harfbuzz+fribidi+fontconfig+pango — несколько МБ на ABI. C-API через bindgen
осложнён GObject-системой типов. **Оценка:** объём клея меньше, чем в пути 1 (Pango уже
полный), но цена — glib-вселенная внутри Rust-приложения: два конкурирующих мира
ownership. Отвергнуто не по качеству, а по impedance mismatch.

### m17n

**Факт:** emacs-ориентированная multilingualization-библиотека, зрелая в своей нише,
но застрявшая в C89-эре API, нишевое сообщество, Android-сборка никем не проторена.
Не кандидат.

### rustybuzz/harfrust-экосистема (для сравнения)

**Факт:** harfrust — форк rustybuzz (порт HarfBuzz на safe Rust), активно развивается
командой linebender/YesLogic, уже используется в cosmic-text и parley. По построению —
тот же алгоритм, что и C-HarfBuzz, отсюда измеренный паритет 0.5%/0.00%. То есть
«эталонный шейпинг C-стека» в Rust-мире уже есть — он называется harfrust, и мы им уже
пользуемся.

---

## Сводная матрица

| Кандидат | Зрелость | Никуд | Cluster map | Переносы | BiDi | Fallback | Вес/ABI | Android NDK | Лицензия | Объём интеграции | В проде |
|---|---|---|---|---|---|---|---|---|---|---|---|
| HB+FriBidi+FT+ICU | Эталон | Родной | Да, вручную | Вручную (ICU даёт breaks) | Вручную | Вручную | 1–4 МБ | Хорошо, но CMake×4 ABI | MIT/LGPL/FTL | 2800–5400 строк, 6–10 нед | Весь мир |
| skparagraph | Эталон прода | Да (Flutter) | `getRectsForRange` из коробки | Да | Да | Да, через FontMgr | 3–10 МБ + ICU | Тяжело (gn/ninja) | BSD-3 | Готовое, но инфраструктурно дорого | Flutter, Chrome |
| Qt | Эталон | Да | Есть внутри | Да | Да | Да | Неотделим | Qt-путь | LGPL/commercial | Только весь Qt | Весь Qt-мир |
| RichTextKit (C#) | Средняя+ | Не проверен | Да | Да | Да | Да | .NET runtime | NativeAOT experimental | MIT | Смена архитектуры | Нишевой прод |
| HarfBuzzSharp | Зрелые биндинги | Наследует HB | Да | Нет | Нет | Нет | + нативный HB | Через .NET | MIT | Только shaping | SkiaSharp-миp |
| Pango | Эталон | Родной | Да | Да | Да | Да | Несколько МБ + glib | Непроторено | LGPL | glib impedance | Весь GNOME |
| libraqm | Средняя, активна | Наследует HB | Да | **Нет** | Да | **Нет (ручные range)** | ~200 КБ | Просто (meson, C99) | MIT | 1500–2500 строк поверх | GIMP, Pillow, ImageMagick |
| cosmic-text (статус-кво) | Молодая, но на нашем корпусе проверена | Проверен golden-корпусом | Да (наш код) | Да | Да | Да (под контролем) | ~1–2 МБ Rust | Уже работает | MIT | Уже оплачена | COSMIC DE + наш билд |

## Что покупаем и что платим переходом на C-стек

**Покупаем:**
1. Эталонный шейпинг HarfBuzz напрямую (но harfrust — тот же алгоритм, паритет измерен:
   0.00% на корпусе studybible-text, 0.5% в эксперименте ADR 0021 — выгода близка к нулю).
2. Десятилетия выверенного кода (но это качество шейпера, не layout-движка — его всё равно
   писать нам).
3. У skparagraph — готовый `getRectsForRange` (но ценой C++-инфраструктуры и веса).

**Платим:**
1. Unsafe FFI-границы в самом горячем коде приложения — lifetime буферов, потоки, panics.
2. Две системы сборки: cargo + meson/CMake/gn × 4 ABI Android × NDK-версии. Единый
   cargo-мир — главное архитектурное преимущество текущего стека — разрушается.
3. Размер APK растёт (ICU data, или Skia, или glib).
4. Обновления зависимостей становятся C-менеджментом, а не `cargo update`.
5. Модель якорей, переносы и fallback — всё равно наш код; переписывание уже написанного
   и проверенного studybible-text с нулевым выигрышем в функциональности.

**Главный честный пункт:** единственный сценарий, где C-стек оправдан, — если потребуется
второй независимый backend для верификации паритета (golden-тесты против reference) или
если harfrust обнаружит дефект, неисправимый в разумные сроки. Тогда путь 1 (HB+FriBidi+ICU
напрямую, без raqm — потому что raqm всё равно не даёт переносов) — правильный запасной
вариант, а libraqm — лучший образец для его реализации.

## Финальный вердикт

1. **Готового решения, которое заменяет cosmic-text при меньшей цене, не существует.**
   Полные решения (skparagraph, Pango, Qt) тянут вес и инфраструктуру, превышающие выгоду;
   лёгкие решения (raqm, HarfBuzz напрямую) не закрывают переносы и fallback — ту самую
   работу, которая в studybible-text уже сделана и проверена.
2. **skparagraph — единственное настоящее «готовое из коробки»,** включая якоря; но покупая
   его, мы платим C++-багаж за повторение того, что Flutter уже даёт бесплатно, а в
   Rust-ядре получаем две параллельные вселенные вёрстки.
3. **libraqm — находка обзора:** доказывает, что 200 КБ хорошего C склеивают
   itemization+BiDi+shaping+clusters. Она же доказывает обратное: переносы и fallback —
   половина движка, и их никто не подарит. Рекомендуется как reference-чтение и возможный
   backend для прототипов, не как цель.
4. **Стратегическая рекомендация:** остаёмся на cosmic-text/harfrust; C-стек использовать
   в роли эталона: собрать один раз harness HB+FriBidi+ICU (3–5 дней, это дёшево именно
   как тест-инфраструктура, а не как продуктовый backend) и гонять golden-корпус иврита с
   никудом против studybible-text на каждом обновлении harfrust. Это покупает главное
   преимущество C-стека — его эталонность — за 3% его цены.

## Источники

- HarfBuzz manual, clusters: https://harfbuzz.github.io/clusters.html , https://harfbuzz.github.io/
- FriBidi API: https://github.com/fribidi/fribidi
- FreeType docs: https://freetype.org/freetype2/docs/
- ICU BreakIterator/ubrk: https://unicode-org.github.io/icu/userguide/boundaryanalysis/
- Android Minikin: https://android.googlesource.com/platform/frameworks/minikin/
- skparagraph Paragraph.h: https://skia.googlesource.com/skia/+/refs/heads/main/modules/skparagraph/include/Paragraph.h
- libraqm: https://github.com/HOST-Oman/libraqm
- Pillow libraqm integration: https://pillow.readthedocs.io/en/stable/installation/building-from-source.html
- Pango: https://docs.gtk.org/Pango/
- HarfBuzzSharp: https://github.com/mono/SkiaSharp (HarfBuzzSharp)
- RichTextKit: https://github.com/toptensoftware/RichTextKit
- harfrust: https://crates.io/crates/harfrust
- SheenBidi: https://github.com/Tehreer/SheenBidi
