# Исследование: полная замена стека StudyBible

Дата: 2026-12-16. Статус: исследование, без кода. Метод: обзор первоисточников (официальные доки, репозитории, issue-трекеры). Цифры приведены только там, где есть источник; где данных нет — это сказано прямо.

## 0. Контекст продукта и критерии

StudyBible — читалка Библии: длинный текст, подстрочный перевод (interlinear) с ивритом (с никудом) и греческим, выделение слов, лупа, темы, полный офлайн. Текущий стек: оболочка Flutter + Rust-движок `studybible-text` (cosmic-text/harfrust): Rust считает вёрстку, оболочка рисует. Достигнуто: ~109 fps скролла главы на PKJ110 (raster avg ~2 мс), hit-test микросекунды, шейпинг-паритет harfrust↔Skia в пределах 0.5%.

Жёсткие требования (меряем по ним всех):

1. **A11y**: TalkBack на Android и скринридеры десктопа — функция продукта, не опция.
2. **Текст**: точный контроль вёрстки — мы сами решаем, где какой глиф (или движок позволяет подменить/интегрировать свою вёрстку).
3. **Детерминированный рендер**: одинаковый шейпинг на всех устройствах; WebView исключён принципиально.
4. **Платформы**: Android (включая старые, желательно API 23+/Android 6), десктоп Linux/Windows/macOS хотя бы перспективно.
5. **60+ fps** на средних телефонах.
6. **Разумный вес** приложения.
7. **Лицензия**: совместимая с бесплатным и коммерческим распространением. GPLv3 на компонент оболочки — проблема.
8. **Зрелость/живость**: релизы и коммиты 2025–2026, коммерческая перспектива.

Проверяется **полная замена стека** — не перенос Rust-движка в новую оболочку как «частичная» миграция, а стек целиком. Тем не менее для каждого кандидата оценивается и вариант «свой текстовый движок на этом стеке», потому что требование (2) почти нигде не выполняется из коробки.

---

## 1. C++-стеки

### 1.1 Qt 6 / QML

