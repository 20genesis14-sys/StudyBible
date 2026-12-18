# Бутстрап .NET для Android полностью из исходников: эксперимент

Дата: 2026-12-17. Машина: Ultramarine (Fedora 45), 20 ядер, 16 ГБ ОЗУ.
Продолжение `FDROID-DOTNET-WORKAROUNDS-2026-12-17.md`. Вопрос: можно ли собрать
.NET-приложение для Android без единого бинарника с nuget.org и без бинарного SDK
Microsoft — и влезает ли это в реальность официального F-Droid.

## Главный вердикт (5 строк)

1. **Замкнутая цепочка из исходников технически существует**: руками собраны оба
   android-arm64 runtime-пакета (Mono и CoreCLR) и все workload-манифесты mono
   из `dotnet/runtime` на машине, где единственный .NET — source-built SDK Fedora.
2. **Но в официальный F-Droid это не влезает по времени**: полная цепочка
   (runtime → dotnet/android → приложение) — 2.5–5 часов против 2-часового
   таймаута билдсервера, а с честной источник-заменой тулинга ещё больше.
3. Каждый шаг тянет бинарный тулинг (238 nupkg в наивной сборке runtime);
   источник-замена существует (SBRP/source-build), но android-таргет никем не
   source-build'ится — это новая инженерная работа, а не конфигурация.
4. Альтернативные компиляторы проблему не решают: bflat сам бутстрапится от
   prebuilt ILCompiler с GitHub releases; csharpc — единственная по-настоящему
   чистая цепочка (доказано руками, hello world offline), но у него нет
   android-таргета и нет Java-интеропа — это другой продукт, не .NET-for-Android.
5. Практический вывод: **официальный F-Droid для .NET-стека сегодня — нет**;
   реалистичные пути — собственный/сторонний репозиторий F-Droid, либо инициировать
   поддержку android-таргета в dotnet/source-build upstream (тогда distro-пакеты
   начнут производить android runtime packs, и сборка уложится в лимиты).

## Что проверено руками (воспроизводимо)

Всё ниже — на Fedora 45, `dotnet-sdk-10.0` 10.0.115 из dnf (source-built),
NDK r28 (`~/Android/Sdk/ndk/28.2.13676358`). Эксперименты в `$EMPRYO_TMP/netboot`.

### R1. dotnet/runtime → android runtime packs из исходников — РАБОТАЕТ

Клон `dotnet/runtime` (release/10.0, depth 1), команды:

```bash
export ANDROID_NDK_ROOT=$HOME/Android/Sdk/ndk/28.2.13676358
./build.sh 'clr.runtime+clr.alljits+clr.corelib+clr.nativecorelib+clr.tools+clr.packages+libs+host+packs' \
    -os android -arch arm64 -c Release     # CoreCLR-флейвор
./build.sh mono+libs+packs -os android -arch arm64 -c Release   # Mono-флейвор (дефолт для Android)
```

Получено (в `artifacts/packages/Release/Shipping/`), проверено распаковкой:

| Пакет | Содержимое проверено |
|---|---|
| `Microsoft.NETCore.App.Runtime.Mono.android-arm64.10.0.17-dev.nupkg` | `libmonosgen-2.0.so` — ELF aarch64, 173 managed-сборки `net10.0` |
| `Microsoft.NETCore.App.Runtime.android-arm64.10.0.17-dev.nupkg` | `libcoreclr.so`, `libclrjit.so` — ELF aarch64, 174 сборки |
| `Microsoft.NET.Workload.Mono.ToolChain.{Current,net6..net9}.Manifest-10.0.100` | манифесты toolchain-workload |
| `Microsoft.NET.Runtime.MonoAOTCompiler.Task`, `MonoTargets.Sdk` | AOT-задачи |
| нативный `mono-aot-cross` | `artifacts/bin/mono/android.arm64.Release/cross/android-arm64/mono-aot-cross` — x64-хост бинарь, кросс-компилятор AOT |

