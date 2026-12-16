# Полиглотные альтернативы для StudyBible

Дата: 2026-12-16. Ревизия 2, повторно выверено по первоисточникам. Ветка: `dev`.
Контекст: продолжение [RENDER-LANDSCAPE-2026-12-16.md](RENDER-LANDSCAPE-2026-12-16.md)
и рамка [ADR 0021](../adr/0021-gpui-ui-track.md).

## Метод выверки

Перед написанием этой ревизии заново проверены первоисточники по четырём группам:

1. инструменты межъязыковой интеграции Rust: bindgen, cbindgen, cxx, autocxx, csbindgen,
   NativeAOT;
2. классический C-стек текста: HarfBuzz clusters, FreeType, ICU, Android NDK;
3. UI-платформы: Qt for Android и Qt licensing, Avalonia Android и mobile, .NET MAUI,
   Uno/Skia, Compose Multiplatform RTL;
4. API привязки текста: Compose `TextLayoutResult` и документация Android accessibility.

Различаются три класса утверждений:

- **Факт** — подтверждено официальной документацией или репозиторием;
- **Заявление поставщика** — измерение или характеристика, опубликованная самим проектом;
- **Оценка** — инженерная экстраполяция на StudyBible, требует прототипа.

Если официальная документация не даёт цифру, цифра не включается. Если источник прямо
говорит об ограничении, оно фиксируется как ограничение, а не сглаживается.

## Краткий вердикт

**Расклад изменился частично, но не перевернулся.** Текущий стек Flutter + Rust остаётся
лучшей рабочей базой, потому что Rust уже несёт главный актив приложения: текстовую модель,
хранение, поиск и шейпинг. При этом два факта усилили альтернативы по сравнению с первой
оценкой:

- Qt получил официальный Qt Bridge for Rust, что снижает цену соединения Rust с Qt Quick;
- Compose Multiplatform предоставляет `TextLayoutResult` с bounding boxes и BiDi direction,
  что уменьшает невозможность якорей на Android.

Однако ни один стек не даёт уже готовую модель подстрочника, внешние якоря и одинаковый
шейпинг на всех целях. Поэтому вывод не «переписывать сразу», а «сохранять Rust-ядро,
держать текущий Flutter как измеренный baseline и проверять Qt/CMP узкими прототипами».

## Требования StudyBible

Настоящая задача не совпадает с обычной вёрсткой книги:

- иврит с никудом, греческий с диакритикой и русский в одном чтении;
- сохранение позиций слов после визуального reordering;
- переход якорей слова в подстрочник, выделение, поиск и доступность;
- контролируемые шрифты и fallback;
- Android включая старые устройства, скролл и батарею;
- будущие картинки, аудио и гибкий кастомный UI.

Поэтому оценка платформы не может ограничиваться утверждением «там есть RTL». Нужно
смотреть, отдаёт ли платформа наружу связь символов и глифов, какие бэкенды рендера
используются, как устроен lifecycle и какая лицензионная модель закрывает приложение.

## Часть 1. Rust и чужой код

### C

**Факт:** bindgen автоматически генерирует Rust FFI bindings для C и C++ headers.
**Факт:** cbindgen создаёт C/C++11 headers из Rust библиотеки с public C API.
**Оценка:** для маленького C API это самый простой путь: ABI-вызов происходит без
serialization и RPC, а ошибки определяются контрактом функций.

Цена не нулевая. Разработчик должен определить владение памятью, валидность указателей,
передачу строк и callbacks, поведение panic, потоки и ошибочные состояния. На Android
приходится поддерживать несколько ABI и сборку через Cargo+NDK/CMake. Проблема не в одном
вызове, а в границе, которую нужно сопровождать годами.

### C++

**Факт:** cxx явно позиционируется как безопасный Rust/C++ interop с анализом типов и
почти нулевым overhead; он избегает unsafe C-style glue для поддерживаемых типов.
**Факт:** autocxx сам рекомендует cxx для новых или изменяемых C++ интерфейсов и
предназначен прежде всего для существующего большого C++ API.
**Факт:** bindgen может генерировать C++ bindings, но не автоматически превращает
C++ ownership и STL в безопасный Rust API.

Для StudyBible вывод прагматичен: если нужен C++-интеграция, она должна быть узкой и
явной. Автоматическое обертывание QObject, STL и сложных шаблонов не создаст качественный
Rust API и введёт дополнительную систему сборки с Clang/CMake/NDK.

### C#

