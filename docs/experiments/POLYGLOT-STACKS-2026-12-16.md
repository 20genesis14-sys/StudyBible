# Полиглотные альтернативы для StudyBible

Дата: 2026-12-16. Ветка: `dev`. Контекст: продолжение [RENDER-LANDSCAPE-2026-12-16.md](RENDER-LANDSCAPE-2026-12-16.md) и рамка [ADR 0021](../adr/0021-gpui-ui-track.md).

## Краткий вердикт

**Текущий стек остаётся лучшей базой.** Причина не в том, что Rust модный, а в том, что он уже держит главный актив: парсер и нормализацию текстов, SQLite-хранилище, поиск, логическую модель строк, шейпинг и якоря русских, греческих и ивритских слоёв. Переезд на полноценный Qt/C++ или Avalonia/.NET не повышает качество типографики для нашей задачи и создаёт новую платформенную границу. Qt — сильнейший кандидат «всё из коробки», но для закрытого Android-приложения его shell-взаимодействие и лицензия дороже текущего Rust-кода поверх Flutter.

Универсального заменителя нет. Есть второй уровень риска: классический C-текстовый стек уже решён индустрией, но встраивать HarfBuzz напрямую не должно стать заменой всему конвейеру; это резервный shaping backend и источник эталонных тестов.

## Контекст решения

Требования не сводятся к красивому RTL-тексту:

- иврит с никудом и греческий с диакритикой, плюс русский;
- визуальная сторона должна сохранять позиции слов;
- якорь исходного слова должен перейти в подстрочник и выделение;
- шрифты и fallback контролируются приложением;
- Android, старые устройства, скролл и доступность;
- картинки, аудио и гибкий кастомный UI в будущем.

Предыдущий рендер-ландшафт показал ключевой конфликт: нет самого быстрого варианта, который одновременно работает на 100% старых Android. Vulkan отсекает старые устройства, GLES 3.0 оставляет лишь небольшой хвост, а для 100% нужен CPU/GLES 2.0-фолбэк.

## Часть 1. Rust и чужой код

### C

Для функций с C ABI у Rust есть зрелый путь: bindgen для C-заголовка в Rust-объявления и cbindgen для обратного направления. Вызов из Rust в C или из C в Rust — обычный native ABI-вызов, не RPC. Граница требует явного контракта: ownership, lifetime, callbacks, коды ошибок и отсутствие panic через границу.

Цена умеренная в узкой точке и высокая в широкой: указатели, структуры, callbacks и сборка ABI на нескольких архитектурах часто дороже самого вызова.

### C++

bindgen годится для узкого C-подобного интерфейса, но для C++ ему недостаточно одного заголовка. cxx предоставляет безопасные bridge-типы и генерирует Rust/C++ glue для конкретных функций. autocxx обещает более широкий автоматический мост, но тянет C++ toolchain. Для Qt-классов, STL-контейнеров и QObject-сигналов общая автоматизация — плохая граница: лучше узкий адаптер на небольшом примитивном API.

C++ bridge создаёт новую систему сборки: Android NDK, CMake/Gradle, Clang, libstdc++ или libc++, несколько ABI и обновление двух экосистем.

### C#

C# доступен Android через Mono/CoreCLR. NativeAOT не делает интеграцию естественной: через P/Invoke вызываются native-библиотеки. csbindgen снимает часть boilerplate, но остаются ABI, два менеджера памяти и сложность callbacks.

Runtime нельзя считать нулевой стоимостью на старом Android; reflection/trimming и NativeAOT создают отдельные ограничения. Для интеграции Rust в C# эта граница оправдана только при реальной необходимости переписать shell на C#. Для чтения код не окупается.

**Вывод:** мультиязычность технически реальна, но мост — граница сопровождения: сборка, ABI-совместимость, владение данными, callbacks и обновление зависимостей.

## Часть 2. Классический C-стек текста

### Компоненты

