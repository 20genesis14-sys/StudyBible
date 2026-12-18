# Пронос .NET (Android) приложения в официальный каталог F-Droid: инженерная разведка

**Дата исследования:** 2026-12-17  
**Объект:** StudyBible (миграция с Flutter на .NET; модули Библии, SQLite, локальные данные, целевой бюджет RAM на телефоне ≤ 150 МБ).  
**Жёсткая цель:** попадание в **официальный** каталог `f-droid.org` (свой F-Droid-репозиторий и IzzyOnDroid не рассматриваются как решение).

---

## TL;DR и вердикт

**Короткий вердикт:** в горизонте 1–2 лет (2026–2028) пронести **классическое .NET for Android / MAUI / Avalonia** приложение в официальный каталог `f-droid.org` **объективно невозможно без политического исключения со стороны мейнтейнеров F-Droid**, на которое они сегодня не готовы пойти. Причина — не только отсутствие `dotnet-sdk` в Debian `main` (это обходится пакетом Ubuntu, который мейнтейнеры F-Droid устно признали «достаточно FOSS»), а **тройная стена**:
1. **Android workload не входит в source-build .NET** (`dotnet/dotnet` VMR не собирает `dotnet/android`, а дистрибутивные пакеты Ubuntu/Fedora падают с `NETSDK1139` при попытке `dotnet workload install android`);
2. **NuGet не входит в доверенные репозитории F-Droid** — все C#-зависимости (`Microsoft.Data.Sqlite`, `SQLitePCLRaw`, UI-фреймворк) это прекомпилированные `.dll`/`.so` в `.nupkg`, а пересборка всего графа из исходников упирается в циклический bootstrap;
3. **Экономика приоритетов F-Droid:** в официальном каталоге **0** .NET-приложений, а единственная крупная мотивация прошлых лет (Bitwarden) переписалась на Kotlin.

**Единственный технически ненулевой, но экстремально дорогой путь в рамках C#** — не `dotnet/android`, а **тонкая Java/Kotlin Android-оболочка (Gradle) + нативный C#-движок (`.so`)**, собранный через `bflat` (MIT, уже поддерживает `arm64 bionic` Android API 21) или будущий Android-таргет `csharpc` — но даже этот путь требует от F-Droid внесения компилятора C# в список исключений (как `rustup`/`flutter`) и вендоринга/сборки всех C#-библиотек из исходников. Сам по себе `csharpc` сегодня **не** решает проблему F-Droid (он сам собирается через бинарный .NET 11 SDK + `Microsoft.CodeAnalysis.CSharp` с NuGet и не имеет таргета Android/bionic).

---

## 1. Точная политика и механика официального F-Droid