**Факт:** NativeAOT компилирует .NET в self-contained native code, улучшает startup и
memory footprint, но требует trimming и накладывает ограничения reflection/dynamic loading.
**Факт:** документация Microsoft на момент проверки относит NativeAOT Android к
experimental targets и указывает отсутствие built-in Java interop.
**Факт:** csbindgen генерирует C# FFI из Rust и может использовать bindgen output для
C-совместимых библиотек.

**Оценка:** интеграция Rust ↔ C# технически возможна, но для приложения это двойная
граница: native ABI плюс managed runtime. Она не убирает JNI и не решает платформенный UI.
Если shell уже на C#, это допустимо; если C# выбирается ради интеграции с Rust, цена
не оправдана.

## Часть 2. Классический C-стек текста

### Компоненты и что они решают

- **HarfBuzz** — OpenType shaping, позиционирование глифов и работа со сложными скриптами.
- **FriBidi** — Unicode Bidirectional Algorithm; современная обвязка часто использует
  Unicode/UBA через HarfBuzz/ICU, а FriBidi остаётся отдельным C-решением.
- **FreeType** — загрузка шрифтов, metrics и растеризация glyphs.
- **ICU** — Unicode data, break iterators и locale rules, включая линейные переносы.

**Факт:** официальная документация HarfBuzz определяет cluster как неделимую shaping unit,
которая отличается от grapheme. HarfBuzz сам сообщает, что cluster info позволяет клиенту
корректно позиционировать cursor, выделять части слова, применять атрибуты к части слова,
генерировать extractable output и отображать input characters на output glyphs.

Это главный положительный факт исследования: внешняя связь текста с визуальным потоком не
нуждается в изобретении. Но HarfBuzz не знает смысловые слова StudyBible. Cluster может быть
частью слова, объединять несколько символов или несколько glyphs; его нужно отображать на
token-level модель приложения, а не считать готовой границей слова.

### Иврит с никудом

**Оценка, требующая golden-теста:** для иврита с никудом shaping должен объединять
consonant и combining marks в кластер и правильно позиционировать marks. HarfBuzz/FreeType
и harfrust/skrifa технически подходят для этой задачи, но реальная проверка зависит от
выбранного шрифта, fallback и normalization. Ни один фреймворк не гарантирует правильность
на конкретном файле OSHb/WLC без golden cases.

### Переносы

**Факт:** HarfBuzz не выполняет line breaking. ICU Line Break iterator определяет
Unicode break opportunities, а алгоритм набора строк остаётся в приложении. Для
Bible-layout переносы включают дополнительные запреты и церковные/типографские правила,
которые не входят в ICU по умолчанию.

### Android NDK

**Факт:** библиотеки C могут собираться через Android NDK и подключаться к Rust через
bindgen. **Оценка:** HarfBuzz и FriBidi компактнее, чем полная Skia/ICU-сборка, но точный
размер должен измеряться APK-сборкой для каждого ABI. FreeType и особенно ICU могут
существенно увеличить размер; cutting ICU data требует отдельной проверки необходимых
локалей и line-break data.

### Почему Rust-экосистема пошла в harfrust/parley/cosmic-text

Реальные причины — не только memory safety:

1. единая сборка через Cargo без CMake/NDK на каждой машине;
2. меньше unsafe-границ в layout-коде;
3. одинаковая реализация на Android, desktop и web/wasm;
4. управление кэшами и lifetime в одном языке;
5. simpler testability внутри Rust;
6. меньше зависимости от конкретной версии системной или bundled C-библиотеки.

**Честная граница:** C-стек доказан индустрией, но он решает shaping/rasterization, а не
подстрочник, UI, доступность и lifecycle. Его следует считать эталоном и возможным native
backend, а не автоматической заменой studybible-text.

## Часть 3. C++ экосистемы

### Qt / Qt for Android

**Факт:** Qt for Android 6.10 поддерживает Android API 28–36 и архитектуры arm64-v8a,
x86_64, x86 и armeabi-v7a; используется Clang 17.0.2, NDK r27c, JDK 17, Gradle 8.14.3 и
AGP 8.10.1. Qt for Android допускает multi-ABI APK/AAB/AAR и даёт Qt Quick for Android,
включая QtQuickView внутри существующего Android-приложения.

**Факт:** Qt Quick — mature UI framework с GPU-accelerated rendering, QML, controls,
шрифтами, image/media и accessibility infrastructure. Qt имеет официальный Qt Bridge for
Rust: по данным Qt, bridge генерирует Qt wrappers для Rust types, использует cxx и позволяет
Rust types быть доступными в QML без ручного C++ glue.

