# Карта рендер-стека для StudyBible

**Статус:** исследовательский отчёт, 2026-12-16.
**Граница задачи:** рендерер, shell-слой и GPU/CPU-фолбэк; layout и шейпинг рассмотрены только как интерфейс к ним. Основная рамка — принятый [ADR 0021](../adr/0021-gpui-ui-track.md): Rust-композиция и текстовые позиции принадлежат приложению, shell заменяемый, `studybible-text` остаётся платформенно независимой библиотекой.

## Метод и граница достоверности

Факты проверены по официальным репозиториям/документации и crates.io на 2026-12-16. Android Distribution Dashboard — выборка активных устройств API 23+ за 28 дней, заканчивающихся 24 ноября 2025 года. Это не замер FPS конкретного StudyBible: замеров нативного контура пока нет, поэтому цифры ниже — расчётный потолок и честная инженерная оценка.

## Главная развилка

Совместить «максимально быстро на новых» и «работает на старых» можно только через два автономных backend-а или CPU-фолбэк. Универсального растеризатора без потери требований не существует:

| Вариант | Новые Android (GL/Vulkan) | Старые Android | Текст читалки 60 fps | APK/интеграция | Вердикт |
|---|---|---|---|---|---|
| Flutter + Impeller, затем texture | Уже есть | Impeller → GLES fallback; слабые/старые медленнее | Измерено хорошо на тексте, но это не кадровая гарантия | Уже в проекте | Правильный мост и контрольный baseline |
| Skia standalone | Vulkan/GLES/CPU | GLES/CPU или система; шире Vulkan | Скорее всего достаточно; без Skia-параграфа layout остаётся нашим | Очень тяжёлая сборка и 3–8 MiB native на ABI/фичи | Не запрещён, но платит за закрытый стек без его главной пользы |
| Vello CPU | Не нужен GPU | Практически всё | 1080p вероятно приемлемо при dirty-region, но Android-бенчмарк отсутствует | Средняя интеграция в Rust | Лучшая чистая Rust-альтернатива CPU-фолбэку; пока CPU версия зрелее GPU |
| Vello GPU sparse strips | Широкий GLES/GL + Vulkan через wgpu/WebGL2, без compute | Через GLES; старые Vulkan не нужны | Перспективно для сложной сцены; для типовой страницы не доказано быстрее CPU | Средне-высокая, pre-production API | Совместим с гибридом, но не ставить сейчас на production-ядро |
| tiny-skia CPU | Не нужен GPU | Везде с рабочими SIMD/CPU | Диапазон хороший для кэша глифов и частичной перерисовки; full-frame осторожно | Малый binary + простая сборка | Годен как реальный fallback, не как GPU-векторный движок |
| femtovg + GLES/WGPU | GLES2-класс и WGPU | Практически все GLES ES2/GLES2 или CPU вне GPU | Хорошо для UI; текстовый pipeline чужой/ограниченный | Средняя интеграция | Практичный минималистичный GPU, но не решает StudyBible-текст полностью |
| WGPU напрямую | Vulkan/Vulkan→GLES | GLES 3.0+; ES2 требует отдельного backend-а | Перспективно, но собственный рендер всё ещё пишем | Высокая | Хороший межплатформенный thin substrate, не готовый UI |
| Raw Vulkan/GLES | Максимальная новая производительность | Vulkan: нет; GLES: почти всё | Максимальный контроль, не бесплатная скорость | Очень высокая/долгая поддержка | Для чтения оверинжиниринг |
| Impeller standalone | Только внутри Flutter Engine | Нельзя отделить от shell | Не используется вне Flutter как публичный API | Нет отдельной бинарной опции | Исключён архитектурно |

## 1. Skia standalone (`skia-safe`)

**Статус 2026:** `skia-safe` актуален, безопасные привязки к C++ Skia, поддерживает CPU, OpenGL ES, Vulkan и experimental Graphite/wgpu. Android cross-build документирован для `aarch64-linux-android` и `x86_64-linux-android`, в README указывается API level 26; для старых минимальных API нужна отдельная проверка toolchain/prebuilt binaries. **Бинарь:** пакет/исходник скромный, однако Skia — монолитный C++ графический стек; для RN Skia App Bundle отмечает примерно 4 MiB на arm64-доставку плюс оверхед всех ABI в APK. Для Rust-native точного замера нет: это 3–8 MiB native на ABI/набор feature без Flutter-шелла, а ICU/textlayout/filter/Skottie могут резко поднять final size.