- Живость: активнейшая. Qt 6.10 вышел в 2025 с поддержкой Android 15/16, улучшениями accessibility; Android поддерживается с API 23+ (Android 6) — точное совпадение с нашим минимумом. ([opennet по релизу 6.10](https://opennet.ru/opennews/art.shtml?num=64021))
- Доступность: в Qt/QML есть зрелый стек `Accessible.*` (name/role/description), приложения Qt под Android видны TalkBack; есть типовые проблемы со сложными списками ([пример на форуме Qt](https://forum.qt.io/topic/102621/android-how-to-make-listview-accessible-for-talkback)) — но инфраструктура есть и работает. На десктопе Qt доступность исторически зрелая (UIA/AT-SPI/NSAccessibility).
- Контроль текста: сильный. `QTextLayout::glyphRuns` с флагами `RetrieveGlyphIndexes/RetrieveGlyphPositions` (с Qt 6.5) отдаёт глифы и позиции — можно строить свой рендер поверх готовой вёрстки или переупорядочивать глифы вручную ([doc.qt.io/qt-6/qtextlayout](https://doc.qt.io/qt-6/qtextlayout.html), [обсуждение в qt-interest](https://lists.qt-project.org/pipermail/interest/2024-December/040069.html)). Шейпинг — HarfBuzz внутри Qt, детерминирован на всех платформах.
- Вес: тяжёлый — QtQuick-приложение под Android тянет десятки МБ рантайма (точных свежих цифр в первоисточниках не нашли; порядок известен по отраслевым обзорам, но не верифицирован нами — честно: «нет данных»).
- **Лицензия — главный блокер.** LGPLv3+GPLv2 или коммерческая. Под Android официальная позиция Qt: динамическая линковка допустима для закрытых приложений ([Qt Wiki: Licensing talk about mobile platforms](https://wiki.qt.io/Licensing-talk-about-mobile-platforms)), но LGPLv3 требует возможности перелинковки пользователем, что в модели APK/AAB юридически шатко; консенсус отрасли — «динамически линкуй или покупай коммерческую» ([разбор](https://stackware.co.uk/insights/qt-licensing-lgpl-vs-commercial), [сводная таблица](https://gist.github.com/MangaD/2964d01225ac52b18756bd7e913d2968)). Коммерческая — seat license, для малого проекта неподъёмная. Для бесплатного распространения LGPL-вариант формально возможен (динамическая линковка, предоставление исходников Qt), но это постоянная юридическая нагрузка.
- Цена миграции: полная переписка UI и движка (C++), шейпинг-слой придётся строить поверх QTextLayout или тащить свой HarfBuzz — Rust-код не переиспользуется напрямую (FFI возможен, но тогда это уже не полная замена).
- **Вердикт: под вопросом.** Технически самый сильный C++-кандидат (текст + a11y + платформы), но лицензионная модель для мобильного распространения — системный риск. Если бы не лицензия — прямой соперник.

### 1.2 JUCE

- Живость: жив, релизы идут; ориентирован на аудио, не на текстовые приложения.
- Доступность: AccessibilityHandler существует, но покрытие — в первую очередь десктоп; доказательств зрелой работы TalkBack под Android в первоисточниках не найдено.
- Текст: вёрстка примитивная, сложные письменности и никуд/интерлинеар — всё своими руками.
- Лицензия: GPLv3 **или коммерческая** — жёсткий блокер для бесплатного распространения без открытия кода ([обсуждение модели](https://news.ycombinator.com/item?id=35261840)).
- **Вердикт: не подходит.** Лицензия + непрофильный текстовый стек.

### 1.3 wxWidgets / wxQt

- Живость: жив (3.2.x/3.3.x в 2026, [wikipedia-сводка](https://en.wikipedia.org/wiki/WxWidgets)).
- Платформы: **Android отсутствует** — нативные порты Windows/macOS/Linux, встраиваемые в разработке. wxQt — это бэкенд wx поверх Qt (тот же Qt-лицензионный вопрос + отсутствие мобильной цели).
- Лицензия: wxWindows Licence — отличная (L-GPL с исключением для бинарной линковки, бесплатно коммерчески, [wxwidgets.org/about](https://wxwidgets.org/about)).
- **Вердикт: не подходит.** Нет Android как платформы — стек неполон по определению задачи.

### 1.4 Самописный UI поверх SDL/Skia/wgpu («как в играх»)

- Это не готовый стек, а паттерн: SDL3/winit-аналог для окон и ввода + Skia/wgpu для рендера + свой retained/immediate UI + свой текстовый движок (HarfBuzz/FreeType или перенос нашего Rust-движка через FFI).
- Что даёт: абсолютный контроль вёрстки и рендера, идентичность пикселей на всех платформах, минимальный вес (нет чужого рантайма), производительность потолком не ограничена.
- Что стоит: **всю платформенную инфраструктуру пишем сами** — и самое дорогое в ней не виджеты, а:
  - доступность: дерево `AccessibilityNodeInfo` на Android (виртуальные view поверх одного SurfaceView), UIA на Windows, AT-SPI на Linux, NSAccessibility на macOS. В Rust-мире это решает AccessKit, но он pre-1.0 и его Android-адаптер покрывает не все роли/действия — см. §5.3. В C++ готового аналога нет вообще — писать JNI-интеграцию руками;
  - ввод текста/IME, буфер обмена, скролл-физика, жесты, клавиатурная навигация, тултипы, окна, safe-area, повороты, жизненный цикл Android;
  - тестовая матрица GPU-стеков на старых устройствах (GLES2/3-потолок на Android 6).
- Оценка цены: это месяцы работы на инфраструктуру до первой строчки продуктового UI; при этом текстовый движок у нас уже есть — экономия по сравнению с текущим стеком не возникает, потому что Flutter уже даёт окно/ввод/скролл/семантику бесплатно.
- **Вердикт: не подходит как замена.** Это строго более дорогая версия того, что у нас уже есть (Flutter уже делает 80% этой инфраструктуры). Вариант имеет смысл только если Flutter убрать по идеологическим причинам — но продуктовых причин для этого нет: достигнутые 109 fps доказывают, что узкое место не в оболочке.

### 1.5 Dear ImGui / Nuklear (immediate mode)

- Живость: ImGui жив очень активно (v1.92–1.93, 2025–2026, MIT, бэкенды SDL/Android есть, [зеркало-описание](https://git.eden-emu.dev/zheng151413/imgui)).
- Доступность: **отсутствует по архитектуре.** Immediate mode не строит retained-дерева, из которого можно дёшево сгенерировать accessibility tree; серьёзной a11y-поддержки нет и не планируется.
- Текст: шейпинг сложных письменностей (иврит+никуд) в ImGui слабый, интерлинеар с двухъярусной вёрсткой — ручная работа поверх непрофильного инструмента. Для читалки, где текст — 95% экрана, immediate mode ещё и заставляет пересоздавать layout каждый кадр (можно кэшировать, но это уже не immediate-подход).
- **Вердикт: не подходит.** A11y-блокер неустраним в рамках модели.

### 1.6 Ultralight / Sciter

- Ultralight: проприетарный, бесплатен коммерчески только для компаний с оборотом < $100k/год; **доступности нет — подтверждено автором** ([HN-тред](https://news.ycombinator.com/item?id=24302553)). Android не является первоклассной целью.
- Sciter: проприетарный, десктоп-центричный (Windows/macOS/Linux), Android — только «по запросу» в дорогих тарифах, готовых бинарей нет даже у лицензиатов базовых планов ([форум sciter](https://sciter.com/forums/topic/sciter-for-android), [цены](https://sciter.com/prices)). Свой HTML/CSS-подмножество — шейпинг свой, но закрытый и не подменяемый.
- **Вердикт: не подходит.** Проприетарность + отсутствие/незрелость a11y + туманный Android.

---

## 2. C#-стеки

### 2.1 .NET MAUI

- Живость: жив, активные релизы .NET 9/10.
- Платформы: Android 5.0+ (API 21), iOS, macOS (Catalyst), Windows; **Linux официально нет** ([supported-platforms.md](https://github.com/dotnet/docs-maui/blob/main/docs/supported-platforms.md)).
- Доступность: нативные View на Android — TalkBack работает через штатный `contentDescription`/семантику, это самый «нативный» a11y из всех кроссплатформ ([гайд 2026](https://mobiletechlead.com/article/building-accessible-dotnet-maui-apps-semanticproperties-screen-readers-wcag-compliance)); но есть капли: `SemanticProperties.Description` на Entry ломает TalkBack-анонсы действий и т.п.
- Контроль текста: слабое место. Рендер текста нативный (Android — Minikin системный), шейпинг отдан платформе; своя вёрстка только через кастомные View/handler на каждой платформе — то есть текстовый движок писать по сути заново, и единообразия рендера между платформами нет (каждая рисует своим системным шейпером).
- **Вердикт: не подходит.** Нет Linux-десктопа + нет контроля вёрстки/единообразия текста. A11y сильна, но два из четырёх жёстких требований провалены.

### 2.2 Avalonia UI

- Живость: очень живая; 12.x в 2026, Android/iOS — официальные таргеты.
- Контроль текста: **лучший после Qt.** Собственный текстовый стек `TextFormatter`/`TextFormatterImpl`/`ShapedTextRun` — публичные точки интеграции: `TextFormatter.FormatLine`, `CreateSymbol`, свои `TextRun` ([API-доки](https://docs.avaloniaui.net/api/avalonia/media/textformatting/textformatter), [разбор архитектуры](https://deepwiki.com/AvaloniaUI/Avalonia/5.4-text-layout-and-rendering)). Шейпинг HarfBuzz-пайплайном внутри Avalonia — детерминирован на всех платформах (Skia везде). Это ровно та модель, что нам нужна: можно подменить/расширить вёрстку, рисуя через DrawOperation/GlyphRun.
- Доступность: **блокер.** На Android интеграция с TalkBack существует (`AvaloniaAccessHelper`), но по состоянию на конец 2026 заведены свежие issue: TalkBack молчит при клавиатурной/D-pad навигации ([#22615](https://github.com/AvaloniaUI/Avalonia/issues/22615)), читает TextBlock внутри кнопки как отдельные остановки с дублями ([#22616](https://github.com/AvaloniaUI/Avalonia/issues/22616)), не пробрасываются HeadingLevel/LiveSetting ([#23142](https://github.com/AvaloniaUI/Avalonia/issues/23142)). То есть база есть и развивается, но зрелой её назвать нельзя; на десктопе ситуация заметно лучше.
- Вес/лицензия: MIT — идеально; вес умеренный (Skia в комплекте).
- **Вердикт: под вопросом — самый сильный соперник №2.** Текстовая модель почти идеальна для интерлинеара, лицензия чистая. Блокер один, но жёсткий: a11y на Android в состоянии активной стройки. Стоит трекать: если issues закроют, Avalonia станет реальной альтернативой.

### 2.3 Uno Platform

- Живость: жива, Skia-рендер на всех платформах.
- Доступность: в официальной матрице прямо: **Android/TalkBack — WIP** ([platform.uno/docs accessibility](https://platform.uno/docs/articles/features/accessibility/index.html)). Десктоп/веб — готово.
- Текст: Skia/HarfBuzz, контроль есть, но менее прямой, чем у Avalonia (модель WinUI).
- **Вердикт: не подходит (сейчас).** Пока TalkBack — официально WIP, продуктовое требование провалено; пересмотреть при смене статуса.

### 2.4 Eto.Forms

- Мобильный порт официально «incomplete / in development» (Android через Xamarin.Android), по факту — десктопный фреймворк ([MyGet/README](https://www.myget.org/feed/eto/package/nuget/Eto.Serialization.Xaml)). BSD — хорошая лицензия, но это всё.
- **Вердикт: не подходит.** Android незрелый by design.

### 2.5 Godot на C# — см. раздел игровых движков (§4.1): язык скрипта на вердикт не влияет.

---

## 3. Kotlin / JVM

### 3.1 Compose Multiplatform (моно-стек)

- Живость: iOS stable с 1.8.0 (май 2025), активные релизы вплоть до 1.12.x (сентябрь 2026); production-ready для mobile+desktop по JetBrains ([анонс 1.8.0](https://blog.jetbrains.com/kotlin/2025/05/compose-multiplatform-1-8-0-released-compose-multiplatform-for-ios-is-stable-and-production-ready), [сводка состояния](https://www.highcircl.com/en/blog/compose-multiplatform)).
- Платформы: Android (вся линейка, в т.ч. старые API — Compose работает на API 21+), desktop Windows/macOS/Linux (JVM+Skia), iOS stable. **Единственный кандидат, покрывающий всю целевую матрицу одним фреймворком.**
- Доступность: на Android — это буквально Jetpack Compose, семантика/дерево доступности первоклассные, TalkBack — штатный режим с merged/unmerged tree, custom actions ([developer.android.com/compose/accessibility/semantics](https://developer.android.com/develop/ui/compose/accessibility/semantics)). На десктопе a11y исторически отставала, но к 2026 заявлена работа на Windows (JAWS/NVDA) и macOS ([доки JetBrains по desktop a11y](https://www.jetbrains.com/help/kotlin-multiplatform-dev/compose-desktop-accessibility.html)).
- Контроль текста: есть низкоуровневый `TextMeasurer.measure → TextLayoutResult` и `Canvas.drawText` с произвольным позиционированием ([API](https://composables.com/docs/androidx.compose.ui/ui-text/1.11.0-alpha01/classes/TextMeasurer), [разбор custom rendering](https://segunfamisa.com/posts/exploring-custom-text-rendering-in-compose)). Свой двухъярусный layout делать можно: меряем слова, расставляем сами, рисуем через drawText — архитектурно то же, что мы делаем сейчас во Flutter. **Но шейпинг на Android идёт через системный Minikin, а на desktop/iOS — через bundled Skia/HarfBuzz** — то есть «одинаковый рендер везде» из коробки не гарантирован: на Android шейпинг зависит от версии ОС (на Android 6 Minikin старый!). Для детерминизма пришлось бы встраивать HarfBuzz через JNI и шейпить самим — это выполнимо, но это и есть переписывание studybible-text на Kotlin/нативный интероп.
- Вес: APK ~19 MB с CMP-рантаймом ([замер](https://www.youtube.com/watch?v=egGfnBsE5u0)) — сопоставимо с Flutter. Desktop-бандл с JVM 70–100 MB — тяжеловат, но терпимо для десктопа.
- Лицензия: Apache-2.0 — идеально.
- Цена миграции: переписывается всё — и UI, и (для детерминизма) шейпинг-слой. Rust-код не переиспользуется (хотя Kotlin/Native+Rust-FFI возможен — но тогда это опять «не полная замена»).
- **Вердикт: подходит технически — самый сильный соперник №1.** Единственный моно-стек с нативно-зрелым TalkBack, чистой лицензией и полной матрицей платформ. Два честных «но»: (а) детерминизм шейпинга на старых Android требует встраивания своего HarfBuzz — а это означает переписывание текстового движка, который уже есть и отлажен; (б) десктопная a11y моложе мобильной. По совокупности это единственный стек, который мы рекомендуем держать в шорт-листе и мерить прототипом, если когда-либо возникнет реальная причина уходить с Flutter.

### 3.2 JavaFX / Gluon (JVM)

- Живость: OpenJFX развивается (JavaFX 26/27 в 2026), Gluon выпускает mobile SDK; но мобильный путь — коммерчески-зависимый, узкая ниша ([Gluon news](https://gluonhq.com/news)).
- A11y: есть на десктопе (JEP 204); доказательств рабочего TalkBack на Android-сборках нет.
- Текст: шейпинг свой и неплохой, но путь мобильной доставки хрупкий.
- **Вердикт: не подходит.** Мобильный таргет незрелый/коммерческий, a11y на Android недоказана.

### 3.3 Swift / KMM-гибриды

Полного стека «SwiftUI на Android» не существует; Swift как кросс-платформенный UI-язык вне Apple-экосистемы в 2026 не взлетел (Swift Android workgroup существует, но UI-стека нет). **Вердикт: не подходит — стека нет.**

---

## 4. Игровые движки как оболочка читалки

### 4.1 Godot 4 (GDScript или C#)

- Живость: очень живая, 4.x релизы регулярно; MIT — лучшая лицензия из возможных ([FAQ](https://docs.godotengine.org/en/4.6/about/faq.html)).
- Доступность: **не зрелая.** AccessKit интегрирован для десктопа; на Android TalkBack по состоянию 2026 — тема dev-веток и лабораторных сборок: пользователи в embedded-режиме не могут сфокусировать TalkBack на Godot-нодах и обходятся костылями с Android-TTS-плагином ([форум Godot, 2026](https://forum.godotengine.org/t/european-market-compliance-android-embedded-mode-talkback-on-godot-node-view-is-not-focusable/130058)), даже в 4.8-dev мобильный AccessKit — smoke-test уровня, «measure, don't assume parity» ([разбор](https://gamineai.com/blog/godot-4-8-dev-accesskit-mobile-smoke-first-indie-worksheet-2026)).
- Текст: shaping существует (HarfBuzz внутри TextServer, RTL поддержан), но API — для игрового текста; точную подмену вёрстки интерлинеара делать поверх TextServer тяжело, hit-test по словам — ручной.
- Вес: экспорт ~30+ МБ, производительность хорошая.
- **Вердикт: не подходит.** A11y на Android — незрелая, а для читалки это функция продукта. Плюс цена: весь UI читалки на игровом инструментарии.

### 4.2 Unity

- Доступность: **неожиданно сильная сторона** — Assistive Support API официально поддерживает TalkBack/VoiceOver, Android 8+ ([docs.unity3d.com accessibility](https://docs.unity3d.com/Documentation/Manual/accessibility.html), [mobile-accessibility](https://docs.unity.com/en-us/engine/6000.0/manual/platform-specific/cross-platform-features/mobile-accessibility)).
- Текст: TextMeshPro — свой шейпинг, но контроль вёрстки ограничен уровнем TMP; подменить всю вёрстку под интерлинеар — непрофильная борьба.
- Лицензия/вес: коммерческие условия Unity (runtime fee отменили, но подписки остаются для коммерческого использования сверх порога), вес рантайма большой, Linux-экспорт есть, но читалка на Unity — антипаттерн по весу и энергопотреблению.
- **Вердикт: не подходит.** Единственный игровой движок с доказанным TalkBack, но вес, лицензионная модель и непрофильный текст перевешивают.

### 4.3 Defold

- Живой (1.13–1.14 в 2026), source-available Defold License (производная Apache-2.0, игры свободны, [wikipedia](https://en.wikipedia.org/wiki/Defold)); текст: с 1.12 runtime shaping, RTL из коробки ([H1-2026 summary](https://defold.com/2026/06/30/Defold-H1-2026)).
- Доступность: **отсутствует как тема** — в документации и релизах не нашли ничего про скринридеры.
- **Вердикт: не подходит.** Нет a11y-истории вообще.

---

## 5. Web-технологические и JS-стеки

### 5.1 React Native (+ нативный текст)

- Живость: максимальная; New Architecture (Fabric/TurboModules/JSI) в 2026 — мейнстрим.
- Доступность: нативные View — TalkBack штатный, зрелый.
- Текст: системный шейпинг на каждой платформе — **нарушение требования единообразия.** Вариант «нативный текстовый компонент со своей вёрсткой» = писать Fabric-компонент с C++-shadow node и свой рендер — тогда мы возвращаемся к «пишем текстовый движок сами», только ещё и поверх RN-инфраструктуры. Десктоп: Windows/macOS через Microsoft-форки, **Linux нет**.
- Вес: умеренный; лицензия MIT.
- **Вердикт: не подходит.** Нет Linux-десктопа; контроль вёрстки требует переписывания движка поверх Fabric — двойная цена без выигрыша против текущего стека.

### 5.2 NativeScript

- Живой, доступность документирована (`accessibilityLiveRegion` и т.п. — TalkBack учитывается, [docs.nativescript.org/guide/accessibility](https://docs.nativescript.org/guide/accessibility)); но нет десктопных таргетов вообще, экосистема мала. Текст — нативный платформенный, контроля вёрстки нет.
- **Вердикт: не подходит.** Нет десктопа — стек неполон.

### 5.3 Экзотика и «Flutter-киллеры»

- **Slint.** Самый интересный из «экзотов»: релизы каждые 2–3 месяца (1.15–1.17 в 2026), Android поддержан для Rust и C++ (backend `i-slint-backend-android-activity`, NLnet-грант), лицензия на выбор: GPLv3 / Royalty-Free (бесплатная для проприетарных desktop+mobile+web!) / платная embedded ([разбор экосистемы](https://github.com/GoldStrikeArch/rust-gui-desktop-ecosystem-state/blob/main/report/06-slint.md)). A11y — «in progress» ([сравнение Rust-GUI, дек. 2026](https://www.pistack.xyz/posts/2026-12-10-rust-gui-frameworks-egui-iced-slint-comparison)). Текст — свой рендер, но точки подмены вёрстки мелкие; интерлинеар = кастомный элемент. **Вердикт: под вопросом — соперник №3.** Лицензия и платформы отличные; блокер — незрелая a11y и необходимость строить текстовую вёрстку внутри чужой модели виджетов. Но это Rust-стек — он тянет ту же экосистему, что и наш движок, и его успехи/неудачи с a11y релевантны нам напрямую.
- **Rust-native UI (egui, iced, GPUI, Xilem/Masonry).** Технически «полная замена» тоже: весь стек на Rust. Факты 2026: egui — AccessKit на Windows/macOS через eframe, но Android-адаптер не включается по умолчанию и даже при включении покрывает не все роли/кастомные действия ([issue про accesskit_android](https://github.com/anomalyco/rune/issues/6161), [статус адаптеров](https://github.com/intendednull/buiy/blob/main/docs/prior-art/accesskit/platform-adapters.md): `accesskit_android` 0.7.x pre-1.0, ~26k загрузок против миллионов у десктопных); iced — AccessKit не интегрирован в stable вообще (issue #552 открыт с 2020, PR #3281 закрыт со словами «I'll work on this myself», [разбор](https://github.com/GoldStrikeArch/rust-gui-desktop-ecosystem-state/blob/main/report/01-iced.md)); GPUI — нет Android в официальном списке платформ, RTL-баг открыт с 2024 ([сводка](https://alphasignal.ai/news/zed-spins-off-gpui-0-3-0-as-a-standalone-open-source-rust-ui-framework)). **Вердикт: не подходит.** Это тот же Rust, что у нас, но с худшей a11y, чем даёт Flutter-оболочка сегодня, — и именно поэтому Flutter-оболочка остаётся оправданной.
- **Zig + mach.** Android «planned in future, contributions welcome» ([machengine.org/about/platforms](https://machengine.org/about/platforms)); a11y нет. **Вердикт: не подходит — платформы нет.**
- **Odin.** Свежая Android-сборка появилась (декабрь 2026, [Karl Zylinski](https://www.youtube.com/watch?v=E1SzJyCp5SQ)) — но это уровень «треугольник на OpenGL ES»; ни UI-фреймворка, ни a11y, ни текстового стека. **Вердикт: не подходит.**
- **V-lang UI.** Заявляет Android через собственный immediate `gg`-рендер ([vlang/ui](https://github.com/vlang/ui)) — самописные виджеты без нативной a11y; экосистема игрушечная. **Вердикт: не подходит.**
- **Flutter-форки (Flock и др.).** Форк наследует все плюсы Flutter, но это не «замена стека», а тот же стек с риском сопровождения; форки 2024–2026 не показали самостоятельной жизнеспособности на уровне платформы. **Вердикт: не замена по определению задачи.**
- **Compose HTML / web-target CMP.** Web-таргет CMP — Beta, рендер через Canvas/Wasm; для офлайн-читалки с детерминированным шейпингом это путь через тот же Skia-канвас, но браузерная поставка не нужна продукту. **Вердикт: не рассматриваем как стек.**

---

## 6. Отдельно: «почти весь интерфейс пишем сами» (GPU/SDL/Skia-путь)

Что это даёт:
1. Пиксель-в-пиксель одинаковый рендер везде (свой шейпер, свой растеризатор).
2. Минимальный вес и полный контроль производительности.
3. Независимость от чужих релизных циклов.

Что это стоит (честный счёт):
1. **Доступность — самая дорогая часть.** На Android нужно строить виртуальное дерево `AccessibilityNodeInfo` поверх единственного Surface-слоя, обрабатывать explore-by-touch, gesture-навигацию, actions, announcements, traversal order. В Rust-мире это AccessKit — и даже он на Android pre-1.0 с пробелами (нет custom actions, позиций «N of M», pane titles — [issue](https://github.com/anomalyco/rune/issues/6161)). В C++/Kotlin-мире готовой прослойки нет — всё руками на JNI. Оценка: месяцы только на Android-a11y до продуктового качества, и это работа, которую Flutter уже сделал.
2. Ввод/IME, жесты, скролл-физика, клавиатура, буфер обмена, жизненный цикл, safe-area, повороты, multi-window.
3. Матрица GPU-драйверов старых Android (Android 6–8 — это GLES2/3-зоопарк).
4. Виджеты: кнопки, списки, диалоги, меню — всё своё.

Вывод по паттерну: для приложения, где текст и есть продукт, самописный рендер текста оправдан (мы так уже и делаем внутри Flutter). Самописная **платформенная оболочка** — нет: она заменяет бесплатные 80% инфраструктуры Flutter годами собственной работы без продуктового выигрыша. Именно поэтому ни один «игровой» подход не проходит.

---

## 7. Сводная матрица

Легенда: ✅ соответствует · 🟡 частично/в работе/с оговорками · ❌ провал · ➖ неприменимо. A11y — по состоянию на Android/TalkBack (десктоп отмечен в тексте).

| Стек | Жив 2026 | Android 6+ | A11y/TalkBack | Контроль вёрстки | Детерминир. рендер | Десктоп L/W/M | Вес | Лицензия | Вердикт |
|---|---|---|---|---|---|---|---|---|---|
| Qt6/QML | ✅ | ✅ API23+ | ✅ работает, типовые баги списков | ✅ glyphRuns 6.5+ | ✅ HarfBuzz везде | ✅ | 🟡 тяжёлый | ❌ LGPLv3-ловушка/коммерч. | **Под вопросом** — лицензия |
| JUCE | ✅ | ✅ | 🟡 десктоп-ориентир. | ❌ | 🟡 | ✅ | 🟡 | ❌ GPL/коммерч. | Не подходит |
| wxWidgets/wxQt | ✅ | ❌ нет порта | ➖ | 🟡 | ➖ | ✅ | ✅ | ✅ wxWindows | Не подходит — нет Android |
| Самописный SDL/Skia/wgpu | ➖ | 🟡 руками | ❌ всё с нуля | ✅ полный | ✅ | ✅ руками | ✅ | ✅ | Не подходит — цена без выигрыша |
| Dear ImGui/Nuklear | ✅ | 🟡 бэкенды есть | ❌ архитектурно | 🟡 | ✅ | ✅ | ✅ | ✅ MIT | Не подходит — a11y |
| Ultralight | 🟡 | ❌/🟡 | ❌ подтверждено автором | 🟡 закрытый | ✅ | ✅ | ✅ | ❌ проприетарная | Не подходит |
| Sciter | 🟡 | ❌ только OEM | ❌ нет данных | 🟡 закрытый | ✅ | ✅ | ✅ | ❌ проприетарная | Не подходит |
| .NET MAUI | ✅ | ✅ API21+ | ✅ нативный | ❌ платформенный | ❌ системный шейпер | 🟡 нет Linux | 🟡 | ✅ MIT | Не подходит — Linux/текст |
| **Avalonia** | ✅ | ✅ | ❌ свежие баги TalkBack 2026 | ✅ TextFormatter | ✅ Skia везде | ✅ | 🟡 | ✅ MIT | **Под вопросом — соперник №2** |
| Uno Platform | ✅ | ✅ | ❌ WIP официально | 🟡 | ✅ Skia | ✅ | 🟡 | ✅ Apache | Не подходит сейчас |
| Eto.Forms | 🟡 | ❌ incomplete | ➖ | ❌ | ❌ | ✅ | ✅ | ✅ BSD | Не подходит |
| **Compose MP** | ✅ | ✅ API21+ | ✅ нативный на Android; desktop моложе | ✅ TextMeasurer/drawText | 🟡 Android=Minikin системный! | ✅ | 🟡 ~19MB APK | ✅ Apache-2.0 | **Подходит технически — соперник №1** |
| JavaFX/Gluon | 🟡 | 🟡 коммерч. | ❌ недоказана | 🟡 | 🟡 | ✅ | 🟡 | 🟡 GPL+classpath/коммерч. | Не подходит |
| Swift cross-platform | — | ❌ стека нет | ➖ | ➖ | ➖ | ➖ | ➖ | ➖ | Не подходит |
| React Native | ✅ | ✅ | ✅ нативный | ❌ системный | ❌ | 🟡 нет Linux | 🟡 | ✅ MIT | Не подходит |
| NativeScript | 🟡 | ✅ | 🟡 задокументир. | ❌ | ❌ | ❌ | 🟡 | ✅ MIT | Не подходит — нет десктопа |
| Godot | ✅ | ✅ | ❌ mobile AccessKit smoke-уровень | 🟡 TextServer | ✅ | ✅ | 🟡 | ✅ MIT | Не подходит — a11y |
| Unity | ✅ | ✅ API26+ | ✅ AssistiveSupport | 🟡 TMP | ✅ | ✅ | ❌ тяжёлый | ❌ коммерч. модель | Не подходит — вес/лицензия/текст |
| Defold | ✅ | ✅ | ❌ отсутствует | 🟡 shaping с 1.12 | ✅ | ✅ | ✅ | 🟡 source-available | Не подходит — a11y |
| Slint | ✅ | ✅ | 🟡 in progress | 🟡 кастом-элемент | ✅ | ✅ | ✅ | 🟡 GPL/Royalty-Free/коммерч. | **Под вопросом — соперник №3** |
| egui/iced/GPUI/Xilem (Rust) | 🟡/✅ | 🟡 | ❌ AccessKit-Android pre-1.0 | ✅ свой | ✅ | ✅ | ✅ | ✅ Apache/MIT | Не подходит — a11y хуже, чем во Flutter |
| Zig+mach | 🟡 | ❌ planned | ❌ | ➖ | ✅ | 🟡 | ✅ | ✅ | Не подходит |
| Odin / V-lang | 🟡 | 🟡/❌ игрушечно | ❌ | ➖ | 🟡 | 🟡 | ✅ | ✅ | Не подходит |
| Flutter-форки | 🟡 | ✅ | ✅ | ✅ (как сейчас) | ✅ | ✅ | 🟡 | ✅ BSD | Не замена по определению |
| **Текущий: Flutter+Rust** | ✅ | ✅ | ✅ Semantics нативная | ✅ свой движок | ✅ свой шейпер | ✅ | 🟡 | ✅ BSD/MIT | База для сравнения |

---

## 8. Итог

**Стека, который бьёт Rust+Flutter по всем нашим требованиям одновременно, в мире нет.** Каждый кандидат проваливает минимум одно жёсткое требование, причём чаще всего — то же самое: **зрелая доступность на Android при собственном рендере текста.** Это ровно та комбинация, которую текущий стек уже решает: Flutter даёт нативную семантику TalkBack/скринридеров бесплатно, а Rust-движок даёт то, чего нет ни у одного фреймворка из коробки — полный контроль вёрстки с детерминированным шейпингом.

Топ-3 соперника:

1. **Compose Multiplatform** — единственный технически подходящий моно-стек: нативный TalkBack на Android, Apache-2.0, вся матрица платформ, низкоуровневый текст-API. Его слабое место — шейпинг на Android идёт через системный Minikin (на Android 6 — старый!), то есть для детерминизма пришлось бы переписывать studybible-text на Kotlin+JNI-HarfBuzz. Это реальная цена миграции при нулевом продуктовом выигрыше. Если когда-нибудь появится независимая причина уходить с Flutter — это первый и, по сути, единственный полноценный путь.
2. **Avalonia** — лучшая текстовая архитектура после нашей собственной (TextFormatter/ShapedTextRun), MIT, Skia везде; блокер — Android-TalkBack в состоянии активной стройки (issue #22615/#22616/#23142 конца 2026). Трекать: закроют a11y — станет реальной альтернативой, особенно если приоритет сместится на десктоп.
3. **Qt6/QML** — технически всё есть (и a11y, и glyphRuns, и Android 6+), но лицензионная модель LGPLv3/коммерческая для мобильного распространения — системный юридический риск, который не окупается ничем.

Почётное упоминание: **Slint** — правильная лицензия (Royalty-Free для проприетарных mobile/desktop), Android-порт финансируется, но a11y «in progress», а текстовая модель потребует строить вёрстку внутри чужой виджетной системы.

Практический вывод: миграция с текущего стека не оправдана ни одним кандидатом — все они либо слабее по a11y (Avalonia/Uno/Slint/Rust-native/игровые), либо не дают контроля вёрстки и единообразия шейпинга (MAUI/RN/NativeScript), либо несут лицензионный/весовой штраф без выигрыша (Qt/JUCE/Unity), либо не покрывают платформенную матрицу (wx/Eto/mach/NativeScript). Энергию правильнее тратить внутри текущего стека: он уже доказал 109 fps, микросекундный hit-test и шейпинг-паритет — ни один кандидат не демонстрирует ничего близкого по совокупности.

## Приложение: главные первоисточники

- Qt: [QTextLayout/glyphRuns](https://doc.qt.io/qt-6/qtextlayout.html) · [лицензирование мобильных](https://wiki.qt.io/Licensing-talk-about-mobile-platforms) · [LGPL vs commercial](https://stackware.co.uk/insights/qt-licensing-lgpl-vs-commercial)
- Avalonia: [TextFormatter API](https://docs.avaloniaui.net/api/avalonia/media/textformatting/textformatter) · [TalkBack #22615](https://github.com/AvaloniaUI/Avalonia/issues/22615) · [#22616](https://github.com/AvaloniaUI/Avalonia/issues/22616) · [#23142](https://github.com/AvaloniaUI/Avalonia/issues/23142)
- Uno: [матрица accessibility](https://platform.uno/docs/articles/features/accessibility/index.html)
- Compose MP: [1.8.0 stable iOS](https://blog.jetbrains.com/kotlin/2025/05/compose-multiplatform-1-8-0-released-compose-multiplatform-for-ios-is-stable-and-production-ready) · [semantics/TalkBack](https://developer.android.com/develop/ui/compose/accessibility/semantics) · [desktop a11y](https://www.jetbrains.com/help/kotlin-multiplatform-dev/compose-desktop-accessibility.html) · [TextMeasurer](https://composables.com/docs/androidx.compose.ui/ui-text/1.11.0-alpha01/classes/TextMeasurer)
- MAUI: [supported platforms](https://github.com/dotnet/docs-maui/blob/main/docs/supported-platforms.md)
- Unity: [accessibility](https://docs.unity3d.com/Documentation/Manual/accessibility.html) · Godot: [FAQ/лицензия](https://docs.godotengine.org/en/4.6/about/faq.html) · [TalkBack-форум](https://forum.godotengine.org/t/european-market-compliance-android-embedded-mode-talkback-on-godot-node-view-is-not-focusable/130058)
- AccessKit/Rust-native: [статус адаптеров](https://github.com/intendednull/buiy/blob/main/docs/prior-art/accesskit/platform-adapters.md) · [iced a11y разбор](https://github.com/GoldStrikeArch/rust-gui-desktop-ecosystem-state/blob/main/report/01-iced.md) · [rust-gui сравнение 12/2026](https://www.pistack.xyz/posts/2026-12-10-rust-gui-frameworks-egui-iced-slint-comparison)
- Slint: [разбор лицензий и портов](https://github.com/GoldStrikeArch/rust-gui-desktop-ecosystem-state/blob/main/report/06-slint.md)
- Defold: [H1-2026](https://defold.com/2026/06/30/Defold-H1-2026) · mach: [platforms](https://machengine.org/about/platforms) · Ultralight: [HN про a11y](https://news.ycombinator.com/item?id=24302553) · Sciter: [цены](https://sciter.com/prices) · [Android-форум](https://sciter.com/forums/topic/sciter-for-android)
