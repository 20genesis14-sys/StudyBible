# NativeAOT Linux → win-x64 — спайк кросс-компиляции

Дата: 2026-12-18. Машина: Linux x86_64, .NET SDK 11.0.100, Wine 11.23 (Staging), lld 23.1.6. Лаборатория: `.empryo/tmp/nativelx2win/`. Код StudyBible не менялся; вне лаборатории добавлены только этот отчёт и скриншот-доказательство в `docs/experiments/nativeaot-linux2win-2026-12-18/`.

## Вердикт

**Да, win-x64 NativeAOT можно воспроизводимо собирать на Linux-хосте без Windows, MSVC и Windows SDK.** Проверены два независимых рабочих способа:

1. **Рекомендуемый: `StuDev.AotAnywhere` 1.2.1.** Использует ILCompiler штатно, а финальный линк перехватывает и выполняет через bundled Zig 0.17.1 / lld с MinGW-w64 UCRT import libraries. У проекта есть host×target CI matrix, поддержка pdb, `/OPT:REF`, `/OPT:ICF`, CFG/EHCONT/CET flags.
2. **Запасной/минимальный: `Ina.Sdk` 0.2.0.** Тоже использует ILCompiler штатно, но заменяет финальный линк собственным managed linker. Это proof of concept: меньше moving parts, но нет Windows PDB/debug info и части Windows hardening.

Оба способа собрали console hello-world и GUI `AwAUI ControlCatalog.Desktop` для `win-x64`; оба вида бинарей запускались под Wine. GUI жил минимум 15 секунд в Xvfb и рисовал читаемый UI после установки шрифтов в Wine prefix. Скриншот: `docs/experiments/nativeaot-linux2win-2026-12-18/controlcatalog-wine.png`.

Это уточняет и частично опровергает вывод более раннего `AWAUI-WINE-PROBE-2026-12-18.md`: штатный Microsoft pipeline действительно не работает, но отказ от Windows NativeAOT на Linux не обязателен — существующие MSBuild takeover-пакеты уже закрывают линк.

## Что доказано запусками

| Артефакт | Способ | Размер exe | SHA-256 | Проверка |
|---|---:|---:|---|---|
| `HelloAotAnywhere.exe` | AotAnywhere 1.2.1 | 1 114 112 байт (1.06 МиБ) | `28227839789e1c3877f183b615ea3279e738ce6520e4cb0cd62dfefce864818b` | Wine exit 0, stdout `Hello, World!` |
| `HelloIna.exe` | Ina.Sdk 0.2.0 | 1 102 336 байт (1.05 МиБ) | `fb4f64cebf1de89609f596fb6b7c5bfca9d45006fd384532bf7615441a6cd462` | Wine exit 0, stdout `Hello, World!` |
| `ControlCatalog.Desktop.exe` | AotAnywhere 1.2.1 | 15 861 760 байт (15.13 МиБ) | `f4f3e9cb7c10183a500eb506aae347f7c2101f7907d96355f61b4a6bb0fa10e4` | Wine/Xvfb, жив ≥15 с, UI с текстом |
| `ControlCatalog.Desktop.exe` | Ina.Sdk 0.2.0 | 15 783 936 байт (15.05 МиБ) | `2cd29d840080a9b6588e54f158dbd6f334012f4260ff6dd23fd622692d18030f` | Wine/Xvfb, жив ≥15 с, UI с текстом |

Скриншоты GUI после обоих линков побайтово совпали: `2cd05375d67e5cb9a70263a3b3272168f39bbc023ae02f1174a889f1a1bd8001`. Это ожидаемо: UI детерминированно рендерил один и тот же первый экран.

Размер GUI указан для сборки с `InvariantGlobalization=true`, потому что без неё Wine падал на своей ICU (см. ниже). Для Ina первая не-invariant сборка весила 16 020 992 байта (15.28 МиБ); на настоящей Windows invariant-режим не нужен, если приложение не выбирает его сознательно.