- **HarfBuzz** — shaping OpenType, ligatures, RTL/BiDi, marks и границы кластера.
- **FriBidi** — Unicode Bidirectional Algorithm в native-C.
- **FreeType** — загрузка шрифтов, glyph metrics и растеризация.
- **ICU** — Unicode-анализ, break opportunities и locale-dependent переносы.

Это не псевдоальтернатива. Тот же класс решений лежит в Qt, GTK, Android, Chrome/Skia и шрифтовых подсистемах ОС.

Ключевой факт для подстрочника: у HarfBuzz есть `hb_glyph_info_t.cluster` и `hb_glyph_position_t` с offset/advances. Cluster-офсет привязывает глиф к исходному интервалу текста. По нему можно построить наружные якоря приложения. Сам HarfBuzz не знает о «словах» приложения: разметка к исходному span должна быть построена в StudyBible и протестирована отдельно.

### Иврит с никудом

Для иврита с никудом нужен script-run по UAX #9, HarfBuzz Hebrew OpenType layout/mark positioning и кластер, содержащий consonant и метки. Кластерная привязка здесь работает при аккуратной нормализации и разметке. Но границы слова остаются моделью приложения: они определяются внешними данными, морфологией или разметкой перевода.

Fallback-шрифт нельзя проверять только визуально: должен сохраняться единый glyph/font mapping и не заменяться никуда из-за отсутствующей формы символа.

### Переносы

HarfBuzz переносы не создаёт. ICU Line/BreakIterator может находить Unicode break opportunities, а приложение задаёт запреты разрывов и желаемую плотность строки. Для Bible-layout переносы остаются отдельным алгоритмом.

### Android NDK

HarfBuzz/FreeType/FriBidi собираются через CMake/NDK как static/shared libraries и подключаются к Rust через bindgen. Цена: ABI для нескольких архитектур, CMake/Gradle, font assets и fallback policy. Точный размер измеряется сборкой на приложении: HarfBuzz/FriBidi в разумной сборке остаются малыми, а FreeType и ICU могут увеличить итоговые ABI-бинарники на несколько МиБ.

### Почему Rust экосистема ушла к harfrust/parley/cosmic-text

Причины реальны:

- единая сборка через Cargo без CMake/NDK;
- memory safety и меньше границ с unsafe-кодом;
- единый API для Android, desktop и wasm;
- контролируемое владение и отсутствие исключений через границу;
- общий Rust-тестовый контур;
- меньше расхождений в реализации и обновлении типов.

При этом сборка важнее API на старте, safety важнее в длинном lifecycle, а единый API важнее нескольких микросекунд native-call. Harfrust не означает «лучше HarfBuzz»: это безопасный Rust-порт семейства алгоритмов и потенциальный источник несовместимости в новых OpenType-фичах.

**Честная граница:** C-стек решает shaping и glyph rasterization. Он не решает модель подстрочника, семантику якорей и UI. Ставить его вместо Rust-кода решило бы лишь часть конвейера.

## Часть 3. C++ экосистемы

### Qt / Qt for Android

Qt — сильнейший кандидат «всё из коробки». Qt 6 содержит QML/Quick UI, текст через HarfBuzz/платформенные инструменты, шрифты, картинки, мультимедиа, gesture/IME и Android packaging. Qt for Android поддерживает native Activity, QML/Java/Kotlin/JNI и Android 15/16; Qt 6 заточен на 16 КБ страницы в Android-инфраструктуре.

Плюсы: готовый текстовый и UI shell, accessibility-направление, Android lifecycle, media/images и cross-platform desktop/embedded. Минусы: Qt libraries и QML runtime увеличивают приложение, cluster-офсеты не становятся готовым API для подстрочника, TalkBack требует реального QA, а Rust bridge и JNI остаются границей.

### Лицензия

