# Все аналоги cosmic-text в мире программирования

Дата: 2026-12-16. Ветка: `dev`. Исследование без кода.

Это третий документ серии. Первый — `TEXT-LAYOUT-LANDSCAPE-2026-12-15.md` (ветка
`mito/parley-vs-cosmic-text`, в `dev` отсутствует): Rust-экосистема (cosmic-text, parley,
filmcraft-text, kas-text, самосбор из микрокрейтов). Второй — `TEXT-LAYOUT-NATIVE-2026-12-16.md`:
C/C++/C# (HarfBuzz-стек, skparagraph, Qt, RichTextKit, Pango, libraqm). Здесь — всё остальное:
JVM, JS/TS, Go, Python, платформенные движки (Apple/Microsoft/Android), браузерные движки,
тулкиты и игровые движки. Задача — ответить на вопрос: **существует ли в мире готовая
замена cosmic-text как отдельной библиотеки полной вёрстки текста на любом языке?**

## Определения — критично для всего обзора

**Шейпер** — только shaping: ряд однородного текста → глифы с позициями. HarfBuzz, harfrust,
opentype.js, HarfBuzzSharp. Шейпер — кирпич, не движок. Что HarfBuzz не делает, зафиксировано
в его же мануале: нет itemization, нет BiDi, нет переносов строк, нет fallback
(https://harfbuzz.github.io/what-harfbuzz-doesnt-do.html).

**Полный движок вёрстки** — весь конвейер cosmic-text:
1. itemization (разбивка на раны по скрипту/направлению/шрифту);
2. BiDi (UAX #9);
3. shaping;
4. line breaking (UAX #14 + алгоритм набора строк);
5. font fallback;
6. hit-testing / cluster mapping (координаты ↔ оффсеты исходного текста, для выделения).

**Ось отделяемости**: отдельная библиотека (можно взять в свой проект) vs неотделимая часть
платформы (CoreText нельзя оторвать от Apple, Minikin — от AOSP). Обе записываем, но с пометкой.

**Тест-кейс**: иврит с никудом + корректные якоря выделения слов.

---

## 1. JVM / Kotlin

### ICU4J

Факт: ICU4J — это ингредиенты (BreakIterator, UBA через `Bidi`, нормализация), а его
собственный **ICU Layout Engine (com.ibm.icu.text.layout) давно deprecated и удалён из
актуальных релизов**. Разработчики ICU прямо рекомендовали переходить на HarfBuzz.
Шейпинга как сервиса в современном ICU4J нет. Это не полный движок, а кирпичи.
Источники: https://unicode-org.github.io/icu/userguide/icu4j/ , история удаления:
https://github.com/unicode-org/icu (ICU-20872 и связанные).

### java.awt.font.TextLayout + LineBreakMeasurer + java.text.Bidi

Факт: JDK несёт **полный встроенный конвейер вёрстки**: `java.awt.font.TextLayout`
(shaping через внутренний OpenType-движок JDK — исторический порт/родственник ICU layout),
`LineBreakMeasurer` (переносы по ширине), `java.text.Bidi` (UAX #9), hit-testing через
`TextHitInfo`, caret navigation, glyph→char mapping (`getCaretInfo`, `getBlackBoxBounds`).
Иврит с никудом: OpenType-шейпер JDK поддерживает complex scripts десятилетиями (Swing/Java2D).
Факт: это **часть платформы JDK, не библиотека** — оторвать нельзя, но для JVM-приложения
она «бесплатна». Проблема StudyBible: не в нашем стеке и перешейпинг платформо-зависим
(свой OpenType-движок ≠ HarfBuzz, паритет не гарантирован).
Источники: https://docs.oracle.com/en/java/javase/11/docs/api/java.desktop/java/awt/font/TextLayout.html ,
https://docs.oracle.com/en/java/javase/11/docs/api/java.desktop/java/awt/font/LineBreakMeasurer.html

### Android: Minikin + StaticLayout/Layout

Факт: Android-стек — эталонный полный движок: `StaticLayout`/`Layout.java` (BiDi, стили,
переносы) поверх Minikin (HarfBuzz shaping, собственный LineBreaker с UAX #14 + Knuth-Plass-
подобной оптимизацией, собственный FontCollection fallback). Hit-testing через
`Layout.getOffsetForHorizontal`, cluster mapping через `Paint.getTextRunCursor` и внутренние
структуры. Иврит — продакшен-кейс миллиардов устройств.
Факт: **Minikin не публикуется как библиотека** — это внутренность AOSP без стабильного ABI
(android.googlesource.com/platform/frameworks/minikin). Отдельный кандидат не образует.
Источники: https://android.googlesource.com/platform/frameworks/minikin/ ,
разбор: https://raphlinus.github.io/text/2020/10/26/text-layout.html

### Jetpack Compose TextLayout

Факт: Compose UI Text — обёртка над тем же Android-стеком (StaticLayout/Minikin на Android).
Compose Multiplatform на десктопе использует Skia/skparagraph. Отдельной библиотеки нет —
это часть фреймворка.
Источник: https://developer.android.com/develop/ui/compose/text

### Самостоятельные JVM-библиотеки

Проверено: **не существует**. Единственная значимая попытка — harfbuzz-биндинги
(io.github.humbleui или jextract-связки), но это только шейпер. Исторический IBM ICU layout
мёртв. Java-мир весь полагается на платформу (AWT/Android).

Вердикт по JVM: полный движок есть **только внутри платформ** (JDK TextLayout, Android).
Отдельной библиотеки уровня cosmic-text в JVM-мире нет.

---

## 2. JavaScript / TypeScript

### Шейперы (не движки, но фиксируем)

- **harfbuzzjs** — WASM-сборка HarfBuzz. Только шейпинг.
- **opentype.js** — шейпер с ограниченной поддержкой complex scripts (иврит базово,
  но GPOS-качество для никуда непроверяемо хуже HarfBuzz; оценка по бенчмаркам ниже).
- **text-shaper** (npm) — свежий чисто-JS шейпер с полным GSUB/GPOS, USE, AAT,
  встроенным UAX #9. Заявлено: иврит в 1.6× быстрее harfbuzzjs. Факт: это шейпер + BiDi,
  но **без line breaking, без fallback, без hit-testing API полного движка**.
  Источник: https://www.npmjs.com/package/text-shaper
- **bidi-js** (lojjic) — только UBA. **foliojs/linebreak** — только UAX #14.

### dropflow (chearon) — главная находка JS-мира

Факт: **CSS layout-движок на чистом JS/TS**, включающий полный текстовый конвейер:
itemization (UTF-16 оффсеты, script/emoji-сегментация), BiDi через SheenBidi,
shaping через HarfBuzz (WASM), line breaking через модифицированный foliojs/linebreak,
font fallback (все зарегистрированные FontFace участвуют в fallback),
hit-testing и координаты выделения. Активно развивается (1368 звёзд, релизы 2024–2026).
Источники: https://github.com/chearon/dropflow

Честные оговорки для нашего кейса: (а) это CSS-движок — текст нельзя оторвать от box layout
без вилки, хотя слои разделены внутри (text-itemize.ts, layout-text.ts — переиспользуемые
модули по заявлению автора); (б) иврит с никудом — сквозной кейс HarfBuzz, но
авторские тесты сосредоточены на CSS-функциональности, а не на пословных якорях;
(в) JS/TS — не наш стек, использовать пришлось бы через WASM/мост, что разрушает
единый cargo-мир не меньше, чем C-стек. Тем не менее: **dropflow — единственный
обнаруженный в мире JS проект, где полный конвейер собран в одну библиотеку**
(не считая браузеров). Это прямой ответ на вопрос «есть ли аналоги в JS»: да, один.

### Vivliostyle / типографские JS-движки

Факт: Vivliostyle.js — CSS+HTML вёрстка для книг, но текстовый конвейер опирается
на **браузерный** shaping (она не несёт свой шейпер: рендерит через DOM/Chromium).
Для внебраузерного использования собирают rustybuzz→WASM (проект «print-ready publication
library», dev.to) — то есть самосбор. Отдельным готовым движком не является.

### Браузерные движки как эталон

Факт: полный конвейер живёт внутри каждого браузера, и он эталонного качества:
- **Chromium/Blink**: `third_party/blink/renderer/platform/text/` + `fonts/` —
  itemization (TextRunSplitter), UBA, shaping через HarfBuzz на всех платформах,
  LineBreaker, font fallback с shaper-driven fallback. Иврит с никудом — эталон.
  Источник: https://behdad.org/doc/text2024 (Blink использует HarfBuzz везде).
  Оторвать: теоретически C++, практически — десятки тысяч строк с зависимостями на всю
  Blink-платформу (wtf-строки, memory model). Нереалистично.
- **Gecko (Firefox)**: `gfx/thebes` — gfxHarfBuzzShaper + gfxFontGroup (fallback) +
  nsBidi + line breaking; неотделимо от Gecko по тем же причинам.
- **WebKit**: платформенные шейперы на Apple-OS (CoreText) + HarfBuzz на прочих;
  та же неотделимость.

Все три — полные движки, все три — не библиотеки. Это важнейший честный факт обзора:
**лучшие в мире реализации полной вёрстки закопаны в браузерах и не выделены**.

---

## 3. Go

### go-text/typesetting — серьёзнейший кандидат всего обзора

Факт: `github.com/go-text/typesetting` — зрелый Go-порт текстового стека:
- `harfbuzz` — прямой порт HarfBuzz C/C++ (заявлено и проверяемо по коду);
- `shaping` — обёртка: itemization-входы, `SplitByFace` (fallback-разбивка по шрифтам
  через интерфейс Fontmap), `LineWrapper` — переносы строк с политиками LineBreakPolicy,
  обработка unsafe-to-break при перешейпинге;
- `segmenter` — Unicode-сегментация (UAX #14 line breaking, grapheme);
- BiDi — через `text.Direction` и связку с golang.org/x/text/unicode/bidi;
- Graphite-поддержка опционально.
Используется в проде: Gio (gioui.org) — главный GUI-тулкит Go — перешёл на typesetting;
PDF-библиотека unidoc форкнула её. Лицензия MIT/BSD-подобная. Активно поддерживается
(Benoit Kugler + сообщество, релизы 2024–2026).
Источники: https://pkg.go.dev/github.com/go-text/typesetting/shaping ,
https://github.com/go-text/typesetting , https://github.com/benoitkugler/textlayout
(merged into go-text/typesetting)

Проверка по шести пунктам конвейера: itemization — да (shaping.Input + segmenter);
BiDi — частично своей интеграцией (x/text/bidi внешний, но стандартный); shaping — да
(порт HarfBuzz, включая кластерный контракт monotone — иврит с никудом наследуется);
line breaking — да (LineWrapper); fallback — да (Fontmap/SplitByFace, контролируемый);
hit-testing — есть grapheme/caret-навигация в Output, но полноценный paragraph-hit-testing
уровня cosmic-text (координаты выделения по диапазону) — забота потребителя (Gio делает сам).

Вердикт: **go-text/typesetting — ближайший в мире аналог cosmic-text как отдельной
библиотеки, на любом языке.** Закрывает ~85–90% конвейера. Но: Go ≠ наш стек; встраивание
Go-рантайма в Rust-приложение — тот же двойной runtime, что и .NET. Как эталон архитектуры
и источник знаний — первоклассно. Как буквальная замена — нет.

### Прочее Go

golang.org/x/text — только кирпичи (bidi, cases, transforms), заявлено авторами как
«не layout». Самосбор в Go-мире = typesetting. Других кандидатов нет.

---

## 4. Python

Факт: в Python-мире полного движка вёрстки нет. Что есть:
- **Pillow** — использует libraqm (см. TEXT-LAYOUT-NATIVE): itemization+BiDi+shaping,
  но **без переносов и fallback** (Pillow разбивает строки сам).
- **uharfbuzz** — официальные Python-биндинги HarfBuzz. Только шейпер.
- **python-bidi** — только UBA.
- **Pango через PyGObject** — полный движок, но это тот же C-Pango с glib-вселенной
  (разобран в TEXT-LAYOUT-NATIVE), Python тут ничего не добавляет.
- **matplotlib/weasyprint** — потребители чужих движков (свой упрощённый / Pango).

Вердикт: нет кандидата. Python-мир весь стоит на C-библиотеках из прошлого обзора.

---

## 5. Платформенные движки полного стека

Все три — полные движки вёрстки по определению, все три — неотделимы от платформ.
Фиксируем, потому что вопрос «есть ли аналоги в принципе» включает их:

### CoreText (Apple)

Факт: полный стек — itemization, UBA, shaping (свой + AAT + OpenType), line breaking,
fallback, cluster mapping через CTRun/CTLine (`CTLineGetOffsetForStringIndex`,
`CTLineGetStringIndexForPosition` — ровно hit-testing выделения). Иврит с никудом —
родной кейс. Неотделим от Apple-платформ; шейпинг платформо-специфичен — паритет с
другими ОС невозможен по построению (принцип №1 ADR 0021 запрещает).
Источник: https://developer.apple.com/documentation/coretext

### DirectWrite (Microsoft)

Факт: полный стек — `IDWriteTextLayout` (переносы, стили, hit-testing:
`HitTestTextPosition`, `HitTestTextRange` — прямые аналоги нужных нам якорей),
`IDWriteTextAnalyzer` (itemization, UBA, shaping), font fallback через
`IDWriteFontFallback`. Иврит поддержан. Неотделим от Windows; тот же запрет по паритету.
Источник: https://learn.microsoft.com/windows/win32/directwrite/

### Android Minikin

Разобран выше в JVM-секции: полный стек, не публикуется, неотделим от AOSP.

### Дополнительно: CoreText/DirectWrite как «мосты»

Zed (GPUI) доказал на практике цену этого пути: платформенные API на macOS/Windows и
вынужденный собственный стек на Linux/Android — то есть **два разных текстовых мира
в одном приложении** и нулевой паритет. Прямое эмпирическое свидетельство против.

---

## 6. Тулкиты и игровые движки со своей полной вёрсткой

### Qt QTextLayout / QTextEngine

Разобран в TEXT-LAYOUT-NATIVE: полный движок (BiDi, HarfBuzz shaping, переносы, fallback,
hit-testing через cursorPosition/positionToCursor), неотделим от QtGui/QtCore.
Отдельной библиотеки не образует.
Источник: https://doc.qt.io/qt-6/qtextlayout.html

### Godot TextServer — заслуживает отдельного разбора

Факт: **самый чистый «движок вёрстки как сервис» в игровом мире**. text_server_adv
(дефолтный backend): HarfBuzz (shaping) + ICU (UBA, line/word breaking, нормализация)
+ FreeType + опциональный Graphite. Полный конвейер с lazy-моделью: `TextParagraph`/
`TextLine` буферы, `shaped_text_get_line_breaks_adv` (переносы с политиками и
break_flags), BiDi-override ranges, fallback через font fallback chains,
hit-testing (`shaped_text_get_grapheme_bounds`, `shaped_text_hit_test_grapheme` —
посимвольные прямоугольники, ровно наши якоря), embedded objects, kashida-выравнивание,
вертикальный текст.
Слух «отличный BiDi» подтверждается: BiDi реализован на ICU с structured-text override —
это зрелее, чем у большинства тулкитов. Иврит с никудом — через HarfBuzz+GPOS, продакшен
тысяч игр/приложений на Godot, включая RTL-комьюнити.
Источники: https://docs.godotengine.org/en/stable/classes/class_textserver.html ,
https://godotengine.org/article/complex-text-layouts-progress-report-3

Отделяемость — честно: TextServer **теоретически** собран внутри godot как модуль
(`modules/text_server_adv`), зависимости — только thirdparty (harfbuzz/icu/freetype)
и Godot-ядро (RID, память, Object). Не публикуется как библиотека; выдирание = форк
модуля с замещением RID/мемори-слоя — оценка 1–2 недели хирургии + вечная синхронизация
с апстримом. Но по архитектуре это ближайшее к «библиотеке» из всех платформенных движков:
слои чистые, зависимость от ядра тонкая. Записываем как **условно-отделимый** кандидат
и лучший reference-дизайн API (вместе с go-text/typesetting).
Лицензия: MIT.

### Unity TextMeshPro (TMP)

Факт: полный вёрсточный конвейер внутри Unity: BiDi, complex shaping через собственную
интеграцию (Unity использует HarfBuzz в TextCore с версии TextCore/TMP 3.x),
переносы, fallback chains, hit-testing. Иврит — поддержан (RTL + shaping в свежих версиях;
качество никуда по первоисточникам не подтверждено — нет данных).
Неотделим от Unity (проприетарная платформа, закрытые части).
Источник: https://docs.unity3d.com/Packages/com.unity.textmeshpro@3.0/

### Unreal Engine (FSlateTextLayout / ICU)

Факт: UE несёт связанный ICU для BiDi/breaking + HarfBuzz в TextShaping (с UE5 —
`TextShaping` модуль). Полный конвейер внутри Slate/UMG. Неотделим от Unreal.
Источник: документация UE `ITextLayoutMarshaller`, `TextShaping` plugin.

### Chromium/Gecko/WebKit

Разобраны в JS-секции: полные эталонные движки, неотделимы.

### Flutter skparagraph

Разобран исчерпывающе в TEXT-LAYOUT-NATIVE §2: единственное «готовое из коробки»
с getRectsForRange, но C++/GN-инфраструктура и вес. Коротко: полный движок,
условно отделимый (дорого), уже учтён в прошлом вердикте.

### LibreOffice (vcl + i18n + HarfBuzz)

Факт: полный стек мирового класса (HarfBuzz shaping, ICU, собственный layout в vcl,
десятилетия RTL/CTL продакшена — иврит родной кейс). Полностью неотделим от LO-кода
(SAL-слой, vcl-вселенная). Не кандидат даже как reference для внедрения — только как
чтение. Источник: https://gerrit.libreoffice.org (vcl/source/font, i18npool).

### Emacs m17n / GTK Pango / libraqm

Разобраны в TEXT-LAYOUT-NATIVE §6. Коротко: Pango — полный, glib-вселенная, не для нас;
libraqm — половина конвейера (нет переносов/fallback), MIT, лучший учебный образец клея;
m17n — не кандидат.

### Игровые immediate-mode библиотеки

Проверено: imgui-мира (Dear ImGui, nuklear) полного движка нет — stb_truetype + простое
посимвольное рисование; BiDi-community самосборит (см. разбор hasen.substack.com — ровно
те же слои, что и везде). **bevy (Rust)** — потребитель cosmic-text. **macroquad/ggez** —
нет сложного текста. В игровом мире вне движков-гигантов полной вёрстки нет.

---

## 7. Мёртвые и заброшенные (честная пометка)

- **ICU Layout Engine (C и J)** — мёртв, удалён из ICU, заменён рекомендацией HarfBuzz.
- **skribo** (Rust, 2019) — мёртвая попытка layout-крейта, предшественник parley-пути.
- **xi-unicode/xi-editor** — проект закрыт.
- **allsorts** (yeslogic) — шейпер, заброшен как шейпер (YesLogic перешла на harfrust).
- **rustybuzz** — superseded harfrust (тот же код, форк живёт, оригинал заморожен).
- **raqm-rs** — мёртвые биндинги libraqm.
- **SIL Graphite** — жив, но нишевый (низкоресурсные письменности), не конкурент
  OpenType-конвейеру; везде опционален (Godot, typesetting).
- **java.text.Bidi + ICU4J layout** — платформенные/мёртвые соответственно (см. выше).

---

## Сводная матрица

Полный движок = все 6 пунктов конвейера. «Часть платформы» — оторвать нельзя/не публикуется.

| Кандидат | Язык | Полный движок | Отдельная библиотека | Жив | Иврит+никуд+якоря | Вердикт |
|---|---|---|---|---|---|---|
| cosmic-text | Rust | да | да | да | проверен golden-корпусом | статус-кво, база сравнения |
| parley | Rust | да | да | да | проверен bakeoff'ом | запасной в Rust (см. landscape) |
| **go-text/typesetting** | Go | ~85–90% (hit-testing на потребителе) | **да** | да | наследует порт HarfBuzz; никуд-кластеры корректны по построению | **ближайший аналог в мире; не наш стек** |
| **dropflow** | JS/TS | да | да (но с CSS-багажом) | да | HarfBuzz-WASM; пословные якоря — не главный кейс автора | единственный полный JS-движок; не наш стек |
| **Godot TextServer** | C++ | да | нет (условно-отделимый модуль) | да | HarfBuzz+ICU, hit-test графем | лучший reference-дизайн API; форк-хирургия |
| CoreText | C/ObjC | да | нет (платформа Apple) | да | родной кейс | паритет невозможен — запрещено ADR 0021 |
| DirectWrite | C++ | да | нет (платформа Windows) | да | поддержан | то же |
| Minikin+StaticLayout | C++/Java | да | нет (внутренность AOSP) | да | родной кейс миллиардов устройств | не публикуется; reference-чтение |
| JDK TextLayout/LineBreakMeasurer | Java | да | нет (платформа JDK) | да | complex scripts десятилетиями | только для JVM-приложений |
| Blink (Chromium) | C++ | да, эталон | нет | да | эталон | неотделим |
| Gecko gfx | C++ | да, эталон | нет | да | эталон | неотделим |
| WebKit | C++ | да | нет | да | эталон (через платформы) | неотделим |
| Qt QTextLayout | C++ | да | нет | да | зрелый | неотделим от Qt |
| Unity TMP/TextCore | C# | да | нет (проприетарная) | да | нет данных по никуду | неотделим |
| Unreal Slate/TextShaping | C++ | да | нет | да | нет данных | неотделим |
| LibreOffice vcl | C++ | да | нет | да | родной кейс | неотделим |
| Pango | C | да | да (условно: glib-вселенная) | да | родной кейс | impedance mismatch (см. native-обзор) |
| skparagraph | C++ | да | условно (GN/ICU/вес) | да | Flutter-продакшен | единственное «готовое из коробки» в C++; вердикт прошлого обзора стоит |
| RichTextKit | C# | да | да | да (нишево) | никуд не проверен | только внутри C#-мира |
| libraqm | C | **нет** (нет переносов/fallback) | да | да | наследует HB+FriBidi | половина движка; учебный образец |
| text-shaper | JS | нет (шейпер+BiDi) | да | да | заявлен, бенчмарки есть | шейпер, не движок |
| harfbuzzjs / uharfbuzz / HarfBuzzSharp / opentype.js / x/text / ICU4J / python-bidi / bidi-js / foliojs-linebreak | разные | нет (кирпичи) | да | разное | — | ингредиенты самосбора |

---

## Прямой ответ на вопрос

**Существует ли в мире готовая замена cosmic-text — отдельная библиотека полной вёрстки
текста на любом языке?**

**Почти нет — и это честный, важный результат.** Во всём мире найдено ровно
**три** живых отдельных библиотеки полного (или почти полного) конвейера вне платформ
и браузеров:

1. **go-text/typesetting** (Go) — ближайший аналог: itemization, BiDi, порт HarfBuzz,
   line breaking, контролируемый fallback. Не хватает только встроенного paragraph-level
   hit-testing/координат выделения — его докручивает потребитель (Gio). Зрелый, MIT,
   в проде.
2. **dropflow** (JS/TS) — полный конвейер, но как часть CSS layout-движка; текстовые
   слои внутри переиспользуемы, однако «чистый текстовый движок» требует вилки.
3. **Pango** (C) — полный движок и отдельная библиотека формально, но тащит glib/GObject
   вселенную (подробно в native-обзоре).

Плюс два полу-кандидата: **skparagraph** (полный, но отделимость дорогая — GN/ICU/вес)
и **Godot TextServer** (полный, чистая архитектура, но не публикуется как библиотека —
нужен форк-хирургия модуля).

Всё остальное эталонное — **CoreText, DirectWrite, Minikin, Blink, Gecko, Qt, TMP,
LibreOffice** — существует только внутри платформ, браузеров и движков. Картина устойчивая:
полная вёрстка текста — настолько тяжёлая задача, что её решения почти всегда рождаются
внутри больших систем и никогда не выделяются в библиотеки. Rust-экосистема (cosmic-text,
parley) — редчайшее исключение, и оба Rust-кандидата уже проверены нашим bakeoff'ом.

**Для StudyBible ничего не меняется, и это теперь доказано глобально, а не только
внутри Rust- и C-мира:** замены нет ни на одном языке. Каждый полный движок либо не в нашем
стеке (Go/JS/C#), либо неотделим (платформы/браузеры/тулкиты), либо дороже самосбора
(skparagraph, Pango). Стратегические пользы обзора две:
- **go-text/typesetting и Godot TextServer — первоклассные reference-дизайны** для чтения
  (как устроен контролируемый fallback, line-break политики, hit-testing API): их стоит
  изучать при развитии studybible-text, не импортируя;
- гипотеза «а вдруг где-то есть готовое» закрыта окончательно — дальнейшие разведки
  этой оси бессмысленны.

## Источники

- go-text/typesetting: https://github.com/go-text/typesetting , https://pkg.go.dev/github.com/go-text/typesetting/shaping
- benoitkugler/textlayout (merged): https://github.com/benoitkugler/textlayout
- dropflow: https://github.com/chearon/dropflow
- text-shaper: https://www.npmjs.com/package/text-shaper
- Behdad Esfahbod, State of Text Rendering 2024: https://behdad.org/doc/text2024
- HarfBuzz manual «What HarfBuzz doesn't do»: https://harfbuzz.github.io/what-harfbuzz-doesnt-do.html
- Raph Levien, Text layout is a loose hierarchy of segmentation: https://raphlinus.github.io/text/2020/10/26/text-layout.html
- Android Minikin: https://android.googlesource.com/platform/frameworks/minikin/
- Godot TextServer: https://docs.godotengine.org/en/stable/classes/class_textserver.html ,
  https://godotengine.org/article/complex-text-layouts-progress-report-3
- JDK TextLayout: https://docs.oracle.com/en/java/javase/11/docs/api/java.desktop/java/awt/font/TextLayout.html
- ICU4J: https://unicode-org.github.io/icu/userguide/icu4j/
- CoreText: https://developer.apple.com/documentation/coretext
- DirectWrite: https://learn.microsoft.com/windows/win32/directwrite/
- Unity TMP: https://docs.unity3d.com/Packages/com.unity.textmeshpro@3.0/
- Qt QTextLayout: https://doc.qt.io/qt-6/qtextlayout.html
- hasen.substack imgui BiDi самосбор: https://hasen.substack.com/p/imgui-text