Против self-contained CoreCLR hello-world win-x64:

| Вариант | Размер |
|---|---:|
| NativeAOT hello exe | 1.06–1.05 МиБ |
| self-contained single-file `HelloOfficial.exe` | 79 432 925 байт (75.75 МиБ) |
| self-contained обычная папка | 86 981 035 байт (82.95 МиБ), 200 файлов |

То есть hello NativeAOT меньше single-file self-contained примерно в **71.3 раза** и меньше обычной self-contained папки примерно в **78 раз**. У GUI сравнение зависит от состава приложения, но порядок экономии тот же.

Важная оговорка про AotAnywhere: он создаёт настоящий Windows `.pdb` рядом с exe. Для hello это 6 365 184 байта, для ControlCatalog — 56 МиБ. В таблице выше сравниваются именно exe, без debug sidecar. Ina 0.2.0 PDB не создаёт.

## Точный рецепт: AotAnywhere (рекомендуемый)

### 1. Минимальный console hello-world

```sh
mkdir -p .empryo/tmp/nativelx2win
dotnet new console --framework net11.0 --no-restore \
  -o .empryo/tmp/nativelx2win/hello-aotanywhere \
  --name HelloAotAnywhere
```

`HelloAotAnywhere.csproj`:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <Sdk Name="StuDev.AotAnywhere" Version="1.2.1" />

  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <PublishAot>true</PublishAot>
  </PropertyGroup>

</Project>
```

Публикация:

```sh
dotnet publish .empryo/tmp/nativelx2win/hello-aotanywhere/HelloAotAnywhere.csproj \
  -c Release -r win-x64 -v:m -tl:off
```

Проверка:

```sh
WINEPREFIX=$PWD/.empryo/tmp/nativelx2win/wineprefix64 WINEDEBUG=-all \
  wine .empryo/tmp/nativelx2win/hello-aotanywhere/bin/Release/net11.0/win-x64/publish/HelloAotAnywhere.exe
```

Наблюдаемый результат: exit 0 и `Hello, World!`.

### 2. AwAUI ControlCatalog.Desktop

В лабораторной копии `AwAUI` в `samples/ControlCatalog/ControlCatalog.Desktop/ControlCatalog.Desktop.csproj` добавлен SDK и включён `PublishAot`:

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <Sdk Name="StuDev.AotAnywhere" Version="1.2.1" />
  <PropertyGroup>
    <OutputType>WinExe</OutputType>
    <PublishAot>true</PublishAot>
    <RootNamespace>ControlCatalog.Desktop</RootNamespace>
    <AwAUIUseMarkup>false</AwAUIUseMarkup>
    <AwAUIUseDesktop>true</AwAUIUseDesktop>
  </PropertyGroup>
  ...
</Project>
```

Команда, воспроизведённая в лаборатории:

```sh
dotnet publish .empryo/tmp/nativelx2win/AwAUI/samples/ControlCatalog/ControlCatalog.Desktop/ControlCatalog.Desktop.csproj \
  -c Release -r win-x64 -v:m -tl:off \
  -p:IlcTreatWarningsAsErrors=false \
  -p:InvariantGlobalization=true
```

Почему здесь есть два дополнительных свойства:

- `-p:IlcTreatWarningsAsErrors=false` нужен только для стокового sample внутри репозитория AwAUI: корневой `Directory.Build.props` включает `TreatWarningsAsErrors=true`, а DataGrid sample содержит строковые reflection bindings. Публикация даёт 14 строк / 11 уникальных предупреждений `IL2026`. Это не проблема Linux→Windows линковки. В нормальном приложении правильный путь — устранить IL2026, а не глушить их.
- `-p:InvariantGlobalization=true` нужен для запуска именно под этим Wine. Он не нужен для самой кросс-компиляции и обычно не нужен на реальной Windows.