Qt доступен под LGPL/GPL и коммерческой лицензией. Закрытый Android-приложение не может считать LGPL бесплатным для статической линковки и может оказаться в требованиях по shared library, relinking и source provisioning. Для закрытого приложения коммерческая лицензия обычно проще операционно. Точная стоимость определяется наборами модулей и поддержкой поставщика.

### Вес и старые устройства

Qt не является лёгкой оболочкой. Размер APK/AAB зависит от набора модулей и ABI. Старые Android могут поддерживаться платформенными API, но нет гарантий «Qt всегда на 60 fps» или единых 120 fps при сложной сцене.

Qt-приложения на Android живут как native application с Activity и Surface; это нормально для сложного UI и лучше самостоятельного NativeActivity. Но для читалки он всё равно не избавляет от custom text model и семантики.

### Dear ImGui / Nuklear / SDL

Не подходят для основного интерфейса читалки:

- immediate mode не хранит семантическое дерево виджетов;
- текст и IME требуют внешней интеграции;
- accessibility практически отсутствует;
- Android lifecycle и Surface всё равно пишутся вручную;
- шейпинг и якоря не решаются фреймворком.

Это инструменты для diagnostics/game overlays, а не читабельной книги с TalkBack.

### Skia напрямую

Skia уже рассмотрена в render-landscape. Она решает graphics stack, но без Flutter остаётся shell размером в приложение с отсутствующим UI/a11y. При standalone C++ она не меняет verdict.

## Часть 4. C# экосистемы

### Avalonia

Avalonia имеет Android-поддержку и векторный C#-интерфейс с общей Skia-моделью. Avalonia поддерживает собственный text stack с HarfBuzzSharp и native assets для Android. Android-релизы 2026 имеют NativeAOT-путь; сайт проекта публикует собственные результаты по startup/scroll/CPU, которые нужно подтвердить на реальных старых устройствах.

Что хорошо: единый text/layout/render API, Android/desktop/iOS/Linux/WASM, NativeAOT. Что не доказано: качество сложного иврита с niqqud и внешними кластерами, стабильность Android-порта и старый Android-фолбэк. Community моложе Qt и Flutter.

Runtime price: managed .NET runtime и, для AOT, NativeAOT. NativeAOT уменьшает JIT/Mono-overhead, но ограничивает reflection/trimming и усложняет сборку. Без AOT бинарь тяжелее по запуску и памяти.

Лицензия Avalonia — MIT для framework с коммерческими Accelerate-функциями. Это проще по сравнению с LGPL/commercial obligations Qt, но поддержка и add-ons могут быть отдельной статьёй затрат.

### .NET MAUI

MAUI — платформенный UI поверх Android native controls с WinUI/Catalyst-подходом и поддержкой Microsoft для Android. Текст идёт через Android platform layout, поэтому на Android есть platform-native IME, TalkBack и system font fallback. На desktop/web нет единой shaping parity.

MAUI поддерживает Android API 24+ в официальной модели 2026. Это зрелее для стандартного UI, но не имеет готовой техники cluster positions для подстрочника.

### Uno Platform

Uno имеет Android и native controls/Skia; единый WinUI API переносит UI, но native и Skia-пути дают разный текстовый/семантический contour. SkiaSharp сам по себе не решает layout, Bidi или a11y.

Uno поддерживает Android, имеет Apache 2.0 и mature desktop/web tooling, но для StudyBible это всё равно отдельный text integration.

### SkiaSharp

SkiaSharp предоставляет C#-обвязку Skia. Это drawing-слой, а не готовый UI-layout. Для нас он оставляет Yak anchor/IME/a11y вне решения.

## Часть 5. Контрольный выстрел: Kotlin Compose Multiplatform

CMP на Android использует платформенный Android Compose text stack и native Activity. Он получает Android font fallback, IME и TalkBack-семантику без отдельного managed framework. Вне Android parity не гарантируется.