**Факт/лицензия:** Qt работает по dual licensing model. Commercial Qt предназначен для
proprietary products; Qt Community Edition работает под GPL/LGPL obligations. Qt прямо
предупреждает, что open-source use имеет responsibilities, а смешивать commercial и
community licensing в одном проекте нельзя. Стоимость commercial license определяется
контрактом и набором модулей, поэтому конкретная цена в документ не вносится.

**Оценка:** Qt теперь является серьёзным кандидатом не только «всё из коробки», но и
«Qt Quick поверх существующего Rust backend». Его слабые места — размер Qt runtime,
необходимость реального TalkBack QA, сложность multi-ABI сборки и отсутствие готового
API «слово → cluster → glyph box» для подстрочника. Якоря всё равно нужно строить на
модели приложения.

### Dear ImGui / Nuklear / SDL

**Оценка:** immediate-mode UI не предназначен для полноценной читалки. Он не хранит
семантическое дерево, не обеспечивает accessibility, не решает сложный IME и не содержит
готового shaping/layout stack. SDL лишь даёт окно, input и контекст; текст и доступность
остаются приложением. Эти варианты пригодны для инструментов или overlay, а не для основного
Bible reader.

### Skia напрямую

Skia уже рассмотрена в RENDER-LANDSCAPE. Как standalone C++ она даёт графический движок,
но не даёт application shell, IME, accessibility tree, settings, navigation и Rust model.
Поэтому standalone-Skia не является полным UI-кандидатом.

## Часть 4. C# экосистемы

### Avalonia

**Факт:** Avalonia mobile использует один Avalonia view hosted by platform, не webview;
controls drawn by Avalonia через Skia on device GPU. Android допускает ARM64, ARM32 и x64;
runtime follows .NET mobile workloads.

**Факт:** официальные Android docs показывают rendering modes EGL, Vulkan и Software,
причём Software рекомендуется включать как fallback для widest device coverage. Это важное
усиление по сравнению с первой оценкой: CPU fallback formally part of platform options.

**Заявление поставщика:** Avalonia 12.0 Android backend rebuilt и демонстрирует 460 ms
startup NativeAOT, 120 fps scroll, 60 fps animation и 0.01% idle CPU в собственном сравнении
с 11.x. Эти цифры не переносятся на StudyBible без собственного device test.

**Факт/лицензия:** Avalonia использует MIT license. Коммерческие поддержка/enterprise
предложения отдельны, но сам framework MIT.

**Оценка:** Avalonia — наиболее последовательный .NET-кандидат для custom UI, потому что
controls owned by framework and rendering unified. Но mobile target — youngest; сложный
иврит/ниqqud, cluster mapping, старые устройства и TalkBack нуждаются в живом прототипе.
NativeAOT Android у Microsoft остаётся experimental without built-in Java interop, поэтому
заявленный NativeAOT benchmark не означает простой production path для всего приложения.

### .NET MAUI

**Факт:** в актуальной строке supported platforms .NET MAUI требует Android API 24+;
для Blazor также API 24+. MAUI использует native platform controls. Это даёт platform-native
IME/accessibility и system font behavior на Android.

**Оценка:** native controls уменьшают графический контроль и не обеспечивают единый
cross-platform shaping parity. Для custom layered interlinear UI модель «каждая платформа
рисует control по-своему» усложняет одинаковый layout и якоря. MAUI подходит для форм и
стандартного UI, но не является сильным кандидатом для собственного typographic engine.

### Uno Platform

**Факт:** Uno Skia renderer draws the full visual tree on hardware-accelerated canvas using
Metal/OpenGL/Vulkan/WebGL where applicable. По Uno Platform 6.6, Native AOT available for
Android/iOS/Linux/macOS/Windows, Vulkan backend opt-in, screen-reader support for Skia
apps is available on Windows/macOS/WebAssembly, while Android/iOS are in progress.

**Факт/лицензия:** Uno распространяется под Apache 2.0.

**Оценка:** Uno интересен тем, что прямо признаёт недостаточность mature screen-reader
support for Skia-rendered Android/iOS в 6.6. Для StudyBible это важнее красивых визуальных
параметров: пока accessibility Android in progress, Uno не может считаться готовой заменой.

### SkiaSharp

SkiaSharp — binding к Skia. Он помогает рисовать, но не является UI framework, layout engine
или accessibility solution.

## Часть 5. Контрольный выстрел: Kotlin Compose Multiplatform

**Факт:** Compose Multiplatform документирует RTL support, UBA/BiDi, screen readers и
layout mirroring. Одновременно официальная документация указывает known issues: caret
position while typing non-RTL characters in RTL layout, caret position for Arabic digits
и TextDirection.Content.