### 3. Wine/Xvfb harness для GUI

Свежий Wine prefix в лаборатории имел пустой `C:\Windows\Fonts`. В таком виде NativeAOT GUI запускался, рисовал контролы, но текст был невидим. Для smoke-теста в prefix были скопированы уже существующие на машине свободные шрифты:

```sh
fontsdir=$PWD/.empryo/tmp/nativelx2win/wineprefix64/drive_c/windows/Fonts
mkdir -p "$fontsdir"
cp /usr/share/fonts/google-noto/NotoSans-Regular.ttf "$fontsdir/NotoSans-Regular.ttf"
cp /usr/share/fonts/google-noto-sans-cjk-vf-fonts/NotoSansCJK-VF.ttc "$fontsdir/NotoSansCJK-VF.ttc"
cp /usr/share/wine/fonts/tahoma.ttf "$fontsdir/tahoma.ttf"
cp /usr/share/wine/fonts/tahomabd.ttf "$fontsdir/tahomabd.ttf"
```

Запуск и capture:

```sh
disp=96
Xvfb :$disp -screen 0 1440x960x24 &
DISPLAY=:$disp \
WINEPREFIX=$PWD/.empryo/tmp/nativelx2win/wineprefix64 \
WINEDEBUG=-all \
  wine path/to/ControlCatalog.Desktop.exe --software &
sleep 15
DISPLAY=:$disp import -window root screenshot.png
```

Наблюдаемый результат: процесс жив через 15 секунд, в `wine.log` только безобидные `MESA-EGL`/`DRI3` warnings, screenshot показывает Control Catalog с читаемым текстом.

## Альтернативный рецепт: Ina.Sdk 0.2.0

`HelloIna.csproj` был таким:

```xml
<Project Sdk="Microsoft.NET.Sdk">

  <Sdk Name="Ina.Sdk" Version="0.2.0" />

  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <PublishIna>true</PublishIna>
  </PropertyGroup>

</Project>
```

Публикация та же:

```sh
dotnet publish .empryo/tmp/nativelx2win/hello-ina/HelloIna.csproj \
  -c Release -r win-x64 -v:m -tl:off
```

Лог:

```text
Generating native code
Linked HelloIna.exe with Ina (1,1 MB, win-x64)
```

Для AwAUI вместо AotAnywhere в csproj добавлялись `<Sdk Name="Ina.Sdk" Version="0.2.0" />` и `<PublishIna>true</PublishIna>`; `PublishAot` вручную не нужен, потому что project-SDK форма Ina подразумевает его во время restore.

Сохранённые варианты csproj лежат в лаборатории:

- `.empryo/tmp/nativelx2win/labstate/ControlCatalog.Desktop.csproj.aotanywhere`
- `.empryo/tmp/nativelx2win/labstate/ControlCatalog.Desktop.csproj.ina`

## Как это работает и где именно стоит официальный блок

Официальный guard находится не в ILCompiler, а в MSBuild targets пакета `Microsoft.DotNet.ILCompiler`:

- `Microsoft.NETCore.Native.Publish.targets`, около строк 126–130: если host не Windows, а target OS `win`, выдаётся `Cross-OS native compilation is not supported.` Guard отключается свойством `DisableUnsupportedError=true`.
- `Microsoft.NETCore.Native.Windows.targets`, около строки 142: следующий блокер — поиск `vswhere.exe` и Visual Studio C++ toolchain.

Эксперимент это подтвердил по шагам:

| Попытка | Результат |
|---|---|
| обычный `dotnet publish -r win-x64 -p:PublishAot=true` | `error : Cross-OS native compilation is not supported.` |
| `+ -p:DisableUnsupportedError=true` | `error : vswhere.exe not found ... Ensure you have all the required prerequisites` |
| `+ -p:IlcUseEnvironmentalTools=true -p:CppLinker=/usr/bin/lld-link` | ILCompiler дошёл до `Generating native code`, после чего `lld-link` упал на отсутствующих MSVC/Windows SDK import libraries |