Плюсы: нет Dart/Flutter engine и отдельного Rust bridge; Kotlin shell может подключать Rust через JNI, Android lifecycle/semantics native, Compose declarative UI зрелый для гибкого UI. Минусы: cluster offset не даётся как стабильный API; TextLayoutResult/AnnotatedString map строится самим приложением; весь Dart UI переписывается; старые Android зависят от platform API и Compose libs.

CMP — серьёзная альтернатива только если команда готова переписать UI на Kotlin. На Android он снимает часть Flutter bridge, но не снимает типографическую границу с Rust.

## Часть 6. Инвентаризация переписывания

### Измерение репозитория

Точный подсчёт рабочего каталога без `.git`:

| Область | Файлы/строки | Примечание |
|---|---:|---|
| Dart/UI | 154 файла / ~41 671 строка | Рабочий каталог, включая generated-артефакты |
| Rust-код рабочей области | 76 файлов / ~25 173 строки | Core, store, convert, text, Flutter bridge |
| Python pipeline/tools | 72 файла / ~21 037 строк | Конвертация, индексы, лексики и проверки |
| Kotlin/Java shell | 8–9 файлов | Android shell и Gradle-тестовые артефакты |

Дополнительно, в приложении 60+ Dart-файлов и много экранов/состояний. Строки недостаточны для оценки UI: reader/interlinear/workspace и sheets доминируют по сложности и поведению.

### Что сохраняется

| Стратегия | Сохраняем | Теряем/переписываем | Решающий риск |
|---|---|---|---|
| Flutter + Rust | Rust core/store/text, базы и Python pipelines, web wasm путь | Импл UI/Flutter shell уже готов | Rust/FRB и Flutter engine границы |
| C-stack внутри Rust | Почти весь Rust core/store/text и pipelines | Новый CMake/NDK ABI, shaping bridge, UI shell stays | ABI и поддержка двух shaping stacks |
| Qt | Rust core через narrow FFI, база и pipelines | Dart UI, Qt/C++ types, license, Android lifecycle | LGPL/commercial obligations, Qt↔Rust↔Text map |
| Avalonia | Rust core через native library, data/pipelines | Dart UI, C# UI, ownership, text layout under .NET | .NET runtime, Mono/AOT, Android text parity |
| MAUI | Rust core через P/Invoke/native, data/pipelines | Dart UI, XAML/UI state, platform bridge | Platform text/render differences and runtime |
| Uno | Rust core через native, data/pipelines | Dart UI, shared .NET UI, text shell | Native/Skia split and C# runtime |
| CMP | Rust core/store/text/pipelines, Kotlin shell smaller ABI | Dart UI, Flutter bridge, state/render shell | TextLayoutResult/Semantics map and Android-first parity |

Настоящий риск переписывания не сводится к строкам: навигация, state, bookmarks, history, выделение слов, IME, TalkBack, lifecycle, animations, scroll/pinch, images/audio и golden-тесты удаляются вместе с оболочкой.

## Матрица решений

| Критерий | Flutter+Rust | C-stack FFI/Rust | Qt | Avalonia | MAUI/Uno | CMP |
|---|---|---|---|---|---|---|
| Качество BiDi/иврита | Высокое | Очень высокое | Очень высокое | Высокое, нужна проверка niqqud | Platform-dependent | Высокое, platform-native |
| Внешние якоря слов | Native studybible-text | HarfBuzz cluster map | Text/C++ map | Own text/C# map | Сложно на native controls | TextLayoutResult/Semantics map |
| Старые Android | Impeller/fallback | Зависит от native ABI | Реальный QA нужен | NativeAOT помогает | Platform native, runtime risk | API 24+, меньше managed runtime |
| Доступность | Shell + AccessKit | Только если shell реализован | Qt platform/a11y | Avalonia semantics | MAUI native, Uno split | Android semantics native |
| Вес/размер | Flutter engine | Мало; native libs | Средний-большой Qt libs | Средний-большой runtime/AOT | Средний-большой runtime/control | Низкий-средний; Compose libs |
| Лицензия | Flutter/Rust MIT/BSD | MIT/BSD/ICU отдельно | LGPL/commercial | MIT/add-ons | MIT/Apache/Microsoft | Apache/Kotlin |
| Зрелость Android | Высокая | Native API зрелые, bridge ручной | 30+ лет framework | Android целевой и развивающийся | MAUI зрелый, Uno mature | Android native и mature Compose |
| Стоимость входа | Уже запущено | Средняя для ABI | Высокая: license/bridge | Высокая: runtime/AOT/bridge | Высокая: platform split | Средняя-высокая: UI rewrite |
| Потеря при ошибке | Средняя | Средняя | Высокая | Высокая | Высокая | Средняя-высокая |

