# AwAUI — карта кодовой базы (разведка для миграции)

Дата: 2026-12-18. Источник: `/home/ged300/StudyBible/.empryo/tmp/awaui-lab/AwAUI` (клон с нашими патчами, ~481k строк C# в `src/`).

AwAUI — собственный кроссплатформенный UI-фреймворк на C#/.NET (net10.0/net11.0, NativeAOT-совместимый). Архитектура: декларативные компоненты → элементное дерево → CSS-каскад → собственный layout-движок → DisplayList → CPU/GPU рендер. Платформы: Windows (Win32), macOS (AppKit/Metal), Linux (Wayland/X11 + GLES), Android, iOS, HarmonyOS NEXT, Browser (WASM/WebGL2), Headless.

## 1. Карта проектов (`src/`)

### Ядро (без платформенных зависимостей)

| Проект | Роль | Ключевые файлы |
|---|---|---|
| `AwAUI.Foundation` | Базовые типы: `Point`, `Rect`, `Size`, `RoundRect`, `MatrixExtensions`, `Pixels`, `IDispatcher` | `Foundation/` |
| `AwAUI.Graphics` | DisplayList, DrawingContext, Paint/Brush, PathBuilder, `FontFace` (абстракция), `GlyphRun`, `NativeSurface`/`IFramebufferSurface`/`IMetalLayerSurface` и прочие surface-интерфейсы, `RenderBackend`/`RenderTarget` | `Graphics/DisplayLists/`, `Graphics/Backends/Backends.cs`, `Graphics/Text/FontFace.cs`, `Graphics/Text/GlyphRun.cs` |
| `AwAUI.Unicode` | Unicode-таблицы (генерируемые), UAX#29 сегментация (grapheme/word/sentence/line-break), UAX#9 bidi | `Unicode/Bidi/BidiAlgorithm.cs`, `Unicode/Segmentation/`, `Unicode/Generated/` |
| `AwAUI.Text` | Шрифты (FontManager, FontCollection, OpenType-парсер), шейпинг (OpenTypeShaper, IndicShaper, ArabicShaping, BasicTextShaper), layout текста (TextLayout ~5.7k строк partial) | `Text/OpenType/`, `Text/Shaping/`, `Text/Layout/`, `Text/Fonts/` |
| `AwAUI.Layout` | CSS layout-движок: Flexbox, Grid, Table, Block, Inline, Absolute | `Layout/LayoutEngine*.cs` (~10k строк) |
| `AwAUI.Css` | CSS-парсер, каскад, селекторы, значения, computed style | `Css/Cascade/`, `Css/Selectors/`, `Css/Values/`, `Css/Syntax/` |
| `AwAUI.UI` | Элементы, компоненты, реконсиляция, события, скроллинг, анимация, доступность, DevTools, reactive state, **RenderPipeline** | `UI/UIRoot.cs`, `UI/Elements/`, `UI/Nodes/`, `UI/Reconciliation/`, `UI/Rendering/` (~42 файла RenderPipeline.*) |
| `AwAUI.Render` | Рендер-бэкенды: `SoftwareRenderBackend` (CPU растеризатор ~30 файлов в `Raster/`), `GpuRenderBackend` (RHI-агностичный GPU-путь), `Compositing` | `Render/SoftwareRenderBackend.cs`, `Render/Gpu/`, `Render/Raster/`, `Render/Rhi/` |
| `AwAUI.Scene` | Слой-дерево, damage regions, layer cache | `Scene/LayerTreeBuilder.cs`, `Scene/SceneFlattener.cs` |
| `AwAUI.Platform` | `PlatformBackend` (окна, ввод, диспетчер, сервисы), `WindowImpl`, `NativeSurface`-потребители | `Platform/PlatformBackend.cs`, `Platform/WindowImpl.cs` |
| `AwAUI.Controls` | Готовые контролы (WinUI-подобные: Button, TextBox, ListBox, TreeView…) + `Primitives/` | `Controls/Controls/`, `Controls/Primitives/` |
| `AwAUI.Markup.Compiler` + `.Generator` | `.awaui`-разметка → C# (аналог Blazor/Razor), Roslyn source generator | `Markup/` |
| `AwAUI.Tailwind`, `AwAUI.Shadcn`, `AwAUI.Themes.Fluent`, `AwAUI.Icons.Lucide` | Утилитарные CSS-системы и темы | `Tailwind/`, `Shadcn/` |
| `AwAUI.Svg`, `AwAUI.Canvas2D`, `AwAUI.Imaging`, `AwAUI.Charts`, `AwAUI.Media.*` | Векторная графика, canvas API, кодеки изображений, медиа | по имени |
| `AwAUI.Mvvm`, `AwAUI.Router(+Generator)`, `AwAUI.Localization`, `AwAUI.Extensions.Hosting`, `AwAUI.DevTools`, `AwAUI.Diagnostics` | MVVM, навигация, i18n, DI, диагностика | по имени |

### Платформенные бэкенды (`src/` подпапки)

| Платформа | Проект(ы) | Механизм |
|---|---|---|
| Windows | `Windows/AwAUI.Win32` | Win32 API, `Win32Surface : IFramebufferSurface + IWin32WindowSurface` |
| macOS | `MacOS/AwAUI.MacOS` | AppKit, `MacSurface : IFramebufferSurface + IMetalLayerSurface` (CAMetalLayer) |
| Linux | `Linux/AwAUI.Wayland`, `Linux/AwAUI.X11`, `Linux/AwAUI.Gtk` | Wayland (wl_shm + EGL), X11 (X11Framebuffer), GTK fallback |
| Android | `Mobile/AwAUI.Android` | `SurfaceView` + `ANativeWindow_*` P/Invoke, `AndroidSurface : IFramebufferSurface` |
| iOS | `Mobile/AwAUI.iOS` | UIKit + `CAMetalLayer`, `IosSurface : IFramebufferSurface + IMetalLayerSurface` |
| HarmonyOS | `Mobile/AwAUI.HarmonyOS` | OHOS NDK (`libnative_window.so`, `libnative_vsync.so`), `OhosNativeInterop` |
| Browser | `Browser/AwAUI.Browser` | WASM, `[JSImport]/[JSExport]`, canvas + WebGL2 (`IWebCanvasSurface`) |
| Headless | `Headless/AwAUI.Headless` | Чистый CPU, детерминированные кадры для тестов/скриншотов |
| Desktop glue | `AwAUI.Desktop(.Linux/.Windows/.macOS)` | `DesktopPlatform.Register` — фабрики PlatformBackend + RenderBackend |
| RHI | `Rhi/AwAUI.Rhi.{Metal,Vulkan,D3D11,Gles,WebGL}` | Низкоуровневые GPU-устройства (`GpuDevice`, `GpuCommandList`) |
| WebView | `WebView/AwAUI.WebView.*` | Встраиваемые нативные webview по платформам |
| Media | `Media/AwAUI.Media.*` | Медиаплеер по платформам |
| tools | `tools/AwAUI.Cli`, `AwAUI.LanguageServer`, `AwAUI.HotReload.Agent`, `AwAUI.PreviewWorker`, `CssPropertyGen`, `UnicodeDataGen` | CLI, LSP, hot reload |

Тесты: `tests/` — ~40 тестовых проектов (UnitTests на каждый пакет + `AwAUI.RenderTests`, `AwAUI.Performance`, `AwAUI.ArchitectureTests`, `AwAUI.AotSmokeTests`).

## 2. Пайплайн рендеринга (кадр)

```
UIRoot.RunFrame()                       AwAUI.UI/UIRoot.cs:389
 ├─ Reconciler.ReconcileChildren        UI/Reconciliation/Reconciler.cs  (Build: Node-дерево → Element-дерево)
 ├─ Commit (OnMount/эффекты)
 └─ FramePipeline.Run → RenderPipeline.Run   UI/Rendering/RenderPipeline.cs:471
     ├─ StylePass      :471→691  CSS-каскад по dirty-элементам (StyleEngine)
     ├─ LayoutPass     Layout.cs:64   SyncLayoutTree → LayoutEngine.Compute → RoundToPixels → UpdateGeometry
     │                 (Flex/Grid/Table/Block в AwAUI.Layout)
     ├─ PaintPass      Paint.cs:358   рекурсивная запись DisplayList через DrawingContext,
     │                 hit-test таблица, damage tracking, слои (RenderPipeline.Layers.cs),
     │                 inline formatting (Inline*.cs), таблицы, скролл, псевдоэлементы, маркеры
     └─ Frame = DisplayList (AwAUI.Graphics/DisplayLists)

UIHost (UI/Hosting/UIHost.cs) — связывает PlatformBackend + RenderBackend + TextEngine + UIRoot:
  window events → UIRoot input dispatch; OnFrame → RunFrame → backend.RenderTarget.Render(DisplayList)
```

Ключевые инварианты:
- `AwAUI.UI` **не ссылается** на `AwAUI.Render` (design/01 правило 1) — UI выдаёт `DisplayList`, хост отдаёт его `RenderTarget`.
- DisplayList — байтовый поток команд (`Commands.cs`, ~55 опкодов), ресурсы (Paint, Path, GlyphRun, Bitmap) в отдельной таблице. `DrawGlyphRunInline` — zero-alloc быстрый путь для простого текста.
- Инкрементальность: dirty-флаги на элементах (`ElementDirtyFlags`: Style/Layout/Paint), per-element DisplayList-кэш с переиспользованием при чистом поддереве, damage tracking, чисто-композитные и чисто-скролл fast-path'ы (`RenderPipeline.VisualSlots.cs`, `TryRunPureCompositePass`).
- Текст в пайплайне: `TextParagraph` (UI/Rendering/TextParagraph.cs) — мост между Layout-движком и `TextLayout`; держит `TextLayout` живым между кадрами, incremental restyle/recolor, placeholder'ы для atomic inline boxes.

## 3. Текстовая подсистема (самое важное для StudyBible)

```
ParagraphBuilder (Text/Layout/ParagraphBuilder.cs)  — append text/styles/inline boxes/placeholders
        │ Build()
        ▼
TextLayout (Text/Layout/TextLayout*.cs, ~5.7k строк, 8 partial-файлов)
  ├─ .cs            ядро: items/styles/pieces, bidi levels, Layout()
  ├─ .Lines.cs      LineInfo/Frag, разбиение на строки, выравнивание, truncate/ellipsis
  ├─ .Paint.cs      BuildPaintData → GlyphRunOp[]/DecorationOp[]/ShadowOp[], Paint(), PaintDirect(), PaintGlyphMask()
  ├─ .HitTest.cs    hit-test по тексту (выделение, курсор)
  ├─ .InlineBoxes.cs placeholder'ы атомарных inline-элементов
  ├─ .Incremental.cs / .Restyle.cs / .Recolor.cs  — инкрементальные обновления без перелayout'а
  └─ TextEngine.cs  — абстракция + ShapeCache (кэш shaped-слов)
        │
        ▼
TextShaper (Text/Shaping/TextShaper.cs) — абстракция
  ├─ OpenTypeShaper  — cmap→GSUB→hmtx→GPOS, HarfBuzz-совместимые дефолтные фичи;
  │                    GSUB lookup types 1–8, GPOS 1–9; НЕ поддерживает Indic/USE/Thai/Tibetan
  │                    (IndicShaper.cs есть, но OpenTypeShaper.cs:23 говорит «не обрабатывает» —
  │                    проверено: IndicShaper определён, но в ShapeCore не вызывается для этих скриптов;
  │                    арабская连写 — да, через ArabicShaping state machine)
  ├─ BasicTextShaper — fallback: cmap + дефолтные фичи, без реордеринга
  └─ ShapedRun → GlyphRun (Graphics/Text/GlyphRun.cs)
        │
        ▼
FontManager/FontFace (Text/Fonts/, Graphics/Text/FontFace.cs)
  ├─ OpenTypeFace — собственный парсер sfnt (glyf, CFF/CFF2, cmap, GSUB/GPOS/GDEF,
  │   kern, fvar/avar/gvar, COLR/CPAL, CBDT/sbix, name, OS/2, post)
  │   WOFF/WOFF2 НЕ поддерживаются (SfntDirectory.cs:52)
  └─ SystemFonts — платформенная регистрация
```

Bidi: `AwAUI.Unicode/Bidi/BidiAlgorithm.cs` — полный UAX#9 (P2–P3, X1–X10, W1–W7, N0–N2, I1–I2, L1, L2), уровни по UTF-16 code units. В TextLayout: авто-детект направления с быстрым путём для чистого LTR (<0x0590), `ParagraphDirection.RightToLeft` поддержан.

Сегментация: UAX#29 grapheme/word/sentence + UAX#14 line-break (`Unicode/Segmentation/`).

Растеризация глифов (оба бэкенда делят `GlyphRasterizer`):
- A8-маски в LRU `GlyphCache` (клавиша: face+variation+glyph+sizeBucket(1/64px)+subpixelX(1/4px)+style+boldBucket), ≤128px device size.
- LCD (subpixel) текст на Windows (`Win32LcdText.cs`) и в `RasterContext.LcdText.cs`.
- GPU: маски → `MaskAtlas` (R8 texture atlas, skyline packing, LRU по страницам).
- Fallback: glyph outlines → path fill (для поворотов/больших кеглей).

## 4. Платформенные бэкенды — что нужно для Android-миграции

Android-стек уже существует и полон:
- `Mobile/AwAUI.Android`: `AndroidPlatform : PlatformBackend`, `AndroidWindow : WindowImpl` поверх `SurfaceView`, `AndroidSurface : NativeSurface, IFramebufferSurface, IAndroidWindowSurface` — `ANativeWindow_fromSurface/lock/unlockAndPost/setBuffersGeometry` через `[DllImport("libandroid")]`.
- iOS: `IosSurface : IFramebufferSurface + IMetalLayerSurface` (CAMetalLayer для GPU, framebuffer для software).
- HarmonyOS: чистый NDK P/Invoke (`OhosNativeInterop`), без JNI-зависимостей.
- Browser: WASM + WebGL2.

Вывод: для StudyBible на Android нужен `AwAUI.Android` + `AwAUI.Desktop`-подобный bootstrap (или прямой `UIHost.Run(platform, options, backend, textEngine, root)`). GPU на Android — через `AwAUI.Rhi.Gles` (GLES3) или Vulkan (`AwAUI.Rhi.Vulkan`); software fallback всегда доступен.

## 5. Оценка пригодности для StudyBible

Сильные стороны:
- Полный собственный текстовый стек: OpenType-шрифты, шейпинг, bidi, переносы, hit-test/selection, inline-элементы с фрагментацией (underline на части слова и т.п.) — критично для интерлинеара и(note spans).
- Производительность: dirty-tracking, инкрементальный layout/paint, glyph cache, damage tracking, retained layers — проектировалось под «60fps на больших списках».
- Тесты: ~40 тест-проектов, golden-image рендер-тесты, perf-тесты, AOT smoke.
- Уже есть Android-бэкенд (значит, миграция Flutter→AwAUI на Android не требует нового платформенного кода).

Риски / пробелы:
- **Indic/USE/Thai/Tibetan шейпинг не реализован** в OpenTypeShaper (код есть, но не подключён — `OpenTypeShaper.cs:23`). Для StudyBible (еврейский/греческий/русский/английский) не критично, но арабский работает.
- WOFF/WOFF2 не поддерживается — шрифты нужны в ttf/otf.
- Нет нативных мобильных контролов — всё рисуется собственным движком (как Flutter, но без Skia; вместо него свой растеризатор + RHI).
- Зрелость: проект, судя по docs/design-нотации, в активной разработке; API может меняться.
- Размер: ~481k строк — большой фреймворк; для нашего сценария (reader + notes + search) нужен только срез UI+Text+Layout+Render.

Рекомендуемый путь проверки: поднять `AwAUI.Headless` + `SoftwareRenderBackend` рендер нашего reader-экрана (или минимального прототипа), снять скриншоты/замерить frame time, затем `AwAUI.Android` на устройстве. Соседние табы уже ведут похожие эксперименты (AwAUI на телефоне, интерлинеар-прототип) — их результаты стоит сверить перед стартом.

## 6. Быстрые ссылки на ключевые файлы

- Вход приложения: `AwAUI.Desktop/AwAppBuilder.cs`, `UI/Hosting/UIHost.cs:1574` (`UIHost.Run`)
- Фрейм: `UI/UIRoot.cs:389` (`RunFrame`), `UI/Rendering/RenderPipeline.cs:471` (`Run`)
- DisplayList: `Graphics/DisplayLists/{DisplayList,DrawingContext,Commands,DrawOp}.cs`
- Рендер: `Render/SoftwareRenderBackend.cs`, `Render/Gpu/GpuRenderBackend.cs`, `Render/Raster/RasterContext*.cs`
- Текст: `Text/Layout/TextLayout*.cs`, `Text/Shaping/OpenTypeShaper.cs`, `Text/OpenType/OpenTypeFace.cs`, `Unicode/Bidi/BidiAlgorithm.cs`
- Android: `Mobile/AwAUI.Android/{AndroidPlatform,AndroidWindow}.cs`