### 1.1. Каноническая политика включения (Inclusion Policy)
Официальный документ [F-Droid Inclusion Policy](https://f-droid.org/en/docs/Inclusion_Policy/) (дата доступа: 2026-12-17) задаёт два уровня правил — **букву** и **дух**:

- **Лицензии:** все приложения и библиотеки должны быть FLOSS (DFSG, FSF, GNU, OSI). Проприетарные SDK (GMS, Firebase, Crashlytics, аналитика) жёстко запрещены.
- **Происхождение бинарников:** *«All binary dependencies including JAR files must originate either from source compilation or Debian repository downloads. Prebuilt binaries should only come from authorized trusted sources.»*
- **Исчерпывающий список исключений для прекомпилированных тулчейнов и библиотек** (раздел *Build Transparency and Reproducibility*):
  1. Архив пакетов **Debian `main`** (не `contrib`/`non-free`, не сторонние репозитории вендоров вроде `packages.microsoft.com`).
  2. **Доверенные Maven-репозитории** (только для FLOSS-артефактов): Maven Central, Google Maven, OSS Sonatype, OSS JFrog, JitPack.io, Clojars.
  3. **Android SDK, Flutter SDK и Hermes** — явное временное исключение («until Debian provides alternative solutions»), для них разрешён `scanignore`.
  4. **PyPI Wheels, Nix cache, Rust/Rustup, Golang, Node.js (current versions)** и «compilers or build tools which are not included in Debian» — *«can be acceptable»*, при приоритете Debian-пакетов.
- **Дискреционность (дух правил):** раздел *Our mission and our inclusion policy* прямо закрепляет ручной ревью и опору на исторические прецеденты (*«Our contributors will manually review apps and use their discretion to flag issues»*). Любая попытка формально обойти сканер (например, замаскировать прекомпилированный бинарник или скачать его в `build:` в обход политики) отклоняется на этапе код-ревью MR в `fdroiddata`.

### 1.2. Что технически происходит на билдсервере (`fdroidserver`)
Анализ исходников `fdroidserver` (`master`, дата доступа: 2026-12-17):

- **Образ VM билдсервера:** [`buildserver/Vagrantfile`](https://gitlab.com/fdroid/fdroidserver/-/raw/master/buildserver/Vagrantfile) и [`buildserver/provision-apt-get-install`](https://gitlab.com/fdroid/fdroidserver/-/raw/master/buildserver/provision-apt-get-install) (дата доступа: 2026-12-17) собирают одноразовую KVM/libvirt VM на базе **`debian/trixie64`** (Debian 13 Trixie, ранее Bookworm). По умолчанию в Vagrantfile заложены `memory => 2048` МБ и `cpus => 1`, но на продакшн-билдсервере F-Droid VM получает больше ресурсов (порядка 10 ГБ RAM / 2+ vCPU по отчётам мейнтейнеров на [forum.f-droid.org](https://forum.f-droid.org/t/build-timeout-for-com-controlloid/7833), дата доступа: 2026-12-17), а виртуальный диск libvirt — `1024` ГБ (`libvirt.machine_virtual_size = 1024`).
- **Что предустановлено в образе:** только минимальный набор Debian `main` + `trixie-backports`: `default-jdk-headless`, `apksigner`, `dexdump`, `androguard`, `sdkmanager`, `curl`, `gnupg`, `patch`, `rsync`, `unzip`, Android SDK/NDK, Gradle. Никакого Mono, .NET, Rust, Flutter или Python-инструментария в базовом образе нет.
- **Жизненный цикл одного билда** ([`fdroidserver/build.py`](https://gitlab.com/fdroid/fdroidserver/-/raw/master/fdroidserver/build.py), дата доступа: 2026-12-17):
  1. Поднимается чистый снимок VM (`vmtools.get_clean_builder`).
  2. Выполняются команды из поля `sudo:` под root (`bash -e -u -o pipefail -x`).
  3. **Сразу после `sudo:`** `build.py` блокирует root (`passwd --lock root`) и **удаляет пакет `sudo`** (`dpkg --purge sudo`). Все дальнейшие шаги (`init`, `prebuild`, `build`) идут от непривилегированного пользователя `vagrant`.
  4. Подготовка исходников (`srclibs`, `submodules`, `rm`, `patch`, `prebuild`).
  5. **Сканирование исходников (`scanner.scan_source`)** — до шага `build:`!
  6. Упаковка source tarball (`_src.tar.gz`) — F-Droid обязан публиковать полный tarball исходников.
  7. Выполнение `build:`, затем `gradle`/`maven`/`ant`/`buildjni` и `postbuild`.
  8. Опционально `scan_binary` (проверка APK через `dexdump` + `androguard` на трекеры/подписи/debuggable).
  9. Для Reproducible Builds (`Binaries:` / `binary:`): скачивается эталонный APK разработчика и выполняется побайтовое сравнение содержимого (`common.verify_apks`) с проверкой подписи по `AllowedAPKSigningKeys`.
  10. VM уничтожается (`vm.destroy()`).
- **Таймауты** (`fdroidserver/build.py`, строки 995–1015, дата доступа: 2026-12-17):
  - **По умолчанию на одну сборку:** `7200` секунд (**2 часа**). Переопределяется в рецепте полем `timeout:` (в секундах), но мейнтейнеры крайне неохотно одобряют многочасовые сборки из-за глобального окна цикла.
  - **Глобальный лимит цикла билдсервера:** `72 * 60 * 60` (**72 часа**) на все приложения в очереди.

### 1.3. Механика `scanner.py`: что ловится автоматически, а что — ревьюерами
Исходный код [`fdroidserver/scanner.py`](https://gitlab.com/fdroid/fdroidserver/-/raw/master/fdroidserver/scanner.py) (дата доступа: 2026-12-17) показывает важную техническую деталь:

- **Жёсткий белый список Maven-репозиториев (`allowed_repos`):** `repo1.maven.org`, `repo.maven.apache.org`, Google-зеркала Maven Central, `jitpack.io`, `oss.jfrog.org`, `central.sonatype.com`, `oss.sonatype.org`, `s01.oss.sonatype.org`, `clojars.org`, `s3.amazonaws.com/repo.commonsware.com`, `plugins.gradle.org/m2`, `maven.google.com` и локальный `file:///usr/share/maven-repo`. Любой другой URL в `.gradle`/`.gradle.kts` вызывает фатальную ошибку `unknown maven repo`.
- **Запрещённые бинарные расширения в дереве исходников:** `.a`, `.aar`, `.class`, `.dex`, `.gz`/`.tgz`, `.so*`, `.zip`, `.jar`, `.wasm`, а также файлы без расширения или с `.bin`/`.out`/`.exe`, если они бинарные (`is_binary`). **Важно:** расширения `.dll` и `.nupkg` прямо в списке расширений `scanner.py` не значатся (попадают только в эвристику `is_executable` или при ручном аудите), но **полагаться на это бессмысленно**: каждый новый рецепт в `fdroiddata` проходит ручной ревью, а наличие `.dll`/`.nupkg` в репо или загрузка их в `build:` немедленно отклоняется по Inclusion Policy.
- **Проверка lock-файлов (`DEPFILE`):** `Cargo.toml` → `Cargo.lock`, `pubspec.yaml` → `pubspec.lock`, `package.json` → lockfile. Для `*.csproj` / `packages.lock.json` поддержки нет.
- **Anti-Features** ([`f-droid.org/en/docs/Anti-Features/`](https://f-droid.org/en/docs/Anti-Features/), дата доступа: 2026-12-17): Anti-Features (`Ads`, `Tracking`, `NonFreeNet`, `NonFreeDep`, `NonFreeAssets`, `NonFreeAddons`, `TetheredNet`, `NoSourceSince`, `KnownVuln`, `DisabledAlgorithm`) **не** являются индульгенцией на проприетарный или не-из-исходников тулчейн/бинарники. Несобранные из исходников библиотеки ведут к отклонению, а не к флажку Anti-Feature.

---

## 2. Прецеденты не-Java тулчейнов в официальном каталоге

Изучение реальных рецептов и шаблонов в [`gitlab.com/fdroid/fdroiddata`](https://gitlab.com/fdroid/fdroiddata/-/tree/master/templates) (дата доступа: 2026-12-17) показывает, **как именно** не-Java стеки пробились в официальный каталог и где проходит красная линия.

| Тулчейн | Статус в F-Droid | Канонический рецепт / шаблон | Как решена проблема SDK / runtime | Как решена проблема зависимостей |
|---|---|---|---|---|
| **Flutter** | Официально поддерживается (сотни приложений) | [`templates/build-flutter.yml`](https://gitlab.com/fdroid/fdroiddata/-/raw/master/templates/build-flutter.yml), [`srclibs/flutter.yml`](https://gitlab.com/fdroid/fdroiddata/-/raw/master/srclibs/flutter.yml), [`com.viscouspot.gitsync.yml`](https://gitlab.com/fdroid/fdroiddata/-/raw/master/metadata/com.viscouspot.gitsync.yml) | **Явное исключение в Inclusion Policy.** Рецепт клонирует `github.com/flutter/flutter.git` через `srclibs: flutter@stable`, а `flutter` при сборке сам качает бинарный Dart SDK и Flutter Engine (C++/Skia/Impeller `.so`) с серверов Google. | `pub.dev` (Dart-пакеты — **исходный код**, не бинарники), обязателен `pubspec.lock`, `.pub-cache` чистится через `scandelete`. |
| **Rust** | Официально поддерживается (десятки приложений, Tauri, JNI) | [`com.safrone.trackexploder.yml`](https://gitlab.com/fdroid/fdroiddata/-/raw/master/metadata/com.safrone.trackexploder.yml), [`com.neuronencrypt.app.yml`](https://gitlab.com/fdroid/fdroiddata/-/raw/master/metadata/com.neuronencrypt.app.yml) | **Исключение в Inclusion Policy.** `apt-get install rustup` (из Debian) или `srclibs: rustup@...`, затем `rustup default <ver>` + `rustup target add aarch64-linux-android` (качает бинарный `rustc` и `std` с `static.rust-lang.org`). | `crates.io` — **исходный код** (обязателен `Cargo.lock`), всё компилируется локально `cargo ndk` / `cargo tauri`. |
| **Go** | Официально поддерживается | [`com.dobby.vpn.yml`](https://gitlab.com/fdroid/fdroiddata/-/raw/master/metadata/com.dobby.vpn.yml), [`proton.android.authenticator.fdroid.yml`](https://gitlab.com/fdroid/fdroiddata/-/blob/master/metadata/proton.android.authenticator.fdroid.yml) | Либо `golang-go` из Debian, либо **сборка Go из исходников в рецепте** (`srclibs: go@go1.24.3`, `pushd $$go$$/src && ./make.bash` — занимает ~2–3 минуты, используя Debian `golang-go` для bootstrap). | Go modules — **исходный код**, компилируется локально в `.aar`/`.so` (`gomobile` или `c-shared`). |
| **Python (Kivy / Buildozer / p4a)** | Официально поддерживается | [`templates/build-buildozer.yml`](https://gitlab.com/fdroid/fdroiddata/-/raw/master/templates/build-buildozer.yml), [`org.lufebe16.pysolfc.yml`](https://gitlab.com/fdroid/fdroiddata/-/raw/master/metadata/org.lufebe16.pysolfc.yml) | **Полная сборка интерпретатора CPython из исходников в рецепте:** `srclibs: cpython@...`, `python-for-android@...`, `buildozer@...`; собирается hostpython (`./configure && make`), затем `p4a` кросс-компилирует CPython и C-расширения (SDL2, SQLite, OpenSSL) под Android NDK. | Исходники из PyPI / git; бинарные Android-wheel'ы не нужны, p4a компилирует всё сам. |
| **Python (Chaquopy)** | **Фактически отсутствует / заблокирован** | [`github.com/chaquo/chaquopy`](https://github.com/chaquo/chaquopy) | Chaquopy использует собственный Maven-репозиторий (`chaquo.com/maven`) с прекомпилированным `libpython` и бинарными Android-wheel'ами. Не входит в `allowed_repos` `scanner.py` — требует сборки всего Chaquopy из исходников в локальный Maven-репо. | Прекомпилированные `.whl` с `chaquo.com` не проходят Inclusion Policy. |
| **React Native / Expo** | Официально поддерживается | [`templates/build-react-native.yml`](https://gitlab.com/fdroid/fdroiddata/-/raw/master/templates/build-react-native.yml), [`io.gothub.boxorg.yml`](https://gitlab.com/fdroid/fdroiddata/-/raw/master/metadata/io.gothub.boxorg.yml) | **Явное исключение для Hermes** в Inclusion Policy (`scanignore` на `hermesc`). Node.js/npm из Debian. Expo-модули принудительно переводятся на `buildFromSource: [".*"]`, а `local-maven-repo` удаляются (см. MR [`!50598`](https://gitlab.com/fdroid/fdroiddata/-/merge_requests/50598)). | `npm`/`pnpm` (JS-исходники + нативный C++/Java-код, собираемый Gradle/NDK). `node_modules` в `scandelete`. |
| **Godot** | Официально поддерживается | [`templates/build-godot.yml`](https://gitlab.com/fdroid/fdroiddata/-/raw/master/templates/build-godot.yml) | **«Build the toolchain first»:** `srclibs: Godot@<commit>`, в `build:` через `scons` собирается и Linux-редактор (`target=editor`), и Android export template (`target=template_release platform=android`), затем редактор экспортирует APK. | GDScript / C++ из исходников. (Godot C#/.NET-сборки в F-Droid отсутствуют.) |
| **C/C++ NDK** | Официально поддерживается | [`net.minetest.minetest.yml`](https://gitlab.com/fdroid/fdroiddata/-/raw/master/metadata/net.minetest.minetest.yml), [`org.fcitx.fcitx5.android.plugin.rime.yml`](https://gitlab.com/fdroid/fdroiddata/-/blob/master/metadata/org.fcitx.fcitx5.android.plugin.rime.yml) | NDK предустановлен/автоустанавливается по полю `ndk:`. Даже Haskell (`ghc`/`cabal-install` из Debian) применяется в `fcitx5` для оркестрации сборки C++-зависимостей из исходников. | Submodules / `srclibs` / Debian dev-пакеты. |
| **Kotlin/Native / KMP** | Ограниченно (KMP на JVM/Android работает) | [`com.dobby.vpn.yml`](https://gitlab.com/fdroid/fdroiddata/-/raw/master/metadata/com.dobby.vpn.yml) | Для Android KMP компилирует Kotlin в JVM-байткод (как обычный Kotlin/Gradle); `iosApp` удаляется в `rm:`. Нативные библиотеки под Android собираются через NDK/Go/Rust, не через Kotlin/Native (`konan`). | Maven Central / Google Maven. |
| **Xamarin / .NET** | **0 приложений** | [`fdroiddata#1529`](https://gitlab.com/fdroid/fdroiddata/-/issues/1529), [`wiki: Inclusion of Xamarin (.NET) apps`](https://gitlab.com/fdroid/wiki/-/wikis/Tips-for-fdroiddata-contributors/Inclusion-of-Xamarin-(.NET)-apps) | Официальная позиция wiki (обновлена Hans-Christoph Steiner 2025-10-22): *«Due to technical limitations of building the whole toolchain from source by fdroid.org itself, it's unlikely that Xamarin apps would be able to included in f-droid.org.»* | Единственный крупный кандидат — **Bitwarden** ([`rfp#114`](https://gitlab.com/fdroid/rfp/-/issues/114), [`!15353`](https://gitlab.com/fdroid/fdroiddata/-/merge_requests/15353), [`!19550`](https://gitlab.com/fdroid/fdroiddata/-/merge_requests/19550)) — попал в работу только после переписывания на нативный Kotlin. |

### Ключевой вывод из прецедента Flutter vs .NET
Почему Flutter прошёл, а .NET нет, хотя Flutter SDK тоже качает прекомпилированные бинарники (Dart VM, Skia/Impeller Engine) от Google?
1. **Экосистема пакетов:** в Flutter (`pub.dev`), Rust (`crates.io`), Go (modules), JS (`npm`) **пакеты распространяются как исходный код**. В .NET (`nuget.org`) **все пакеты — это скомпилированные бинарники** (`.dll` + нативные `.so` внутри `.nupkg`). Даже если дать исключение на сам .NET SDK, остаётся нерешённая проблема бинарных NuGet-зависимостей.
2. **Объём спроса:** на Flutter/Rust/RN написаны сотни популярных FOSS-приложений Android. По словам ключевого мейнтейнера `linsui` на [форуме F-Droid (март 2024)](https://forum.f-droid.org/t/why-isnt-c-net-maui-supported/24842) (дата доступа: 2026-12-17): *«We don't want to add more exceptions... Maybe only one or two FOSS apps use it.»*

---

## 3. Путь 1: Source-build .NET (`dotnet/dotnet` VMR) и пакет Ubuntu

### 3.1. Что реально собирает `dotnet/dotnet` (VMR)
Виртуальный монорепозиторий [`github.com/dotnet/dotnet`](https://github.com/dotnet/dotnet) и проект [`dotnet/source-build`](https://github.com/dotnet/source-build) (дата доступа: 2026-12-17) созданы специально для соблюдения правил Linux-дистрибутивов (Fedora, Red Hat, Ubuntu, Alpine). Однако проверка [`src/source-manifest.json`](https://raw.githubusercontent.com/dotnet/dotnet/main/src/source-manifest.json) (дата доступа: 2026-12-17) выявляет **два смертельных ограничения** для Android:

1. **В VMR НЕТ `dotnet/android` и `dotnet/maui`.** В `source-manifest.json` входят 22 репозитория: `arcade`, `aspnetcore`, `cecil`, `command-line-api`, `deployment-tools`, `diagnostics`, `efcore`, `fsharp`, `msbuild`, `nuget-client`, `roslyn`, `runtime`, `scenario-tests`, `sdk`, `source-build-assets`, `sourcelink`, `symreader`, `vstest`, `windowsdesktop`, `winforms`, `wpf`, `xdt`. Ни одного мобильного workload'а там нет.
2. **Source-built SDK ломает `dotnet workload install android` (`NETSDK1139`).** Как задокументировано в [Avalonia Android Docs](https://docs.avaloniaui.net/docs/platform-specific-guides/android) и [`AvaloniaUI/Avalonia#14897`](https://github.com/AvaloniaUI/Avalonia/issues/14897) (дата доступа: 2026-12-17), дистрибутивные source-build пакеты (`dotnet-sdk-8.0` / `dotnet-sdk-10.0` из Ubuntu/Fedora/Arch) намеренно собираются без проприетарных/не-source-built манифестов workload'ов — `android`, `maui-android`, `macos` отсутствуют, и попытка сборки выдаёт `error NETSDK1139: The target platform identifier android was not recognized`.

### 3.2. Ресурсы, таймаут и проблема bootstrap
- **Ресурсы VMR source-build** ([`dotnet/source-build/Documentation/system-requirements.md`](https://github.com/dotnet/source-build/blob/main/Documentation/system-requirements.md), дата доступа: 2026-12-17): минимум **80 ГБ диска** (~30 ГБ с `--clean-while-building`), минимум **8 ГБ RAM**, загрузка ~1.5 ГБ bootstrap-артефактов. На 2–4 vCPU полная сборка VMR занимает **от 2 до 5+ часов** — это пробивает дефолтный 2-часовой `timeout` билдсервера F-Droid и делает сборку SDK «внутри рецепта каждого приложения» неприемлемой.
- **Bootstrap-парадокс** ([`understanding-source-build.md`](https://github.com/dotnet/source-build/blob/main/Documentation/understanding-source-build.md), дата доступа: 2026-12-17): .NET компилирует сам себя. Для сборки VMR без готового N-1 source-built SDK требуется двухпроходный bootstrap (Stage 1 использует бинарный Microsoft SDK + `Private.SourceBuilt.Prebuilts`, Stage 2 пересобирает Stage 1). Полный source-bootstrap из C/C++ ([`dotnet/source-build#1930`](https://github.com/dotnet/source-build/issues/1930)) не существует.
- **Пакет Ubuntu как обход SDK:** в марте 2024 мейнтейнер `linsui` прямо подтвердил ([forum.f-droid.org/t/24842/20](https://forum.f-droid.org/t/why-isnt-c-net-maui-supported/24842), дата доступа: 2026-12-17): *«Yes, we have discussed that and we thought that installing dotnet from Ubuntu repo is good enough.»* В Ubuntu есть source-built пакеты [`dotnet-sdk-8.0`](https://packages.ubuntu.com/noble/dotnet-sdk-8.0) и [`dotnet-sdk-10.0`](https://packages.ubuntu.com/resolute-updates/dotnet-sdk-10.0) (дата доступа: 2026-12-17). **Но этот обход умирает на следующем же шаге:** когда `Licaon_Kter` в апреле 2024 попробовал собрать реальное приложение (`troonie.mobile`) с Ubuntu `dotnet-sdk` внутри Debian VM, сборка немедленно потребовала `dotnet workload install ...`, который начал качать бинарные `.nupkg` с `nuget.org` — и эксперимент был остановлен.

**Вывод по Пути 1:** получить чистый Linux .NET SDK через Ubuntu-пакет *можно* (и F-Droid это допускает), но собрать им Android-приложение через стандартный `net10.0-android` / `net11.0-android` **нельзя**, потому что `android` workload не является частью source-build и тянет бинарные workload packs от Microsoft.

---

## 4. Путь 2: Сборка Mono / `dotnet/android` из исходников в рецепте

Аналог Python (`build-buildozer.yml`, где CPython собирается из исходников через NDK) и Godot (`build-godot.yml`). Проверяем, воспроизводим ли этот трюк для `dotnet/android` (`github.com/dotnet/android`, бывший `xamarin-android`).

### 4.1. Что требуется для сборки `dotnet/android` на Linux
Проверка [`dotnet/android/Documentation/building/unix/dependencies.md`](https://github.com/dotnet/android/blob/main/Documentation/building/unix/dependencies.md) и [`unix/instructions.md`](https://github.com/dotnet/android/blob/main/Documentation/building/unix/instructions.md) (дата доступа: 2026-12-17):
- `dotnet/android` — это **не** один C-интерпретатор вроде CPython (100 КБ Makefile + 5 минут сборки). Это комплексная система, включающая:
  1. Кросс-компиляцию нативного runtime (`libmonosgen-2.0.so` / в .NET 11 уже CoreCLR, т.к. **в .NET 11 Mono для мобильных таргетов депрекейтирован и выдаёт `NETSDK1242`**, см. [`dotnet/source-build#5603`](https://github.com/dotnet/source-build/issues/5603) и [Microsoft Learn](https://learn.microsoft.com/it-it/dotnet/android/building-apps/build-properties), дата доступа: 2026-12-17);
  2. Сборку `Mono.Android.dll` (биндинги всего Android API) через генератор `generator` + `Java.Interop`;
  3. Сборку 17 NuGet-пакетов workload'а (Ref, Runtime по ABI, Sdk, MSBuild Tasks, R8/D8, `fastdevtools`).
- В процессе сборки `dotnet/android` сам:
  - требует официальный **Microsoft .NET SDK** (и preview-тулчейн),
  - провижинит зависимости через `xaprepare` (который на Unix рассчитан на Homebrew и качает десятки бинарных NuGet-пакетов, `openjdk`, `r8`, `bundletool` из интернета),
  - требует отдельной сборки `dotnet/runtime` для Android ABI (`arm64-v8a`, `armeabi-v7a`, `x86_64`), чтобы не качать `Microsoft.NETCore.App.Runtime.Mono.android-*` / `CoreCLR.android-*` с NuGet.

### 4.2. Сравнение с Python (`build-buildozer.yml`) и Godot (`build-godot.yml`)
- **CPython (`buildozer`):** чистый C99, компилируется `gcc`/`clang` из Debian + Android NDK за ~10–15 минут. Никакого self-hosting, никаких бинарных пакетных реестров.
- **Godot (`build-godot.yml`):** чистый C++, компилируется `scons` + `g++` + NDK за ~30–45 минут.
- **`dotnet/runtime` (Android) + `dotnet/android`:** требует .NET SDK (C# компилятор), десятки внутренних NuGet-пакетов (`Mono.Cecil`, `Humanizer`, `MSBuild`, `Java.Interop`, `Xamarin.AndroidTools`), сборку самого CoreCLR/Mono под Android NDK, затем генерацию `Mono.Android.dll` и MSBuild-задач. Даже при полном вендоринге всех исходников это **3–6+ часов сборки**, >40 ГБ диска и чудовищная хрупкость на каждом минорном обновлении .NET.

**Вывод по Пути 2:** теоретически (на бумаге) код `dotnet/runtime` и `dotnet/android` открыт (MIT), но практически собрать всю цепочку `dotnet/runtime (android)` + `dotnet/android` внутри одноразовой Debian VM F-Droid без бинарных NuGet-пакетов — **инженерно неподъёмно** (многие месяцы доработки build-системы под офлайн-режим и регулярная поломка при каждом релизе .NET). Кроме того, переход .NET 11 на CoreCLR для Android делает ставку на legacy Mono-сборку тупиковой.

---

## 5. Путь 3: Проблема NuGet-зависимостей (SQLite и экосистема)

Даже если представить, что .NET SDK + Android workload волшебным образом легализованы в F-Droid, остаётся **графовая проблема NuGet**.

### 5.1. Почему NuGet — не Maven и не crates.io
- `crates.io` (Rust), `pub.dev` (Dart), `npm` (JS), Go modules — распространяют **исходный код**.
- Maven Central — распространяет бинарные `.jar`/`.aar`, но F-Droid исторически принял Maven как неизбежный фундамент Android (иначе в каталоге не было бы ни одного Gradle-приложения), при этом жёстко ограничив список репозиториев в `scanner.py` и проверяя лицензии.
- **`nuget.org`** распространяет бинарные `.nupkg` (внутри скомпилированные `.dll` и нативные `.so`/`.dylib`). В `Inclusion Policy` и `scanner.py` `nuget.org` **не входит**. На форуме F-Droid (`t/24842`, 2024–2026) вопрос о добавлении `nuget.org` в trusted поднимался, но формального решения не принято: мейнтейнеры (`linsui`, `Licaon_Kter`) указывают, что у F-Droid нет инфраструктуры аудита NuGet-пакетов (аналога SUSS/Gradle-сканера) и нет критической массы FOSS-приложений.

### 5.2. Разбор реального графа зависимостей StudyBible (SQLite)
Типичный .NET-стек для локальной БД в StudyBible — `Microsoft.Data.Sqlite`:
- `Microsoft.Data.Sqlite` тянет `Microsoft.Data.Sqlite.Core` + `SQLitePCLRaw.bundle_e_sqlite3` ([Microsoft Learn](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/custom-versions), дата доступа: 2026-12-17).
- `SQLitePCLRaw.bundle_e_sqlite3` тянет `SQLitePCLRaw.core`, `SQLitePCLRaw.provider.e_sqlite3` и **`SourceGear.sqlite3`** (прекомпилированные `libe_sqlite3.so` для Android, собранные SourceGear — см. [`ericsink/SQLitePCL.raw`](https://github.com/ericsink/SQLitePCL.raw), дата доступа: 2026-12-17).
- Для сборки самого `SQLitePCLRaw` из исходников требуются `.NET SDK`, `dotnet-t4` (из NuGet!) и все мобильные workload'ы (iOS, Android, tvOS, MacCatalyst).

**Можно ли обойтись без NuGet для SQLite?**
- **Да, для тонкого слоя данных:** `sqlite3.c` (amalgamation, Public Domain) компилируется напрямую Android NDK (`clang`) в `libsqlite3.so` (как это делают C++/Rust/Python-рецепты в F-Droid). Со стороны C# вместо `Microsoft.Data.Sqlite` + `SQLitePCLRaw` пишется тонкий P/Invoke (`[LibraryImport("sqlite3")]`) объёмом ~300–500 строк — это одновременно убирает 100% NuGet-зависимостей по БД, снимает проблемы NativeAOT-совместимости [`dotnet/efcore#36068`](https://github.com/dotnet/efcore/issues/36068) и экономит память.
- **Но UI-фреймворк (MAUI / Avalonia / SkiaSharp)** тянет десятки NuGet-пакетов с нативными `.so` (`libSkiaSharp.so`, `libHarfBuzzSharp.so`, `Avalonia.*`, `Microsoft.Extensions.*`). Вендорить и собирать из исходников весь граф Avalonia + SkiaSharp + HarfBuzzSharp в одном рецепте `fdroiddata` — задача уровня отдельного Linux-дистрибутива.

---

## 6. Путь 4: Вклад в сам F-Droid (`fdroidserver` / `fdroiddata`)

### 6.1. История попыток и позиция мейнтейнеров
- **[`fdroiddata#1529`](https://gitlab.com/fdroid/fdroiddata/-/issues/1529) («build Xamarin apps on buildserver»):** открыт в 2018 году под Keepass2Android (`rfp#5`) и Bitwarden (`rfp#114`). Дебиан-RFP [`#900406`](https://bugs.debian.org/cgi-bin/bugreport.cgi?bug=900406) умер без мейнтейнера. Issue фактически заморожен.
- **[Wiki: Inclusion of Xamarin (.NET) apps](https://gitlab.com/fdroid/wiki/-/wikis/Tips-for-fdroiddata-contributors/Inclusion-of-Xamarin-(.NET)-apps):** последняя правка Hans-Christoph Steiner (`eighthave`, один из основателей/ключевых мейнтейнеров F-Droid) от **2025-10-22** — вердикт неизменен: *«unlikely that Xamarin apps would be able to included in f-droid.org»*, официальный совет — свой репо (как делал Bitwarden до переписывания на Kotlin).
- **[Forum: Why isn't C# .NET MAUI supported?](https://forum.f-droid.org/t/why-isnt-c-net-maui-supported/24842) (январь 2024 — октябрь 2026):** активная ветка с 33+ сообщениями. Позиция `linsui` (ключевой мейнтейнер `fdroiddata`):
  - Ubuntu `dotnet-sdk` — приемлемо как замена Debian-пакету;
  - `packages.microsoft.com` — неприемлемо;
  - `dotnet workload install ...` (качающий бинарники с NuGet) — наталкивается на отказ (`Licaon_Kter`: *«wait, did it just download random binaries from the Internet?»*);
  - Новые исключения в `Inclusion Policy` добавлять не хотят (*«We don't want to add more exceptions... Maybe only one or two FOSS apps use it»*).
  - Вопросы пользователей в марте и сентябре 2026 (`atsamd21`, `zer0v01d`) о том, дадут ли исключение для `maui-android` workload, остались **без положительного ответа**.

### 6.2. Что реально нужно для легализации .NET в F-Droid
1. **Патчи в `fdroidserver`:** поддержка `packages.lock.json` в `scanner.py` (`DEPFILE`), сканирование `.csproj`/`Directory.Packages.props` и бинарников `.dll` (внутри APK) в `scan_binary` на трекеры/проприетарные либы (аналог `dexdump` + SUSS для .NET-сборок).
2. **Политика (F-Droid Board / Core Contributors):** внесение в `Inclusion Policy` официального исключения для:
   - Ubuntu source-built `dotnet-sdk` (или Microsoft `dotnet-sdk` + `android` workload),
   - `nuget.org` как доверенного репозитория FLOSS-пакетов (аналогично Maven Central).
3. **Шаблон `templates/build-dotnet.yml`** + эталонный рабочий MR с реальным популярным приложением и Reproducible Build.

**Оценка объёма и вероятности:** техническая часть в `fdroidserver` — **4–8 человеко-недель**; политическое согласование исключения на `nuget.org` и бинарный `android` workload — **6–18 месяцев** с вероятностью принятия **10–20%** (без лоббирования со стороны 5–10 крупных FOSS-приложений, а их в .NET Android экосистеме сейчас нет).

---

## 7. Путь 5: Необычные альтернативы и проверка на жизнеспособность

### 7.1. Предкомпиляция C# (AOT) заранее + сборка только Java-обёртки в рецепте
- **Идея:** компилировать C#-логику заранее в `.so` (через NativeAOT / MonoAOT), коммитить `.so` в git, а в рецепте F-Droid собирать только Gradle/Java-обёртку.
- **Проверка:** **МЁРТВО.** `scanner.py` немедленно падает на любом `.so`/`.a` в дереве исходников (`shared library`). Запрещено напрямую *Inclusion Policy*: *«All binary dependencies... must originate either from source compilation or Debian repository downloads.»*
- **Прецеденты отклонений:**
  - [`fdroiddata!51866`](https://gitlab.com/fdroid/fdroiddata/-/merge_requests/51866) (Senda, 2026): даже прекомпилированный Mozilla GeckoView AAR с `maven.mozilla.org` заблокирован — требуется сборка из исходников, как в Fennec F-Droid.
  - [`fdroiddata#3926`](https://gitlab.com/fdroid/fdroiddata/-/work_items/3926): прекомпилированный `libpdfium` в Saber вызвал тикет на удаление/пересборку из исходников.
- **Обходы духа правил** (зашифровать `.so` как ассет, положить в `assets/` с расширением `.dat`, сгенерировать гигантский массив байт в `.c` файле, libhoudini-подобные трюки): **гарантированный перманентный бан** на ручном ревью + нарушение раздела *Policy Enforcement* (*«persistent offenders... permanent content removal»*).

### 7.2. Транспиляция C# → Java/Kotlin исходники или JVM-байткод
Проверка реального состояния инструментов на 2026 год:
- **CS2J** ([`github.com/twiglet/cs2j`](https://github.com/twiglet/cs2j), форк [`MathieuBlond-Ijinus/cs2j`](https://github.com/MathieuBlond-Ijinus/cs2j), дата доступа: 2026-12-17): открытый (MIT) транспилятор C# → Java. **Мёртв для современного C#:** рассчитан на старый C#/.NET Framework, не поддерживает LINQ, `async`/`await`, `Span<T>`, `record`, современные фичи C# 8–14. Сам написан на C# (требует Mono для запуска).
- **Sharpen** (Db4Objects): транспилятор в **обратную** сторону — Java → C# (для портирования db4o/Lucene). Для задачи C# → Java не подходит.
- **Mainsoft Grasshopper / Net2Java / dot42:** коммерческие/исторические проекты 2005–2014 годов, давно мертвы или проприетарны.
- **CS2X** ([`github.com/zezba9000/CSharpTranspiler`](https://github.com/zezba9000/CSharpTranspiler)): заброшенный эксперимент на Roslyn.
- **RemObjects Elements (Hydrogene / Cooper)** ([`remobjects.com/hydrogene`](https://remobjects.com/hydrogene), дата доступа: 2026-12-17): компилирует C# напрямую в JVM/Android DEX байткод, **но это закрытый коммерческий проприетарный компилятор** — 100% запрещён в F-Droid (*«proprietary build tools are strictly forbidden»*).

**Вывод:** живого FLOSS-транспилятора современного C# в Java/Kotlin в 2026 году **не существует**.

### 7.3. Транспиляция IL → C (`IL2C`) + сборка C через NDK
- **IL2C** ([`github.com/kekyo/IL2C`](https://github.com/kekyo/IL2C), дата доступа: 2026-12-17): переводит ECMA-335 CIL в читаемый C-код.
- **Проверка:** статус `experimental`, последняя целевая база — `.NET 4.5 / .NET Core 2.0 / 3.1`, не поддерживает современный BCL, `async`/`await`, generics в полном объёме. К тому же сам перевод `C# → IL → C` должен выполняться на билдсервере (если коммитить сгенерированный C-код в репо без пересборки из C# — это «обфусцированный/сгенерированный исходник», F-Droid требует собирать из *предпочтительной формы для модификации* — preferred form for modification). **Нежизнеспособно.**

### 7.4. NativeAOT в `.so` + тонкая Java/Kotlin Android-оболочка
- **Идея:** отказаться от `dotnet/android` (MAUI/Avalonia) и его бинарного workload'а; UI сделать на тонком Kotlin/Java (или нативном Surface/Canvas через JNI), а бизнес-логику/движок StudyBible на C# компилировать в `libstudybible.so` через NativeAOT (`PublishAot=true`, `NativeLib=Shared`, `[UnmanagedCallersOnly]`).
- **Проверка (статус .NET 10/11 на 2026-12-17):**
  - В .NET 11 официальный NativeAOT для Android всё ещё имеет статус **experimental** ([DotVocate](https://dotnetevangelist.net/stories/dotnet-11-android-coreclr-nativeaot-test-window), [`dotnet/android#9784`](https://github.com/dotnet/android/issues/9784), дата доступа: 2026-12-17) и для кросс-компиляции требует `PublishAotUsingRuntimePack=true` ([`dotnet/android#9815`](https://github.com/dotnet/android/pull/9815)), то есть **скачивания бинарного runtime pack `Microsoft.NETCore.App.Runtime.NativeAOT.linux-bionic-arm64` с NuGet**.
  - Таким образом, **на стандартном .NET SDK проблема F-Droid НЕ исчезает**: `PublishAot` под Android всё равно качает бинарный пакет Microsoft с NuGet.
  - **Единственный вариант с реальным заделом** — заменить `dotnet publish -p:PublishAot` на standalone C#-to-native компилятор (`bflat`, см. гл. 9), если удастся согласовать его как build-tool exception (как `rustup`) или собрать из исходников. Но это всё равно упирается в политику F-Droid.

---

## 8. Глубокий разбор `csharpc` (`jonathanperis/csharpc`)

Проверка по первоисточникам: [сайт](https://jonathanperis.dev/csharpc/), [GitHub repo](https://github.com/jonathanperis/csharpc), GitHub API (`repos`, `contributors`, `search/issues`), [`02-architecture`](https://jonathanperis.dev/csharpc/docs/02-architecture), [`04-runtime`](https://jonathanperis.dev/csharpc/docs/04-runtime), [`06-roadmap`](https://jonathanperis.dev/csharpc/docs/06-roadmap), [`18-compatibility`](https://jonathanperis.dev/csharpc/docs/18-compatibility), [`20-status`](https://jonathanperis.dev/csharpc/docs/20-status), [`16-interop-io`](https://jonathanperis.dev/csharpc/docs/16-interop-io), [`Csharpc.csproj`](https://raw.githubusercontent.com/jonathanperis/csharpc/main/src/Csharpc/Csharpc.csproj), [`src/runtime/gc.c`](https://raw.githubusercontent.com/jonathanperis/csharpc/main/src/runtime/gc.c), [`src/runtime/threads.c`](https://raw.githubusercontent.com/jonathanperis/csharpc/main/src/runtime/threads.c), [`src/runtime/pinvoke.c`](https://raw.githubusercontent.com/jonathanperis/csharpc/main/src/runtime/pinvoke.c) (дата доступа всех ссылок: 2026-12-17).

### 8.1. Лицензия, зрелость, bus factor и активность
- **Лицензия:** **MIT** (открытая, совместимая с F-Droid).
- **Возраст и активность:** репозиторий создан **2026-10-22** (проекту ровно **~8 недель** на 2026-12-17!). При этом темп разработки феноменальный: **3 259+ коммитов**, 780+ закрытых issues/PR, последний push — **2026-12-17** (сегодня). Версия: `0.1.0-alpha`.
- **Bus factor = 1:** данные GitHub Contributors API показывают:
  - `jonathanperis` — **3 206 коммитов (98.4%)**;
  - `filipnavara` (известный .NET/eM Client разработчик) — 24 коммита;
  - `renovate[bot]` — 23;
  - `slang25` — 6.
  - Звёзд: 56, форков: 5.
- **Витрина или реальный проект?** **Это реальный, технически впечатляющий компилятор, а не фейковая витрина:**
  - Пройдены вехи M0–M7: 997 дифференциальных тестов, 453 теста соответствия, self-hosting (компилирует сам себя с Roslyn из IL за 4:25 на `-O0` и 14:49 на `-O2`), **247/249 (99.2%)** паритет с NativeAOT на корпусе `dotnet/samples` + `dotnet/docs`, прохождение unmodified ASP.NET Core TechEmpower (212 лучше / 224 ничья / 20 хуже из 456 метрик против NativeAOT, 0 ошибок на 37 уровнях нагрузки).
  - Но при этом это **2-месячный соло-проект в статусе `0.1.0-alpha`**, построенный (судя по темпу 3 200 коммитов за 56 дней и правилам в `AGENTS.md` — «zero AI attribution») с интенсивным применением ИИ-агентов. Промышленной зрелости (production battle-testing, стабильных ABI-гарантий, сообщества мейнтейнеров) у него пока нет.

### 8.2. Таргеты и реальность кросс-компиляции под Android (`aarch64-linux-android` / bionic)
- **Официальные таргеты:** `x86_64-unknown-linux-gnu`, `aarch64-unknown-linux-gnu`, `arm64-apple-macosx`, `x86_64-w64-windows-gnu`, `wasm32-wasip1`. **Android отсутствует.** Поиск по всем issues/PR репозитория (`android OR bionic OR mobile`) дал **0 issues про порт на Android**; в `06-roadmap.md` Android даже не стоит в планах (M8–M9 — это форк `dotnet/dotnet` для `PublishAot` на серверных/десктопных ОС). В PR #531 `OperatingSystem.IsAndroidVersionAtLeast` просто захардкожен в `false`.
- **Аудит `src/runtime/` (`csrt`) на привязку к glibc vs bionic:**
  1. **`gc.c` (критично!):**
     - `SIG_SUSPEND = SIGPWR`, `SIG_RESUME = SIGXCPU` — на Android/bionic работают, **но** конфликтуют с ART/JVM, если `.so` загружена в процесс Android-приложения (ART сам использует сигналы для своего GC и safepoints — нужна координация или альтернативные RT-сигналы `SIGRTMIN+n`).
     - **`tls_bounds()` через `dl_iterate_phdr` и `info->dlpi_tls_data`:** в glibc `dlpi_tls_data` отдаёт адрес TLS-блока текущего потока; **в Android bionic `dlpi_tls_data` исторически отсутствует/не заполняется** (в старых API поля нет вообще, в новых поведение отличается от glibc) — сканирование `[ThreadStatic]` корней сломается и потребует отдельной реализации под bionic.
     - **`mallopt` / `malloc_trim`:** уже обёрнуты в `#if defined(__GLIBC__)`, fallback (`CSRT_HAS_LARGE_CACHE`) есть.
     - **`pthread_getattr_np` + `pthread_attr_getstack`:** в bionic поддерживается, ОК.
     - **4 GiB виртуальная арена (`ARENA_SIZE = 4 GiB` через `mmap(PROT_NONE, MAP_NORESERVE)`):** на 64-битном `aarch64` Android обычно проходит, на 32-битном `armeabi-v7a` отключается (`CSRT_HAS_ARENA = 0`).
  2. **`threads.c`:** `pthread_setname_np` и `flockfile` в bionic есть; `cgroup_cpu_limit` читает `/proc/self/mountinfo` (на Android может быть закрыт SELinux, но там есть безопасный fallback).
  3. **`pinvoke.c`:** `dlopen(..., RTLD_LAZY | RTLD_GLOBAL)` и `/proc/self/exe` — на Android внутри `.so` `/proc/self/exe` указывает на `/system/bin/app_process64`, а не на директорию с нативными библиотеками APK (`lib/arm64-v8a`), поэтому поиск соседних `.so` в `app_directory()` не сработает (нужен `dladdr` на саму `.so` или стандартный поиск Android linker namespace).
  4. **Corelib / `SystemNative.cs` / ICU:** Linux-ветка захардкожена на `libicuuc.so.NN` и константы glibc (`statx`, `errno`, `O_CREAT`, `dirent` layout). В bionic системный ICU имеет нестабильный ABI (Android API 31+ даёт `libicu.so` с C-API без суффиксов версий, либо нужно `InvariantGlobalization=true` / свой ICU).
  5. **Фреймворковый IL (`Microsoft.NETCore.App`):** `csharpc` режет `CsharpcUpstream.dll` из Linux-сборки `System.Private.CoreLib.dll` и линкует нативные шимы (`libSystem.Native.a`, `libSystem.IO.Compression.Native.a`) из Linux NativeAOT pack. Для Android их пришлось бы пересобирать под Android NDK.

**Оценка порта `csharpc` на Android `arm64-v8a` (`.so`):** технически **реально** (порядка **3–6 человеко-недель** системного C/LLVM-инженера: поправить `Toolchain.cs` под NDK `clang`, починить `tls_bounds` и сигналы в `gc.c`, `dladdr` в `pinvoke.c`, `InvariantGlobalization` и NDK-шимы), **но** придётся поддерживать собственный форк быстро меняющегося компилятора (50+ коммитов в день).

### 8.3. JNI / интероп с Android API
- Никакого встроенного Java/Kotlin/JNI-интеропа (аналога `Java.Interop` / `Mono.Android`) в `csharpc` нет.
- Однако в `csharpc` **уже реализован Native Hosting** (`04-runtime.md`, `16-interop-io.md`): `--nativelib` (сборка `.so`), `--export-unmanaged-entrypoints` и `[UnmanagedCallersOnly(EntryPoint = "...")]` с автоинициализацией `csrt_init_once` и `csrt_gc_attach_native_thread` для внешних потоков.
- Это означает, что гипотетический Android-порт `csharpc` смог бы экспортировать C-функции `Java_com_studybible_...` напрямую для JNI (или работать через тонкую C/JNI-прослойку к `ANativeWindow` / `SQLite` / Accessibility bridge), но **всю обвязку Android API (Activity, Surface, TalkBack/Accessibility, Intents) придётся писать на Kotlin/Java**.

### 8.4. Bootstrap-проблема для F-Droid (КЛЮЧЕВОЙ ВОПРОС)
**Может ли `csharpc` стать ключом к F-Droid через чистый source-build?**
Проверка [`src/Csharpc/Csharpc.csproj`](https://raw.githubusercontent.com/jonathanperis/csharpc/main/src/Csharpc/Csharpc.csproj) и [`global.json`](https://raw.githubusercontent.com/jonathanperis/csharpc/main/global.json) (дата доступа: 2026-12-17) даёт **однозначный ответ: НЕТ.**

Вот почему:
1. **Зависимость от .NET 11 SDK:** `global.json` жёстко фиксирует `"version": "11.0.100"`. Сам `csharpc` написан на C# 14 (preview) и собирается через `dotnet build`.
2. **Прямые бинарные NuGet-зависимости при сборке самого `csharpc`:**
   - `<PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="5.12.0-1.26578.111" />` (Roslyn с NuGet),
   - `<PackageDownload Include="Microsoft.NET.ILLink.Tasks" />`,
   - `<PackageDownload Include="Microsoft.NETCore.App.Crossgen2.*" />`,
   - `<PackageDownload Include="Microsoft.NETCore.App.Runtime.linux-arm" />` (вытаскивает 32-битный `System.Private.CoreLib.dll` с проверкой подписи Microsoft в `nuget-signers.txt`!).
3. **Зависимость от бинарного Framework IL (.NET 11):** даже при запуске prebuilt-бинарника `csharpc` не компилирует стандартную библиотеку из C#-исходников — он **снимет срез (`CsharpcUpstream.dll`) и компилирует IL напрямую из бинарных DLL `.NET 11 shared framework`** (`System.Private.CoreLib.dll`, `System.Linq.dll`, `System.Text.Json.dll`, `System.IO.*.dll`).
4. **Нет C/C++ bootstrap-цепочки:** M6 («self-hosting») означает, что *уже собранный* `csharpc` может пересобрать себя за 15 минут (требуя 11.8 ГБ RAM!), но для получения Stage-0 компилятора всё равно нужен `.NET 11 SDK` + бинарный Roslyn + бинарный Framework IL. В терминах F-Droid это **та же самая** проблема bootstrap, что у обычного .NET, только усугублённая bleeding-edge версией `.NET 11` (которой нет даже в стабильном Debian, а в Ubuntu она только появилась/в разработке) и зависимостью от `libLLVM-18`.

### 8.5. Память и размер бинарника на реальном приложении (бюджет 150 МБ)
- **Hello World 28 KiB** — это честная цифра для тривиальной консольной программы с агрессивным whole-program LTO dead-stripping.
- **На реальных приложениях разрыв по размеру с NativeAOT резко сокращается**, а вот **преимущество по RSS (RAM) сохраняется**:
  - Медиана по 247 приложениям Microsoft: `286 KiB` против `1 338 KiB` у NativeAOT (максимум `7.18 MiB` vs `7.51 MiB`).
  - Реальный крупный стек (**TechEmpower ASP.NET Core Platform** — Kestrel + Npgsql + RazorSlices + System.Text.Json): размер бинарника **`15.90 MiB` против `16.18 MiB`** у NativeAOT (разница всего **1.7%**!), **но** рабочий Peak RSS под нагрузкой в **1.1×–5.9× ниже**, а idle RSS — ~`38.5 MiB` (почти паритет с `37.5 MiB` у NativeAOT).
  - Важный нюанс для мобильного бюджета 150 МБ: в `csrt/gc.c` минимальный порог сборки мусора `MIN_TRIGGER` по умолчанию **32 MiB** (настраивается через `CSRT_GC_TRIGGER_MB`), а GC — **консервативный не-перемещающий mark-sweep** (подвержен фрагментации кучи при долгой жизни мобильного приложения с частой загрузкой/выгрузкой глав и словарей, хотя есть opt-in `--gc-nursery` и 500 ms idle trimmer с `madvise`).
- **Время и память на компиляцию:** на большом приложении (eM Client, 886K методов после тримминга — [`issue #93`](https://github.com/jonathanperis/csharpc/issues/93)) `csharpc` требовал **16 ГБ RAM и 17.8 минут**, а на TechEmpower — 84 с против 27 с у NativeAOT. Для StudyBible (на порядок меньше) это будут единицы минут и 2–4 ГБ RAM.

### 8.6. Риски внедрения и совместимость со стеком StudyBible
- **`System.Text.Json` с source-gen (`[JsonSerializable]`):** **заведётся** — `System.Text.Json.SourceGeneration.dll` вшит в `csharpc`, а сам `System.Text.Json` компилируется из Framework IL (подтверждено на TechEmpower и 247-app корпусе, PR #658).
- **`Microsoft.Data.Sqlite`:** **высокий риск проблем.** `Microsoft.Data.Sqlite` сам по себе имеет открытые проблемы с NativeAOT/триммингом ([`dotnet/efcore#36068`](https://github.com/dotnet/efcore/issues/36068), [`#29725`](https://github.com/dotnet/efcore/issues/29725): рефлексивная инициализация `SQLitePCL.Batteries_V2.Init()` через `Type.GetType`). В `csharpc` прямое `Type.GetType` по непомеченным типам и динамический провайдер сломаются. При этом **прямой P/Invoke к `libsqlite3.so` через `[LibraryImport]`** в `csharpc` заведётся идеально и без накладных расходов.
- **Продуктовые риски:** bus factor = 1, проекту 2 месяца, привязка к `.NET 11` / `C# 14 preview`, отсутствие Android-таргета, нестабильный GC для долгих мобильных сессий.

### 8.7. Итоговый вердикт по `csharpc`
- **(а) Как инструмент сборки для F-Droid-пути:** **НЕТ.** Не решает проблему bootstrap (сам зависит от .NET 11 SDK, NuGet-пакетов Roslyn и бинарного Framework IL) и не имеет Android-таргета.
- **(б) Как замена/дополнение NativeAOT для StudyBible сейчас:** **НЕТ.** Нет Android/bionic, bus factor = 1, возраст 2 месяца (`0.1.0-alpha`).
- **(в) Как интересный проект, за которым стоит следить:** **ДА (приоритетно наблюдать в 2027).** Инженерный уровень выдающийся; если автор доведёт M8 (форк `dotnet/dotnet` под `PublishAot`) и появятся внешние мейнтейнеры + bionic-таргет, это может стать сильнейшим AOT-бэкендом для .NET, но не для F-Droid.

---

## 9. Аналоги `csharpc` в мире C#/.NET (C# → native)

Для полноты картины проверены все существующие и исторические решения компиляции C# в нативный код:

| Решение | Подход | Лицензия | Статус (2026) | Android (bionic) | Решает проблему F-Droid? |
|---|---|---|---|---|---|
| **Official .NET NativeAOT** (`dotnet/runtime` ILC + RyuJIT) | IL → native (RyuJIT), свой компактный CoreCLR GC/runtime | MIT | Production (Linux/Win/macOS/iOS); **Android — experimental** в .NET 11 | Experimental (`PublishAot=true`, NDK r27+) | **Нет** — качает бинарный `Runtime.NativeAOT` pack с NuGet; bootstrap требует .NET SDK. |
| **[`bflat`](https://github.com/bflattened/bflat)** (`bflattened/bflat`) | Roslyn + форк `dotnet/runtime` (NativeAOT ILC) в одном Go-подобном CLI (`bflat build --os:linux --libc:bionic --target:shared`) | **MIT** | Живой, зрелый (4k★), поддерживается Michal Strehovský (один из авторов NativeAOT) | **ДА — из коробки** (`arm64 bionic`, Android API 21, `.so` через `--target:shared`) | **Частично ближе всех, но всё равно НЕТ без исключения:** сам `bflat` бутстрапится через .NET SDK ([`BUILDING.md`](https://github.com/bflattened/bflat/blob/master/BUILDING.md)) и собирает свой форк `bflattened/runtime`. Для F-Droid нужно исключение на `bflat` как prebuilt-компилятор (аналог `rustup`). |
| **[`csharpc`](https://github.com/jonathanperis/csharpc)** | Roslyn CFG + IL → LLVM 18 + свой C11 runtime (`csrt`) | MIT | Активная альфа (`0.1.0-alpha`, 2 мес., bus factor 1) | **Нет** | **Нет** (зависит от .NET 11 SDK + Roslyn NuGet + Framework IL). |
| **[`NativeAOT-LLVM`](https://github.com/dotnet/runtimelab/tree/feature/NativeAOT-LLVM)** | Экспериментальная ветка `dotnet/runtimelab`: NativeAOT ILC → LLVM | MIT | Живой эксперимент, **только WebAssembly/WASI** | **Нет** (и не планируется) | **Нет** (не для Android, экспериментальный NuGet-фид). |
| **[RemObjects Elements / Island](https://www.remobjects.com/Island)** | Собственный компилятор C# (Hydrogene) → LLVM → native (Island) или JVM/DEX (Cooper) | **Проприетарная (коммерческая)** | Живой коммерческий продукт | **Да** (Android NDK и DEX) | **Абсолютно НЕТ** — проприетарный компилятор запрещён Inclusion Policy. |
| **Unity IL2CPP / Burst** | IL → C++ (IL2CPP) или LLVM (Burst) | **Проприетарная** | Production внутри Unity | Да (только внутри Unity) | **Абсолютно НЕТ** — закрытый код, привязка к Unity. |
| **Mono AOT / Mono-LLVM** (`dotnet/runtime`) | IL → Mono/LLVM AOT + Mono runtime | MIT | **Депрекейтирован для мобильных в .NET 11** (`NETSDK1242`) | До .NET 10 включительно | **Нет** (требует `dotnet/android` + NuGet workload packs). |
| **[`IL2C`](https://github.com/kekyo/IL2C)** | IL → C исходники | Apache-2.0 / MIT | Заброшенный эксперимент (.NET Core 2.0/3.1) | Теоретически через NDK, но нет BCL | **Нет** (несовместим с современным C#/.NET). |
| **LLILC / CoreRT** | IL → LLVM / ранний AOT | MIT | **Архивированы / мертвы** (CoreRT стал NativeAOT) | Нет | **Нет.** |

**Главный вывод по аналогам:** единственный реально работающий открытый инструмент класса «скомпилировать C# в Android `arm64-v8a` `.so` без `dotnet/android` workload» — это **`bflat`**. Но и он не устраняет требование к F-Droid дать исключение на компилятор (как для `rustup`), а также не решает проблему UI (UI всё равно придётся делать на Kotlin/Java или через JNI/C++ рендерер).

---

## 10. Вердиктная матрица

| Путь | Технически возможно? | Буква политики F-Droid | Дух политики F-Droid | Объём работ (чел.-нед.) | Вероятность принятия мейнтейнерами | Поддерживаемость вдолгую |
|---|---|---|---|---|---|---|
| **1. Ubuntu `dotnet-sdk` + `dotnet workload install android`** | Да (внутри VM) | **Нет** (workload качает бинарники с NuGet) | **Нет** | 1–2 | **< 5%** (уже отклонено `Licaon_Kter` в 2024) | Низкая (зависимость от Ubuntu PPA в Debian) |
| **2. Полный source-build `dotnet/dotnet` VMR + `dotnet/android` в рецепте** | На грани невозможного (таймаут 2ч, >40 ГБ, bootstrap) | Частично (Stage 1 bootstrap всё равно бинарный) | Да | 25–50+ | **~15%** (если влезет в таймаут — маловероятно) | **Катастрофическая** (ломается каждый релиз .NET) |
| **3. Вклад в F-Droid (исключение для .NET SDK + `nuget.org` в `Inclusion Policy` + патчи `scanner.py`)** | Да | Да (после правки политики) | Спорно (расширение списка исключений) | 6–12 (код) + 6–18 мес. (лобби) | **10–20%** | Высокая (если примут) |
| **4. Kotlin/Java shell + C# core через `bflat` (`.so`, без NuGet, `sqlite3.c` через NDK)** | **Да** | **Нет** (пока `bflat` не в списке исключений, как `rustup`) | **Близко к «Да»** (100% исходники app + `sqlite3.c`, исключение только на компилятор) | 8–16 (перенос UI в Kotlin + C-ABI + диалог с F-Droid) | **25–40%** (если доказать `bflat` как аналог `rustup` и собрать его из Ubuntu `dotnet-sdk` или добиться исключения) | Средняя (зависимость от `bflat`, двойной стек Kotlin + C#) |
| **5. `csharpc` (порт на Android + F-Droid)** | Порт: да (3–6 нед.); F-Droid: **нет** (bootstrap .NET 11 + NuGet) | **Нет** | **Нет** (пока бутстрапится от .NET 11) | 15–30+ | **< 5%** | **Очень низкая** (bus factor 1, альфа 2 мес.) |
| **6. Транспиляция C#→Java (`CS2J`) / IL→C (`IL2C`)** | **Нет** (инструменты мертвы для современного C#) | Да (если запускать в рецепте) | Да | Бесконечно (писать свой транспилятор) | 0% | Нулевая |
| **7. Предкомпиляция `.so` заранее / маскировка бинарников** | Да | **Жёсткое Нет** (`scanner.py` + `Inclusion Policy`) | **Жёсткое Нет** (бан) | 1 | **0%** | Нулевая |
| **8. Оставить Flutter (или переписать ядро на Rust + UI на Kotlin/Flutter)** | **Да (уже работает в F-Droid)** | **Да** | **Да** | 0 (если остаться на Flutter) / 12–24 (Kotlin+Rust) | **95%+** | **Высокая** |

---

## 11. Рекомендуемый маршрут и честный итог

### Честный ответ на горизонт 1–2 лет
Если StudyBible переписывается на **полноценный .NET для Android (MAUI / Avalonia / .NET for Android с NuGet-зависимостями)**, то **официальный каталог `f-droid.org` на горизонте 2026–2028 годов объективно недостижим**. Ни один из исследованных технических обходов не снимает одновременно три блокера: бинарный `android` workload (вне VMR), недоверенный `nuget.org` и политическое нежелание F-Droid расширять список исключений ради 1–2 приложений.

Принимая решение о миграции на .NET, владелец проекта должен заложить как факт: **выбор .NET for Android = потеря официального `f-droid.org`** (остаются только отклонённые в рамках этого ТЗ свой репо / IzzyOnDroid / GitHub Releases / Google Play).

### Многоступенчатый маршрут (если цель — и C#, и официальный F-Droid)

1. **Решение на развилке (сейчас, до начала миграции):**
   - Определить жёсткий приоритет: что важнее для продукта — **официальный F-Droid** или **полный переход на .NET/Avalonia/MAUI**. Совместить оба требования «в лоб» нельзя.
   - Если официальный F-Droid — **необсуждаемое требование**:
     - **Вариант А (прагматичный, уже проверенный в проекте):** сохранить стек с **100% поддержкой F-Droid** — Flutter + Rust-движок (в `fdroiddata` уже есть рабочие рецепты `flutter` + `rustup`/`cargo`, например [`com.viscouspot.gitsync.yml`](https://gitlab.com/fdroid/fdroiddata/-/raw/master/metadata/com.viscouspot.gitsync.yml)) или Kotlin/Compose + Rust-движок.
     - **Вариант Б (единственный шанс остаться на C# для бизнес-логики):** архитектура **Kotlin UI + C# core (`.so`) через `bflat` (`arm64 bionic`)** с **нулевым** количеством NuGet-пакетов (`sqlite3.c` собирается NDK, вместо `Microsoft.Data.Sqlite` — свой тонкий `[LibraryImport]` P/Invoke).
2. **Если выбран Вариант Б — сначала дешёвая политическая разведка (1–2 недели, до написания кода):**
   - Открыть предметный тред на `forum.f-droid.org` / issue в `fdroiddata` с **минимальным прототипом** (Hello World Kotlin + `bflat` `.so` + `sqlite3.c` из исходников, Reproducible Build) и задать прямой вопрос `linsui` и `eighthave`: *«Примете ли вы рецепт, где нет NuGet и нет `dotnet/android`, а `bflat` используется как единый MIT-компилятор (аналог `rustup`) или собирается из Ubuntu `dotnet-sdk`?»*
   - Получить письменное «да/нет» **до** инвестиций в миграцию. Если ответ «нет» — закрыть тему .NET + официальный F-Droid окончательно.
3. **Параллельно (наблюдение, 0 затрат):**
   - Отслеживать в 2027 году два события: (а) появление `dotnet-sdk` в официальном **Debian `main`** (пока его там нет — только в Ubuntu и в репо Microsoft) и (б) развитие вехи M8 у `csharpc` и статус Android NativeAOT в .NET 11/12. До прорыва хотя бы по Debian `main` + доверенному статусу workload/NuGet ситуация в F-Droid не изменится.

---

## Источники (все проверены 2026-12-17)

1. F-Droid Inclusion Policy: https://f-droid.org/en/docs/Inclusion_Policy/
2. F-Droid Anti-Features: https://f-droid.org/en/docs/Anti-Features/
3. F-Droid Build Metadata Reference: https://f-droid.org/docs/Build_Metadata_Reference
4. F-Droid Reproducible Builds: https://f-droid.org/docs/Reproducible_Builds
5. F-Droid Wiki — Inclusion of Xamarin (.NET) apps: https://gitlab.com/fdroid/wiki/-/wikis/Tips-for-fdroiddata-contributors/Inclusion-of-Xamarin-(.NET)-apps
6. F-Droid `fdroidserver/build.py`: https://gitlab.com/fdroid/fdroidserver/-/raw/master/fdroidserver/build.py
7. F-Droid `fdroidserver/scanner.py`: https://gitlab.com/fdroid/fdroidserver/-/raw/master/fdroidserver/scanner.py
8. F-Droid `buildserver/Vagrantfile`: https://gitlab.com/fdroid/fdroidserver/-/raw/master/buildserver/Vagrantfile
9. F-Droid `buildserver/provision-apt-get-install`: https://gitlab.com/fdroid/fdroidserver/-/raw/master/buildserver/provision-apt-get-install
10. F-Droid Forum — Why isn't C# .NET MAUI supported? (2024–2026): https://forum.f-droid.org/t/why-isnt-c-net-maui-supported/24842
11. F-Droid Data Issue #1529 (build Xamarin apps on buildserver): https://gitlab.com/fdroid/fdroiddata/-/issues/1529
12. F-Droid Data Templates (Flutter, Buildozer, Godot, React Native): https://gitlab.com/fdroid/fdroiddata/-/tree/master/templates
13. F-Droid Data прецеденты отклонений/обсуждений: https://gitlab.com/fdroid/fdroiddata/-/merge_requests/51866 (Senda), https://gitlab.com/fdroid/fdroiddata/-/work_items/3926 (Saber), https://gitlab.com/fdroid/fdroiddata/-/merge_requests/19550 (Bitwarden)
14. `.NET` VMR `source-manifest.json`: https://raw.githubusercontent.com/dotnet/dotnet/main/src/source-manifest.json
15. `.NET` source-build docs & issues: https://github.com/dotnet/source-build/blob/main/Documentation/understanding-source-build.md, https://github.com/dotnet/source-build/blob/main/Documentation/system-requirements.md, https://github.com/dotnet/source-build/issues/5603 (`NETSDK1242`)
16. Ubuntu source-built `.NET` packages: https://packages.ubuntu.com/noble/dotnet-sdk-8.0, https://packages.ubuntu.com/resolute-updates/dotnet-sdk-10.0
17. Avalonia Android Docs & `NETSDK1139`: https://docs.avaloniaui.net/docs/platform-specific-guides/android, https://github.com/AvaloniaUI/Avalonia/issues/14897
18. `dotnet/android` build docs & NativeAOT issues: https://github.com/dotnet/android/blob/main/Documentation/building/unix/dependencies.md, https://github.com/dotnet/android/issues/9784, https://github.com/dotnet/android/pull/9815
19. `Microsoft.Data.Sqlite` & `SQLitePCLRaw` NativeAOT: https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/custom-versions, https://github.com/ericsink/SQLitePCL.raw, https://github.com/dotnet/efcore/issues/36068
20. `csharpc` (первоисточники): https://jonathanperis.dev/csharpc/, https://github.com/jonathanperis/csharpc, https://jonathanperis.dev/csharpc/docs/02-architecture, https://jonathanperis.dev/csharpc/docs/04-runtime, https://jonathanperis.dev/csharpc/docs/06-roadmap, https://jonathanperis.dev/csharpc/docs/18-compatibility, https://jonathanperis.dev/csharpc/docs/20-status, https://raw.githubusercontent.com/jonathanperis/csharpc/main/src/Csharpc/Csharpc.csproj
21. Аналоги `csharpc`: https://github.com/bflattened/bflat, https://github.com/dotnet/runtimelab/tree/feature/NativeAOT-LLVM, https://www.remobjects.com/Island, https://github.com/kekyo/IL2C, https://github.com/twiglet/cs2j