**Хорошее:** зрелость, quality, шейпинг/декадирование/фильтры/анимации в одном API, поддержка CPU/GPU, PDF/SVG/Lottie, аварийный контроль и опыт команд. Это сильный универсальный контентный рендерер.

**Плохое для заказчика:** Flutter уже владеет Skia/Impeller и shell-проблемами, но standalone API не избавляет от нашего tier composer: `SkParagraph` остаётся неподходящим абзацным моделям. Далее придётся своими руками создать Android lifecycle/surface/input/a11y/IME/text selection и texture/compositor contract. Смерженный шейпер/растеризатор платформы не гарантирует parity с нашим harfrust/единой растеризацией. «Путь на все платформы» не означает «путь к нашим позициям глифов».

**Решение при ошибке:** взаимозаменяемость выше среднего как библиотека изолированного renderer boundary. Но уход стоит не в «замену строки импорта», а в перенос surface/lifecycle/selection/a11y и повторную проверку glyph cache. Держать Skia и маленький собственный compositor одновременно может быть дороже, чем перейти на FemtovG/Vello.

## 2. Vello + wgpu

2026-карта Vello разделилась:

- `vello`/`research` — compute-centric, alpha, требует GPU compute; не база для старых Android.
- `vello_gpu` — CPU preprocessing + GPU fine-rasterization/compositing через native wgpu или WebGL2, **без compute shaders**; intended primary GPU renderer, API/feature parity развиваются.
- `vello_cpu` — CPU Sparse Strips, SIMD/multithreading, overall mature, no GPU, no_std/soft fallback.
- `glifo` — общая поддержка glyph-run для CPU/GPU Sparse Strips; не подразумевает шейпинг by itself.

Официальный README 2026 называет original `vello` alpha и указывает Android example через cargo-apk. Для Sparse Strips релиз написан как начальный эксперимент, API stability не гарантируется. **Vulkan:** используется только если renderer/device через wgpu имеет Vulkan; старый Vulkan 1.0 не означает compute shader. На Android GLES/Vulkan ниже см. матрицу.

**Синергия с parley:** положительная только в уровне шейпинга/layout: parley не берёт tier composer. С `cosmic-text` конфликтa нет, но это лишний conversion boundary: ADR уже выбирает own tier composer над готовым shaper/layout run. Более комплементарна связка harfrust→`studybible-text`→Vello scene.

**Гибрид:** рабочая схема — `vello_gpu` для capable devices, `vello_cpu` для devices без GPU либо известного плохого драйвера; в современной Android используйте GLES через wgpu как fallback до уровня driver capability. Полностью универсальный «быстро все старые» всё равно нет: CPU fallback не ускорит сложный huge scene так же, как GPU. Для текстовой страницы с dirty-region он может быть достаточен.

**Риск:** новизна API выше Skia/FemtovG, гибрид = две реализации/две pipelines snapshots/asset parity. Но это взаимозаменяемый Rust-render boundary без монолитного закрытого layout-слоя.

## 3. `tiny-skia` / чистый CPU

`tiny-skia` 0.12.0, февраль 2026; MSRV старый, CPU-only subset Skia, bitmap/paths/gradients/clip/PNG, **нет текста и многих resource/caching/filter возможностей**. AArch64 NEON, SIMD; крупные кривые лучше на CPU, чем гибрид примеров. Официальная оценка автора: 20–100% медленнее Skia CPU на x86 и 100–300% медленнее ARM в старых бенчмарках. tiny-skia benchmark не является Android 2026 validation.