Точные первые ошибки третьей попытки:

```text
lld-link : error : could not open '/SOURCELINK:obj/Release/net11.0/win-x64/native/HelloOfficial.sourcelink'
lld-link : error : could not open 'advapi32.lib'
lld-link : error : could not open 'bcrypt.lib'
lld-link : error : could not open 'kernel32.lib'
lld-link : error : could not open 'LIBCMT.lib'
lld-link : error : could not open 'OLDNAMES.lib'
lld-link : error : could not open 'libcpmt.lib'
```

Полный список в `.empryo/tmp/nativelx2win/logs/publish-official-lld-nolibs.log`: `advapi32`, `bcrypt`, `crypt32`, `iphlpapi`, `kernel32`, `mswsock`, `ncrypt`, `normaliz`, `ntdll`, `ole32`, `oleaut32`, `secur32`, `Synchronization`, `user32`, `version`, `ws2_32`, `LIBCMT`, `OLDNAMES`, `libcpmt` и далее.

Вывод: управляемый ILCompiler и object writer не являются главным блокером. Настоящий блокер — финальный PE link: Windows SDK import libraries, UCRT/MSVC CRT glue, MSVC-совместимые секции/merge, stack cookie, hardening flags, PDB и прочая мелочь, которую обычно невидимо делает `link.exe`.

### Что делает AotAnywhere

`StuDev.AotAnywhere` 1.2.1:

- выставляет `DisableUnsupportedError=true`;
- для Windows target на не-Windows host выставляет `IlcUseEnvironmentalTools=true`, чтобы ILC targets не запускали `vcvarsall`/`vswhere` probe;
- перед штатным `LinkNative` запускает свой `AotAnywhereDirectLinkWindows` target;
- переводит MSVC-style link tokens в `zig cc -target x86_64-windows-gnu`;
- линкует через bundled lld против MinGW-w64 UCRT import libraries;
- добавляет маленький MSVC glue object для `/GS` stack cookie, MSVC-mangled `operator new/delete` и marker symbols;
- отображает `Synchronization.lib` на `api-ms-win-core-synch-l1-2-0`;
- повторно replay-ит lld-link с `/OPT:REF` и `/OPT:ICF`, поэтому размер близок к MSVC link;
- создаёт Windows PDB.

В логе сборки это видно как:

```text
AotAnywhere: linking ... with zig directly (Windows, via task)
Target: x86_64-unknown-windows-gnu
```

Пакет сам подтягивает host-specific `Vezel.Zig.Toolsets.linux-x64` 0.17.1.1; системный zig, xwin, llvm-mingw, MSVC и Windows SDK не нужны.

### Что делает Ina

`Ina.Sdk` 0.2.0:

- через `Ina.Sdk.BeforeMicrosoftNETSdk.targets` включает `PublishAot` и `DisableUnsupportedError=true`;
- импортируется после NativeAOT targets, где последняя дефиниция MSBuild target побеждает;
- переопределяет `SetupOSSpecificProps` и `LinkNative`;
- передаёт в свой managed linker только runtime `.lib` из NativeAOT runtime pack;
- не использует Windows SDK import libraries вообще: у линкера есть собственная import table для системных DLL и UCRT;
- честно помечен автором как proof of concept.

В `Ina.Sdk.NativeLink.targets` прямо написано: оригинальные targets ищут clang/gcc/objcopy или Visual Studio с `link.exe` и Windows SDK, а Ina заменяет именно эту native-toolchain-dependent часть.

## Зависимости получившихся exe

`objdump -p` показывает, что оба варианта зависят только от Windows system DLL и UCRT `api-ms-win-crt-*`; `vcruntime140.dll` или `msvcp140.dll` в import table нет.