Это в точности тот список, который `dotnet/android` качает в
`build-tools/xaprepare/xaprepare/package-download.proj` (за вычетом x86/x64-РИДов —
не собирали, экономия времени). Собственного пакета `Microsoft.NETCore.App.Runtime.AOT.Cross.*.android-arm64`
наша команда не выпустила (нужен для AOT-режима приложений; для интерпретатора не нужен) —
упаковка есть в mono.proj, но требует отдельного таргета; не проверено.

**Грабли хоста Fedora 45 (все решены, фиксирую для рецепта):**

1. `llvm-ar`/`llvm-nm`/… не найдены — на Fedora они версионные (`llvm-ar-18`).
   Решение: каталог симлинков на `/usr/lib64/llvm18/bin/llvm-*` + `PATH`.
2. `Cannot find liblttng-ust-dev` — нужен `lttng-ust-devel` (хостовый crossgen2),
   плюс `krb5-devel openssl-devel ncurses-devel elfutils-devel`. `zlib-devel`
   не нужен: `zlib-ng-compat-devel` уже даёт заголовки.
3. `BadImageFormatException` / пустые DLL после падений подписи — Roslyn
   strong-name подписывает SHA1, а OpenSSL в Fedora 45 по дефолту это режет.
   Решение: `OPENSSL_CONF` с политикой, разрешающей SHA1-подписи
   (`rh-allow-sha1-signatures` — как это делают сами fedora'вские сборки).
   После смены конфига удалить обнулённые артефакты прошлых падений.
4. Системный `clang` — 23.1, для биткода csharpc нужен 18–20 (см. R4).

**Время**: успешные прогоны 9 мин 22 сек (clr) и 5 мин 27 сек (mono) — но это
инкрементальные поверх предыдущих падших прогонов. Холодная оценка для одного
флейвора на 20 ядрах: 25–40 мин (native coreclr/mono доминирует). Диск:
`artifacts/` — 14 ГБ на один РИД после обоих флейворов.

### R2. Что наивная сборка runtime тянет с nuget.org — 238 пакетов

Свежий `NUGET_PACKAGES` на сборку: **238 пакетов**, среди них критичные бинарные:

- `microsoft.netcore.app.runtime.linux-x64` + osx/win/musl — рантаймы для
  crossgen2/тулов (managed-компиляция кросс-таргета выполняется на linux-x64);
- `microsoft.netcore.app.crossgen2.linux-x64` — сам crossgen2 в бинарном виде;
- `microsoft.codeanalysis.*` (Roslyn), `microsoft.build*` (MSBuild), `microsoft.dotnet.arcade.sdk` — компиляторы;
- `microsoft.netcore.app.host.*` — apphost'ы всех ОС;
- тестовый/CI-хлам (`awesomeassertions`, `coverlet`, `humanizer`…), который
  в продакшн-пайпе не нужен.

**Это и есть главный ирредуцибельный наговор наивной цепочки.** Однако: Fedora
собирает весь этот стек из исходников через `dotnet/source-build` (SBRP —
source-build-reference-packages — порождает те же пакеты из исходников; доказательство
на этой же машине: `/usr/lib64/dotnet/source-built-artifacts/Private.SourceBuilt.Artifacts.10.0.115…tar.gz`,
366 nupkg, собранных без сети). Т.е. замена существует и работает — но только для
linux-x64 хост-таргета. **Android-cross таргет не входит ни в один distro source-build**:
это расширение source-build инфраструктуры (реальная, но новая работа; в VMR
`dotnet/dotnet` поддержки android нет вообще — зафиксировано в прошлом докладе).

### R3. dotnet/android — статический разбор + частичные прогоны

Клон `dotnet/android` ветка `release/10.0.1xx` + 9 сабмодулей (Java.Interop,
libunwind, lz4, xxHash, robin-map, debugger-libs, xamarin-android-tools — всё
open-source, вопросов нет).

Что ему нужно извне (по `package-download.proj`, `Versions.props`, NuGet.config):

1. Runtime packs + mono manifests — **у нас есть, собраны в R1**; версии патчатся
   в `eng/Versions.props` (`MicrosoftNETCoreAppRefPackageVersion`,
   `MicrosoftNETWorkloadMonoToolchain…` → `10.0.17-dev`), источник перенаправляется
   правкой `NuGet.config` на локальную папку — проверено руками: restore доходит
   именно до отсутствующих пакетов, т.е. механика перенаправления работает.
2. `dotnet workload install` из локальных источников — механика доказана самим
   репозиторием: `ConfigureLocalWorkload` устанавливает собранный workload без
   nuget.org через `DOTNETSDK_WORKLOAD_MANIFEST_ROOTS`/`DOTNETSDK_WORKLOAD_PACK_ROOTS`
   + `dotnet workload install android-deps --configfile NuGet.config` с локальными фидами.
   Для F-Droid-рецепта достаточно ручной раскладки manifest+packs в копию SDK.
3. Бинарный .NET SDK: `Step_InstallDotNetPreview` всегда качает SDK Microsoft.
   Замена: копия дистрибутивного `/usr/lib64/dotnet` (3 ГБ, source-built) в
   `bin/<Config>/dotnet` — тот же layout, что ожидает `dotnet-local.sh`.
4. Полный список PackageReference/PackageDownload репо — **60 пакетов**. Разбор:
   - Roslyn/MSBuild/ILLink/ApiCompat/Arcade/GenAPI — есть в source-built artifacts Fedora;
   - мелкие open-source библиотеки (Mono.Cecil, Mono.Options, ELFSharp, Irony,
     Kajabity, ICSharpCode.Decompiler, System.CommandLine, NuGet.ProjectModel…) —
     вендорятся, часть есть в artifacts;
   - `Xamarin.LibZipSharp` — open-source (xamarin/LibZipSharp), вендорится;
   - `7-Zip.CommandLine` — **бинарный** пакет; заменяется системным p7zip
     (патч их враппера) или сборкой 7zip из исходников в рецепте;
   - Emscripten manifests — для wasm, в android-сборке фактически не нужны
     (качаются паровозом); `Microsoft.NET.Sdk.Maui.Manifest` — аналогично.

Прогон `dotnet restore Xamarin.Android.sln` с нуля упал на MSB4022: solution
невозможно даже вычислить без `make prepare` (xaprepare генерирует props).
`make prepare` = xaprepare, который качает JDK (можно системный), Android SDK
(у F-Droid свой — норма) и бинарный SDK Microsoft (заменяется копией дистрибутивного).
Полный прогон prepare+jenkins+pack-dotnet **не выполнялся** — за рамками лимита
времени эксперимента; оценка по апстрим-CI: 40–90 мин на железе такого класса
при разрешённых зависимостях. Это главный оставшийся непроверенный руками участок.

### R4. csharpc — единственная полностью чистая цепочка, доказано руками

```
hello.cs --(csharpc.dll, собран Fedora SDK offline)--> LLVM IR --> hello (ELF x86-64, 35 КБ)
```

- `csharpc` собран source-built SDK Fedora из исходников; restore — только из
  source-built artifacts (Roslyn 5.x есть там). **Ни одного бинарного nupkg.**
- Рантайм: свои C-файлы (`src/runtime/*.c`) компилируются clang'ом в bitcode.
- Reference assemblies: из `/usr/lib64/dotnet/packs/Microsoft.NETCore.App.Ref`
  (source-built, Fedora).
- Проверка: `./hello` → `hello from offline csharpc`, exit 0.
- Грабли: libLLVM должен быть 18–20 (`CSHARPC_LIBLLVM=/usr/lib64/llvm18/lib/libLLVM-18.so`),
  биткод-кэш пишется тем же clang (`/usr/lib64/llvm18/bin/clang` подхватывается сам);
  системный clang 23 пишет несовместимый биткод; старый кэш `~/.cache/csharpc` чистить.

Но: у csharpc нет android-таргета, нет JNI/Java-интеропа, нет полноты BCL dotnet.
Порт на aarch64-linux-android оценивался в прошлом докладе в 3–6 недель — и даже
тогда это не «.NET для Android», а другой рантайм со своим миром. Для F-Droid
как путь к «C# в APK» — теоретически самый чистый, практически — самый дорогой
по недостающей функциональности.

### R5. bflat — мёртвый для F-Droid путь

`dotnet restore src/bflat/bflat.csproj` даже при чистых источниках падает на
шаге, зашитом в сам csproj: скачивание
`github.com/bflattened/runtime/releases/download/v10.0.0-rc.1…/bflat-compiler-native-*.zip`
— prebuilt ILCompiler/нативный рантайм с GitHub releases. Источник-замена =
пересобрать форк dotnet/runtime целиком (ILCompiler, bootstrap-объекты, lld,
llvm-objcopy) — тот же объём работы, что R1+R2, но без выигрыша: bflat не имеет
android-таргета из коробки и не даёт Java-интеропа. Не жизнеспособен.

### R6. NativeAOT-LLVM, mono/mcs — справочно

- `dotnet/runtimelab` `feature/NativeAOT-LLVM` жив (коммит 2026-09-22), но это
  экспериментальный форк runtime — сборка дороже R1, android-таргета нет.
- `mono-mcs` в Debian main: исторический компилятор C# (до 8.0), не умеет
  net*-android, не имеет смысла как stage-0 — Roslyn уже source-built в дистрибутивах.
  Не нужен.

### R7. Зависимости приложения (трек 3)

Замкнутая механика доказана: net10.0 консоль собирается и **работает полностью
offline** на Fedora SDK (`dotnet build -p:UseAppHost=false` при пустых источниках —
вывод `offline ok`). Грабля: Fedora SDK просит `Microsoft.NETCore.App.Host.linux-x64`
даже для `-r fedora.45-x64` — workaround `UseAppHost=false`; для Android apphost
не нужен в принципе.

Цепочка Microsoft.Data.Sqlite 10.0.0 (по nuspec nuget.org): `Microsoft.Data.Sqlite`
→ `.Core` + `SQLitePCLRaw.bundle_e_sqlite3` → `SQLitePCLRaw.core/provider/lib.e_sqlite3.android`
— 5–6 пакетов глубиной, и `lib.e_sqlite3.android` — **бинарный .so внутри nupkg**
(прямое нарушение). Выходы, все проверяемо дешёвые:

1. sqlite amalgamation собирается NDK в `libsqlite3.so` за **20 секунд**
   (проверено руками, aarch64 ELF) — нативная часть не проблема вообще.
2. Managed-слой: Microsoft.Data.Sqlite живёт в dotnet/efcore (проверено, есть
   `src/Microsoft.Data.Sqlite` в release/10.0), efcore входит в VMR — но пакет
   НЕ попадает в source-built artifacts (не нужен SDK). Вендоринг исходников
   `Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.core/provider` (Apache-2.0,
   github.com/ericsink/SQLitePCL.raw) в наш репо — малая работа: это тонкие
   managed-обёртки без собственных нативных зависимостей.
3. Радикальный нуль-nuget: прямой P/Invoke на `libsqlite3.so` (нам sqlite нужен
   в узком API), System.Text.Json идёт в составе рантайма. Для приложения уровня
   StudyBible это реально самый чистый путь.

## Время и диск против F-Droid

| Звено | Время (20 ядер, холодная оценка) | Диск |
|---|---|---|
| dotnet/runtime mono+clr packs, 1 РИД | 50–80 мин | ~14 ГБ |
| source-build замена тулинга (SBRP+host) | +60–120 мин (если делать честно) | +10 ГБ |
| dotnet/android prepare+build+packs | 40–90 мин | ~10 ГБ |
| приложение | 5–15 мин | 1–2 ГБ |
| **Итого** | **2.5–5 ч** честно, 1.5–3 ч наивно | **25–35 ГБ** |

Таймаут F-Droid — 2 ч (переопределяемо в рецепте, но многочасовые сборки не любят).
Вывод: даже оптимистичный сценарий на грани/за гранью; честный (с источник-заменой
тулинга) — в 2–3 раза за пределами. Плюс непроверенное звено dotnet/android может
добавить сюрпризов. По ОЗУ: сборка clr при полном параллелизме выжимала машину
(16 ГБ) до ~4 ГБ свободных — на билдсервере стоит ограничивать `-maxcpucount`.

## Итоговая таблица жизнеспособности

| Путь | Замкнутость из исходников | Время на билдсервере | Android-таргет | Вердикт |
|---|---|---|---|---|
| dotnet/runtime + dotnet/android source-chain | Технически да (R1 доказан), но тулинг требует расширения source-build | 2.5–5 ч — не влезает в 2 ч | Да, родной | Технически возможен, в официальный F-Droid сейчас — нет |
| bflat | Нет: prebuilt ILCompiler с GitHub releases в самом csproj | — | Нет из коробки | Мёртв |
| csharpc | Да, доказано end-to-end offline (R4) | минуты | Нет (порт 3–6 нед) + нет Java-интеропа | Чистейший, но это не .NET-Android |
| NativeAOT-LLVM | Не проверялся руками; форк runtime ⇒ дороже R1 | часы | Нет | Академический |
| mono/mcs (Debian main) | Да, но бессмысленно: Roslyn уже source-built | — | Нет | Не нужен |

## Открытые вопросы

1. Полный прогон dotnet/android (prepare+jenkins+pack) с перенаправленными
   источниками — единственное непроверенное руками звено главной цепочки.
   Ожидаемые проблемы: версионная связка Arcade, рантайм-пины в десятках props,
   Emscripten/maui-манифесты-паровозы. Бюджет: один рабочий день экспериментов.
2. Производится ли `Microsoft.NETCore.App.Runtime.AOT.Cross.*.android-arm64`
   отдельным таргетом mono.proj и сколько это добавляет времени (нужен для
   Release-AOT приложений).
3. Реакция апстрима: предложить в dotnet/source-build (VMR) android как
   официальный таргет — тогда Fedora/Debian source-build'ы начали бы производить
   android packs, и цепочка для F-Droid свелась бы к: distro SDK + distro
   android-packs + сборка dotnet/android + приложение. Это единственный путь,
   при котором 2-часовой таймаут достижим честно — и даже тогда dotnet/android
   (~40–90 мин) на грани.
4. Политика F-Droid насчёт distro-пакетов с android-packs внутри: мейнтейнеры
   признавали source-built SDK приемлемым — распространяется ли это на
   гипотетический source-built workload, надо спрашивать до вложений.

## Приложение: источник каждого артефакта стека

| Артефакт | Откуда в чистой цепочке | Статус проверки |
|---|---|---|
| .NET SDK хоста | dnf Fedora 45 (source-build VMR) | руками |
| Roslyn/MSBuild/ILLink | source-built artifacts Fedora | руками (в feed) |
| Mono runtime android-arm64 | dotnet/runtime `./build.sh mono…` | руками (.so проверен) |
| CoreCLR runtime android-arm64 | dotnet/runtime `./build.sh clr…` | руками (.so проверен) |
| Mono workload manifests | dotnet/runtime packs | руками |
| AOT cross compiler | dotnet/runtime mono.proj | руками (бинарь есть, пакет — нет) |
| dotnet/android workload | dotnet/android source + сабмодули | статика + частичные прогоны |
| JDK / Android SDK / NDK | системные / инфраструктура F-Droid | вне nuget-проблемы |
| Microsoft.Data.Sqlite или замена | вендоринг исходников / P/Invoke | статика + nuspec-граф |
| libsqlite3.so | sqlite.org amalgamation + NDK clang, 20 сек | руками |
| System.Text.Json и пр. BCL | внутри runtime pack | руками |