**Факт:** Android `TextLayoutResult` предоставляет `getBoundingBox(offset)`,
`getBoundingBoxesForRange(start,end)`, `getOffsetForPosition`, `getBidiRunDirection` и
other line/cursor APIs. Это не glyph-level cluster API, но это значительно сильнее, чем
«нет никаких координат»: для слов и ranges можно получить visual boxes, включая разбиение
на contiguous segments в BiDi тексте.

**Оценка:** CMP — единственный кандидат, который может реально изменить стоимость Android
shell. Он убирает Flutter engine и позволяет Rust backend через JNI/FFI. Однако UI Dart
переписывается полностью, cross-platform parity вне Android не гарантируется, а known RTL
issues требуют тестирования именно смешанного рус/иврит/греческого текста.

## Часть 6. Инвентаризация переписывания

### Измерение репозитория

Точный повторный подсчёт рабочего каталога без `.git`, сделанный 2026-12-16:

| Область | Файлы/строки | Что входит |
|---|---:|---|
| Dart/UI | 154 файла / около 41 671 строки | Flutter UI, screens, generated bridge и эксперименты |
| Rust | 76 файлов / около 25 173 строк | Core, store, convert, text и bridge |
| Python | 72 файла / около 21 037 строк | Pipelines, converters, lexical/search tooling |
| Kotlin/Java shell | 8–9 файлов | Небольшая Android/platform часть |

Число строк не является стоимостью переписывания, но показывает масштаб: Dart/UI больше
Rust-кода. Большая часть сложности — не количество файлов, а воспроизводимое поведение:
navigation, state, selection, IME, TalkBack, lifecycle, gestures и тесты.

### Что сохраняется при переходе

| Стратегия | Сохраняется | Что переписывается | Главный риск |
|---|---|---|---|
| Flutter + Rust | Rust core/store/text, Python pipelines, current UI shell | Ничего; baseline уже работает | Flutter/Rust boundary и ограничения engine |
| C-stack FFI внутри Rust | Почти всё Rust ядро и pipelines | ABI/build для native libraries, не UI | Две shaping реализации и CMake/NDK support |
| Qt + Rust | Rust backend, данные и pipelines; Qt Bridge for Rust снижает bridge cost | Весь Dart UI, QML/screen state, packaging | Лицензия, размер, TalkBack QA, text-anchor mapping |
| Avalonia | Rust backend через native library, данные и pipelines | Весь Dart UI, C# app state, mobile integration | Managed runtime/AOT, молодой mobile target |
| MAUI/Uno | Rust backend и pipelines | Весь UI и platform adaptation | Platform divergence, accessibility maturity |
| CMP | Rust core/store/text/pipelines | Весь Dart UI, navigation/state/screens | Переход команды на Kotlin и UI rewrite |

## Матрица решений

| Критерий | Flutter+Rust | C-stack внутри Rust | Qt | Avalonia | MAUI/Uno | CMP |
|---|---|---|---|---|---|---|
| BiDi/иврит | Высокое при своём контроле | Эталонное shaping foundation | Очень высокое | Высокое, niqqud не доказан | Platform-dependent | Высокое, но есть known RTL issues |
| Внешние якоря | Уже проектируются в studybible-text | Cluster map строится приложением | Нужен custom mapping | Нужен custom mapping | Ограничено/зависит от renderer | Bounding boxes/ranges есть, glyph clusters нет |
| Старые Android | Текущий measured baseline | Зависит от ABI и renderer | Требует QA и multi-ABI | Software fallback есть, нужно измерить | Runtime/platform risk | Android platform stack |
| Доступность | Уже платформенная shell + Rust semantics | Нужно строить shell | Нужно реальное QA | TalkBack заявлен, нужен test | Uno Android screen-reader in progress | Android semantics native, CMP issues фиксируются |
| Размер/вес | Flutter engine уже учтён | Низкий/средний, зависит от ICU | Средний/высокий | Средний/высокий managed runtime | Средний/высокий | Ниже managed runtime |
| Лицензия | Открытые licenses | Зависит от библиотек | LGPL/GPL или commercial | MIT | MIT/Apache | Apache/Kotlin ecosystem |
| Зрелость Android | Высокая | Native mature, integration manual | Очень mature framework | Mobile youngest | MAUI mature, Uno mixed | Android mature, multiplatform non-Android variable |
| Стоимость входа | Уже оплачена | Средняя | Высокая, но ниже с Qt Bridge for Rust | Высокая | Высокая | Средняя-высокая |
| Потеря при ошибке | Средняя | Средняя | Высокая | Высокая | Высокая | Средняя-высокая |