Для hello-world типичный набор: `KERNEL32.dll`, `ADVAPI32.dll`, `bcrypt.dll`, `ole32.dll`, `api-ms-win-crt-*`. У GUI добавились `OLEAUT32.dll`, `WS2_32.dll`, `api-ms-win-core-synch-l1-2-0.dll`. По документации AotAnywhere и по наблюдаемым imports это соответствует обычному MSVC NativeAOT образу для Windows 10+.

## Wine-специфичные проблемы, не относящиеся к кросс-компиляции

1. **ICU.** Первая не-invariant GUI-сборка под Wine завершилась почти сразу:

   ```text
   Cannot get symbol u_charsToUChars from libicuuc
   Error: 127
   ```

   Это дефект/пробел Wine ICU, уже виденный в прошлом Wine-зонде. Для smoke-теста сборка была повторена с `InvariantGlobalization=true`; после этого GUI запустился. Это не доказывает globalization-correct поведение и не является требованием для реальной Windows.

2. **Шрифты.** Свежий Wine prefix имел `C:\Windows\Fonts` с нулём файлов. Первый запуск рисовал рамки и контролы без текста. После копирования Noto Sans, Noto CJK и Wine Tahoma в `C:\Windows\Fonts` текст появился без изменения приложения. Это тоже инфраструктурная проблема тестового prefix, а не дефект линковки.

3. **DRI3/Mesa.** В логах остаются `MESA-EGL: warning: DRI3 error`; на скриншот и живучесть они не влияли. GUI гонялся с `--software`, поэтому D3D11/DXGI-корректность этим прогоном не доказана.

## Что не вышло / не проверялось

- Штатный Microsoft pipeline: подтверждённо не работает, блокеры — `Cross-OS native compilation is not supported`, затем `vswhere.exe not found`, затем отсутствие MSVC/Windows SDK import libraries при подмене линкера на `lld-link` вручную.
- Патч локальной копии пакета `Microsoft.DotNet.ILCompiler` не потребовался: guard отключается публичным свойством `DisableUnsupportedError=true`, а оба takeover-пакета делают это сами.
- Ручной путь llvm-mingw/xwin/zig без пакета не доводился до конца: после двух рабочих решений это было бы дублированием того, что уже закрыто AotAnywhere (import libraries, CRT glue, `/GS`, `/MERGE`, `/OPT`, PDB, hardening).
- Wine+MSVC (Build Tools внутри wine prefix) не ставился по той же причине: хрупкая воспроизводимость и заведомо худший developer experience против готовых пакетов.
- `win-arm64`, Linux/macOS targets, подпись/инсталлятор, D3D11/DXGI, COM/UIA, DPI и globalization-correct поведение не проверялись.
- Байтовое сравнение с exe, собранным на настоящей Windows, не выполнялось. Для Ina автор заявляет byte-identical output между хостами, но здесь это не проверялось.

## Оценка честной цены поддержки

### AotAnywhere

Цена внедрения для себя: **низкая**. Две строки в csproj и pinned версия `1.2.1`; дальше обычный `dotnet publish -r win-x64`. Пакет уже решает самые болезненные детали: MinGW/UCRT imports, MSVC glue, `/GS`, section merge, `/OPT`, CFG/EHCONT/CET, PDB.

Цена владения: **ниже среднего, но не нулевая**. Это всё ещё takeover внутренних NativeAOT MSBuild targets. Он может сломаться при обновлении .NET SDK/runtime pack, потому что воспроизводит framing аргументов `link.exe` и внутренние свойства ILC. Практическая страховка:

- фиксировать версии .NET SDK, `StuDev.AotAnywhere` и target framework;
- после каждого обновления SDK прогонять hello-world и один GUI smoke;
- не включать `AotAnywhereWindowsLinkOptimize=false` без причины: он отключает второй lld pass вместе с `/OPT` и hardening flags;
- перед реальным релизом проверять exe на настоящей Windows, не только под Wine.

### Ina