**Порядок цифр для чтения:** RGBA32 backbuffer 1920×1080 = 2.073 MP и 8.294 MB. Full redraw с одним чтением и одной записью даёт 16–33 MB transfer на кадр в зависимости от пути композитора. При 60 Hz это 0.99–1.99 GB/s только для clear/writeback 1080p. 2560×1440 = 3.686 MP и 14.745 MB; при 60 Hz один backbuffer pass — 885 MB/s, а read-modify-write может дать несколько гигабайт в секунду. На реальном телефоне backbuffer может быть в другом разрешении или иметь MSAA/дополнительные буферы, поэтому цифры — нижний/типовой порядок, не profiling-результат. **Копирование не растрирование; raster, compositing, glyph cache fill и blur may dominate.** На обычной ARM LPDDR4/5 1–10GB/s user bandwidth остается plausible, но 60fps must be cache/dirty region, not whole atlas blitting.

Для чтения: типичный 1080p viewport с 100–300 glyph runs, 1–2KB of glyphs per line; 50–100 visible lines? Old devices must not redraw every paragraph. Dirty-region: visible glyph quads come from cached atlas; CPU copies whole backbuffer only if present; small UI and text changes can redraw strip. Предположительно 60 fps на средней платформе при 1080p dirty-region and cached text/none at 60fps. На слабом/1–2FPS пейджер может быть 60Hz but scroll no GPU can jank with reflow. Справедливый вывод: CPU может хватить, но подтвердить только real trace на 4 devices.

**Бинарь:** официальное описание `tiny-skia` ≈200 KiB к бинарю, но не включает glyph backend, our compositor, PNG decoder. Для 32/64 ABI overhead minor.

**Ограничение:** он не текстовый rasterizer и не full 2D text pipeline. Для текстов нужны FreeType/HarfRust+atlas/вызывающий glyph cache; tiny-skia рисует загруженные pixmaps/paths. Это хорошая картинка/2D primitive fallback для уже готового glyph atlas.

## 4. FemtoVG + GLES2-класс

`femtovg` 0.29.1 в декабре 2026 — 1.5 MiB package metadata, MSRV около 1.92; 0.25.1 был 11K SLoC и 285 KiB package; Android path основан на OpenGL ES 2 backend; есть WGPU backend. Библиотека NanoVG-style, mature enough for Slint and UI apps. Текст filling/shaping/alignment, ближайший font match, glyph cache partly built-in, но no full public model of word anchors. `Slint` использует femtovg и GPU, а при low GLES falls back software depending build/config.

**Покрытие:** ES2 is virtually universal on 2014+ Android. Official Android dashboard does not list ES2, but Google notes ~95% ES3.0+; ES2 remains a compatibility fallback. **No compute.** If using WGPU with GLES backend, minimum Android is GLES3.0 according to wgpu docs, not ES2. Thus raw femtovg GLES2 backend gives broadest GPU fallback; femtovg-wgpu narrows it.

**Скорость:** better than CPU for vector/UI; text quality and scroll are likely okay as quads/atlas, but this crate is a renderer not compositor. If we place custom per-glyph quads and draw from own atlas, it becomes useful. It does not solve selection, IME/a11y.

**Ограничения:** no custom shaders, no 3D transforms; internal text shaping nearest font match may diverge from our one-shaper model, so text should bypass it and draw own atlas. GPU fallbacks and EGL context setup are shell work.

## 5. WGPU напрямую / raw Vulkan / raw GLES

**WGPU:** safe cross-API, 31.0.1 2026-12-05, MSRV 1.87, Vulkan/Metal/DX12/GLES3/WebGL2/WebGPU. Android native Vulkan and GLES backend. It is a substrate, not a vector renderer. Own 2D pipeline requires: scene recording, atlasing, batching, glyph quad shader, clipping/scissor/paths, SDF/MSAA, image upload/compression, frame pacing, resize, surface, lifecycle. WGPU cuts Vulkan/GLES API duplication but not product engineering.

**Raw Vulkan:** maximum control and newest GPU; Android 7+ API 24, but 8.85% all dashboard devices have no Vulkan and 3.82% only 1.0.3; 1.1:60.52%, 1.3:26.22%, 1.4:0.59%. For new 64-bit Android 10+, Vulkan 1.1 baseline. Vulkan old devices can have missing extensions, poor drivers, crashes. `VK_KHR_android_surface`/swapchain mandatory baseline; not a reason to abandon.