## Что изменилось после повторной проверки

1. Qt стал сильнее: официальный Qt Bridge for Rust снижает price Rust↔Qt и позволяет
   рассматривать Qt Quick как UI поверх существующего Rust backend.
2. Avalonia стала яснее: официально есть EGL/Vulkan/Software rendering modes; mobile backend
   rebuilt, но production-grade old-device performance остаётся непроверенной.
3. CMP стал конкретнее: `TextLayoutResult` предоставляет bounding boxes для ranges и
   BiDi direction, но документация открыто фиксирует remaining RTL caret issues.
4. Uno стал слабее для StudyBible: screen-reader support for Skia-rendered apps Android
   официально in progress, а это ключевое требование.
5. C-стек подтверждён как эталон shaping, но не как приложение: clusters support selection,
   cursor positioning, partial-word attributes и input-output mapping, но token model
   приложения всё равно остаётся нашей задачей.

## Финальный вердикт

**Кандидат, который меняет расклад, есть, но он не отменяет текущий путь.** Это Qt + Rust
через официальный Qt Bridge for Rust. Он превращает Qt из «переписать всё на C++» в
возможный UI-оболочкой над существующим Rust backend. Для закрытого приложения ключевой
блокер остаётся licensing/price и необходимость реального QA на Android.

**Второй кандидат — Kotlin Compose Multiplatform.** Он может быть дешевле Qt для Android
и даёт platform-native lifecycle/accessibility, но весь UI переписывается и нет готового
glyph cluster contract. Это стратегическая альтернатива, а не быстрый переход.

**Avalonia и Uno не меняют расклад сейчас.** Avalonia перспективна, но managed runtime и
молодой mobile target требуют доказательств. Uno хуже подходит из-за explicit Android
screen-reader in-progress status for Skia rendering.

**MAUI не решает проблему.** Native controls полезны для стандартного UI, но не дают единой
типографики и контролируемого layout для подстрочника.

Практическое решение:

1. сохранить Flutter + Rust как текущий measured baseline;
2. вынести текстовую модель и scene contract так, чтобы она не зависела от Flutter;
3. использовать HarfBuzz/FreeType/ICU как эталон для golden tests и возможный optional backend;
4. сделать два маленьких прототипа перед любым переездом:
   - Qt Bridge for Rust + один экран чтения с ивритом и якорями;
   - CMP native Android + один экран чтения с `TextLayoutResult` mapping;
5. измерять не только fps, но и TalkBack, selection, IME, APK size, cold start, battery,
   old-device behavior и parity text positions.

## Источники первоисточников

- Qt for Android: https://doc.qt.io/qt-6.10/android.html
- Qt licensing overview: https://www.qt.io/development/qt-framework/qt-licensing
- Qt Bridge for Rust: https://www.qt.io/development/qt-framework/qt-bridges/rust-gui
- Qt Rust blog: https://www.qt.io/blog/rust-ui-framework-via-bridging-technology
- HarfBuzz clusters: https://harfbuzz.github.io/clusters.html
- HarfBuzz manual: https://harfbuzz.github.io/user-manual.html
- FreeType: https://freetype.org/freetype2/docs/
- ICU user guide: https://unicode-org.github.io/icu/userguide/
- Android NDK: https://developer.android.com/ndk
- Android accessibility: https://developer.android.com/guide/topics/ui/accessibility
- bindgen: https://rust-lang.github.io/rust-bindgen/
- cbindgen: https://github.com/mozilla/cbindgen
- cxx: https://cxx.rs/
- autocxx: https://google.github.io/autocxx/
- NativeAOT: https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/
- csbindgen: https://docs.rs/csbindgen/latest/csbindgen/
- Avalonia mobile: https://avaloniaui.net/avalonia/mobile
- Avalonia Android docs: https://docs.avaloniaui.net/docs/platform-specific-guides/android
- Avalonia license: https://avaloniaui.net/legal-center/avalonia-license
- .NET MAUI supported platforms: https://learn.microsoft.com/en-us/dotnet/maui/supported-platforms
- Uno Skia renderer: https://platform.uno/docs/articles/features/using-skia-rendering.html
- Uno 6.6 release: https://platform.uno/blog/uno-platform-6-6
- Uno license: https://github.com/unoplatform/uno/blob/master/license.txt
- Compose Multiplatform RTL: https://kotlinlang.org/docs/multiplatform/compose-rtl.html
- Compose TextLayoutResult: https://developer.android.com/reference/kotlin/androidx/compose/ui/text/TextLayoutResult