Цена внедрения: **очень низкая**. Тоже две строки, никакого нативного toolchain вообще.

Цена владения: **средняя из-за статуса proof of concept**. Плюс — маленькая понятная managed implementation. Минусы — нет Windows PDB/debug info, нет части hardening, ограничения вроде `StaticICULinking`, `StaticOpenSslLinking`, `ControlFlowGuard=Guard`; проект моложе и менее проверен, чем AotAnywhere. Для личных артефактов приемлемо, для регулярных релизов я бы предпочёл AotAnywhere.

### Ручной путь llvm-mingw/xwin/zig или Wine+MSVC

Цена: **высокая и не нужная**. Теоретически можно собрать sysroot через `xwin` или использовать llvm-mingw/zig вручную, но пришлось бы самостоятельно воспроизводить именно то, что уже закрыто AotAnywhere: import libraries, CRT glue, `/GS`, `/MERGE`, subsystem, exports, `/OPT`, PDB и hardening. Wine+MSVC ещё хуже как воспроизводимая сборочная линия: установка Build Tools в prefix, вызов `link.exe` через Wine из MSBuild, медленнее и хрупче.

## Ограничения доказательства

- Wine — не Windows. UI, ICU, DWM, DPI, COM/UIA, DXGI и драйверы надо перепроверять на реальной Windows перед релизом.
- GUI smoke проверял первый экран Control Catalog в software mode ≥15 секунд. Это не полноценный интерактивный тест всех страниц.
- В стоковом Control Catalog есть 11 уникальных `IL2026` вокруг reflection-based DataGrid. Публикация прошла с warnings, но эти места могут молча деградировать под NativeAOT. Это проблема trimming sample-кода, а не Linux→Windows линковки.

## Артефакты лаборатории

Основные файлы:

- hello AotAnywhere: `.empryo/tmp/nativelx2win/hello-aotanywhere/bin/Release/net11.0/win-x64/publish/HelloAotAnywhere.exe`
- hello Ina: `.empryo/tmp/nativelx2win/hello-ina/bin/Release/net11.0/win-x64/publish/HelloIna.exe`
- GUI AotAnywhere copy: `.empryo/tmp/nativelx2win/out/controlcatalog-aotanywhere/ControlCatalog.Desktop.exe`
- GUI Ina copy: `.empryo/tmp/nativelx2win/out/controlcatalog-ina/ControlCatalog.Desktop.exe`
- screenshot AotAnywhere/Wine: `.empryo/tmp/nativelx2win/out/controlcatalog-wine-aotanywhere/screenshot.png`
- screenshot Ina/Wine: `.empryo/tmp/nativelx2win/out/controlcatalog-wine-fonts/screenshot.png`
- логи: `.empryo/tmp/nativelx2win/logs/`

`rm` не использовался. `.empryo/tmp/nativelx2win/trash/` создан, но пуст: мусор удалять не потребовалось. Лаборатория занимает около 2.9 ГиБ из-за клонов, NuGet/Zig caches внутри прогонов и Wine prefix.

## Источники

- Microsoft Learn, NativeAOT cross-compilation: официально cross-OS не поддерживается из-за отсутствия стандартного способа получить target SDK; поддерживается только cross-architecture при наличии toolchain. <https://learn.microsoft.com/en-us/dotnet/core/deploying/native-aot/cross-compile>
- dotnet/runtime `src/coreclr/nativeaot/docs/compiling.md`: та же официальная формулировка. <https://github.com/dotnet/runtime/blob/main/src/coreclr/nativeaot/docs/compiling.md>
- `mayuki/Ina`: proof-of-concept managed replacement of NativeAOT link step. <https://github.com/mayuki/Ina>
- `slang25/AotAnywhere`: пакет для NativeAOT cross-compile через Zig/MinGW; Windows details: <https://github.com/slang25/AotAnywhere/blob/master/docs/windows-targets.md>