**Raw GLES:** ES2 for minimum; ES3 for modern feature set. WGPU GLES backend is ES3.0+/WebGL2. Raw ES2 has broad compatibility but less features. It is a mature fallback not a competitive future tier.

**Стоимость собственного рендера:** работа не в неделю, а по минимуму 4–10 человеко-недель для one 2D backend under our compositor, плюс 8–20 на texture shell/lifecycle/input/a11y and hardening. GPU+GLES fallback doubles shader/feature testing. Raw Vulkan alone approximately 2–6 months for stable scroll, then 6–18 months for full editor/zoom/video/curves depending scope. Труд не пропорционален цене binary; CPU/GLES/GPU compatibility dominates cost.

**Взаимозаменяемость:** low below renderer boundary if scene API and surface contract are insulated. High above: keep `studybible-text` `PositionedGlyph` + `RenderScene` independent of backend. Vello/FemtovG/Skia/tiny-skia share the scene but not APIs; migrate after a 2-week adapter benchmark.

## 6. Impeller

Impeller нельзя отделить от Flutter Engine. Official FAQ confirms it is compiled into engine, no public symbols, text layout/shaping via SkParagraph, image decode via Skia codecs. Binary overhead historically ~100 KiB per architecture for precompiled shaders, not the whole cost of engine. In 2026 Flutter 3.50 continues Impeller by architecture, Android tries Vulkan and falls back GLES. **Impeller is our immediate baseline, not standalone option.** It is a reason to stay in Flutter until CustomPainter measured ceiling, per ADR stage 2b, and not a reason to enter Flutter Engine fork.

## 7. Что рисует final pixels на Android

От render API до стекла:

- `android-activity` 0.6 + winit 0.30: NativeActivity or GameActivity. NativeActivity simpler, but poor IME; GameActivity gives AppCompat/IME GameTextInput and is better for StudyBible.
- Thin Rust native can own `ANativeWindow`/Surface, but wrapping arbitrary `GLSurfaceView`/`SurfaceView` into winit is unsupported. For custom host, use NativeActivity/GameActivity/native window, one `Surface`/`SurfaceTexture` or Android View tree if embedding.
- `SurfaceView`: separate composition surface; low-latency, own EGL/Vulkan swapchain, but transparent nesting and accessibility require bridging. `GLSurfaceView`: EGL context/thread/renderer lifecycle only; for GLES. Vulkan: `VulkanSurface` (`VkSurfaceKHR`) + `ANativeWindow` + swapchain; for WGPU or raw Vulkan. Flutter custom texture/PlatformView is a separate embedder contract.
- Android compositor (SurfaceFlinger) blends app Surface, view hierarchy and overlays. App GPU does not own final screen pixels in isolation. H.264/video/HW overlays, HDR, display edge and VSYNC add compositing latency.
- AHardwareBuffer supports EGL and Vulkan; useful for zero-copy image/video/textures; not a renderer itself.
- Frame pacing: `Choreographer`/VSYNC in Java/Kotlin or native sync in shell. Avoid both app loop and OS composer draw timing. Triple buffering plus immutable frame budgets is required.

**Conclusion shell:** shell choice affects 30% of migration: lifecycle, permissions, IME, accessibility, audio, font assets and route to Surface. A renderer library alone does not solve host.

## 8. Картинки, аудио, доступность

- **Картинки:** orthogonal to renderer. `image` 2026 supports AVIF/BMP/DDS/EXR/GIF/HDR/ICO/JPEG/PNG/TIFF/WebP default and plugins. `zune-jpeg`/decoders may isolate format and be faster/memory tuned. Upload to RGBA GPU, mipmap/resize in worker, cache tiles. Decode CPU/memory; renderer just samples a texture.
- **Аудио:** `oboe-rs` is Rust binding to Android Oboe, API 16+ scope, AAudio/OpenSL fallback, static/prebuilt libraries. Independent of final pixels. Playback/audio focus/TTS/permissions remain shell/platform code. Desktop: rodio/cpal/SAPI/AVSpeech separately, adapter boundary.
- **Accessibility:** `accesskit` and `accesskit_android` 0.25.2/0.9.1 at 2026-10-25 expose Android AccessibilityNodeInfo. Adapter does not provide every role; custom glyph/word layer needs stable `glyph→token` map and semantic nodes. It is independent of GPU, but must be designed with composer now.