## Что теряем при ошибке

- Вставка C-stack только ради текста не решает UI, a11y и shell.
- Qt привносит commercial/LGPL lock-in и новый lifecycle.
- Avalonia привносит managed runtime и не доказанное text parity для niqqud.
- MAUI/Uno привносят platform divergence и новый UI stack.
- CMP требует переписать UI, но на Android может улучшить native lifecycle.
- Текущий путь платит за границу Flutter/Rust, но сохраняет Rust и изученную долю UI.

## Финальный вердикт

**C-класс решён, кандидат Qt серьёзен, но расклад не меняется.** Классический stack следует хранить как эталон shaping и резервный native backend; для приложения это не повод переписывать UI.

**CMP — единственный кандидат, который может изменить стоимость на Android.** Он даёт platform-native lifecycle и TalkBack, а Rust остаётся ядром через JNI. Но он не доказал единый shaping parity для desktop/web и требует переписать весь Dart UI.

**Qt в закрытом приложении выглядит мощнее по функционалу, чем Flutter+Rust, но дороже по лицензии и границам.** Он остаётся вариантом для будущего desktop-ядра или смены shell при другом владельце продукта.

Для StudyBible сохраняется: Flutter как оболочка, Rust как логика/текст/база, HarfBuzz/FreeType/ICU как эталон или опциональный backend, а отдельный fallback рендер без переписывания всего приложения.

## Источники первоисточников

- Qt for Android: https://doc.qt.io/qt-6.10/android.html
- Qt licensing: https://www.qt.io/licensing
- Qt text: https://doc.qt.io/qt-6.10/qtquick-text.html
- HarfBuzz: https://harfbuzz.github.io/
- HarfBuzz clusters: https://harfbuzz.github.io/clusters.html
- FreeType: https://freetype.org/freetype2/docs/
- ICU: https://unicode-org.github.io/icu/userguide/
- Android NDK: https://developer.android.com/ndk
- Android accessibility: https://developer.android.com/guide/topics/ui/accessibility
- Avalonia mobile: https://avaloniaui.net/avalonia/mobile
- Avalonia Android docs: https://docs.avaloniaui.net/docs/platform-specific-guides/android
- Avalonia license: https://avaloniaui.net/license
- HarfBuzzSharp Android: https://www.nuget.org/packages/HarfBuzzSharp.NativeAssets.Android
- .NET MAUI Android: https://learn.microsoft.com/dotnet/maui/supported-platforms
- Uno Platform support: https://platform.uno/docs/articles/getting-started/tutorials.html
- Uno license: https://github.com/unoplatform/uno/blob/master/license.txt
- Compose RTL: https://kotlinlang.org/docs/multiplatform/compose-rtl.html
- Compose Android: https://developer.android.com/develop/ui/compose
- Android text layout: https://developer.android.com/guide/topics/text/layout
- bindgen: https://rust-lang.github.io/rust-bindgen/
- cbindgen: https://github.com/mozilla/cbindgen
- cxx: https://cxx.rs/
- autocxx: https://google.github.io/autocxx/
- .NET NativeAOT: https://learn.microsoft.com/dotnet/core/deploying/native-aot/
- csbindgen: https://docs.rs/csbindgen/