## Статистика Android и практический coverage

Android Distribution Dashboard, 2025-11-24 (API 23+; 28 дней): handheld all devices. Vulkan: none 7.37%, 1.0.3 3.86%, 1.1 62.09%, 1.3 26.01%, 1.4 0.67%. All: none 8.85%, 1.0.3 3.82%, 1.1 60.52%, 1.3 26.22%, 1.4 0.59%. Android baseline profile: AVP2025 80.1%, 2022 86.5%, 2021 95.5%. These are dashboard coverage, not GPU performance. Google requires 64-bit Android 10+ Vulkan 1.1; older Vulkan drivers remain unstable and can lack features/extensions.

For old devices, the safe platform decision is not «Vulkan only with minimum API 29», but «capability probe plus GLES/CPU fallback». It reaches ~91–92% Vulkan/GLES but cannot guarantee 60 fps: 8.85% Vulkan none still has GLES/CPU. GLES ES2 coverage is effectively universal for real old phones but lower than ES3 for new features.

## Что не проверено

- No Android trace on PKJ110 or OPPO/Samsung/Mediatek low-end for `tiny-skia`, Vello CPU/GPU or femtovg.
- No real APK size AAB/ABI split for rust-skia standalone vs Vello vs femtovg/tiny-skia.
- No 60fps benchmark over 1080p/1440p, low RAM and thermal throttling, with real studybible layout and 10k+ glyph cache.
- No APK test under GLES2 only, Vulkan 1.0.3 driver, GLES fallthrough and ANGLE.
- No actual GPU memory, swapchain, SurfaceView/View hierarchy or HWC latency trace.
- No text parity/golden test for Vello CPU vs GPU and femtovg; only layout positions, not final pixels.
- No image/video/audio end-to-end latency test.
- No screen-reader TalkBack test, dynamic font-size/magnification/contrast test.
- No desktop test; Windows/Linux/macOS/Wayland/X11 capabilities can differ by backend.
- No A/B of dirty-region vs full-frame, and no thermal/CPU quota tests.

## Финальный вердикт

**Для StudyBible сейчас не выбирать raw Vulkan и не ставить Vello compute как обязательный backend.** Блокирующие критерии пока не renderer speed, а текстовый compositor, selection/a11y/IME и Android shell.

Рекомендованный path:

1. **Сохранить ADR/CustomPainter gate.** Flutter Impeller/Skia remains baseline while measuring real app scroll and layout. If p95 frame is stable and no glyph ceiling, do not migrate.
2. **Первыми готовить renderer boundary.** Scene API `visible runs + positioned quads + image quads + clip/dirty regions`, independent of backend. Keep a11y token map and no SkParagraph positions in the render boundary.
3. **Prototype after baseline: Vello CPU + tiny-skia as fallback.** Vello CPU and tiny-skia are the honest «works old/cheap» tier. tiny-skia for only 2D primitives/bitmap and no text, Vello CPU for shared scene quality; do not buy GPU-only for old phones.
4. **Vello GPU/femtovg GLES as second tier for capable devices.** Vello GPU sparse strips is the first Rust choice for broad GPU, but keep it behind backend capability and benchmark before marking it production. FemtoVG is simpler for UI primitives and GLES2, yet text must remain own glyph quads; no need for an opaque FemtoVG font match.
5. **WGPU only at shell/compositor boundary, not as «отдельный UI framework».** It provides Vulkan/GLES portability and future desktop. Raw Vulkan/GLES only if trace proves WGPU overhead. Impeller standalone is not an option.

**Verdict phrase:** universal fastest is not achievable. For this app, the optimal trade is **Flutter/CustomPainter now → own glyph compositor later, with CPU fallback plus WGPU/Vello GPU on capable devices**. Reversibility is high if `studybible-text` owns positions and scene primitives; reversibility becomes low if shell, glyph cache and UI are coupled to one renderer.
