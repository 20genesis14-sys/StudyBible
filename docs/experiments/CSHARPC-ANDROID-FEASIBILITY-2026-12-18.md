# csharpc: проверка жизнеспособности для Android (и iOS)

Дата: 2026-12-18. Линия: разведка рантаймов для миграции StudyBible на .NET + AwAUI.
Метод: склонирован репозиторий, поставлен релиз v0.1.0-alpha, собран из исходников main (d374fd3, 17.12.2026), всё проверено эмпирически на хосте linux-x64 и на телефоне PKJ110 (aarch64, Android) через adb.

**TL;DR: заявленного порта Android нет, но csrt на bionic работает уже сегодня практически без патчей — hello world, строки/коллекции/файлы, потоки+GC+исключения и NativeLib `.so` через `dlopen`/`dlsym` проверены на реальном телефоне. Проект очень молодой (2 месяца, один автор), но движется с огромной скоростью.**

## 1. Что такое csharpc

Компилятор C# напрямую в нативный код: Roslyn (фронтенд) → LLVM 18 IR → объектники → clang/lld линковка. Свой маленький рантайм `csrt` (~22 тыс. строк C11): консервативный non-moving STW mark-sweep GC, Itanium-эксепшены, потоки на pthread, async/timers, P/Invoke. Библиотечная логика берётся из IL настоящего .NET (System.Number, коллекции, LINQ, Regex, JSON — компилируется из `CsharpcUpstream.dll` / shared framework). Работает и standalone (`csharpc app.cs`), и как дроп-ин за `dotnet publish -p:PublishAot=true` (замена ILCompiler — ветка M8, активная). Цели CI: linux-x64, linux-arm64, macos-arm64, windows-x64, wasm32-wasi. **Android и iOS нет.**

## 2. Проверка заявлений (linux-x64 хост, Fedora, clang-18.1.8)

| Заявлено | Измерено | Комментарий |
|---|---|---|
| Бинарник hello world 28 KiB (stripped) | 35 736 B нестрипнутый, 35 448 B stripped | Порядок верный, но 28 KiB не подтвердилось (возможно, меряли на другой версии/флагах) |
| Холодный старт 2.8 мс | 0.51–0.58 мс (fork+exec, медиана 30 прогонов) | Лучше заявленного; методика у них наверняка другая, но порядок «единицы мс» — правда |
| Паритет вывода с `dotnet run` | stdout test2 (строки, StringBuilder, Dictionary, LINQ, File I/O, форматирование) совпал байт-в-байт между linux-x64 и Android-прогоном | На моих тестах — да |
| Компилирует реальный C# | StringBuilder/Dictionary/LINQ/File/культурное форматирование, потоки, Task.Run, исключения — всё работает | Правда |

Из коробки на этой машине была одна ловушка: csharpc берёт `clang` с PATH, а в системе основной clang — 23.1.6, чей биткод не читает libLLVM 18 (`Unknown attribute kind (102) (Producer: 'LLVM23.1.6' Reader: 'LLVM 18.1.8')`). Лечится clang-18 раньше в PATH и очисткой `~/.cache/csharpc` (кэш ключуется по контенту+triple+пути к cc, но не по версии clang — отравленный кэш не пересобирается). В системе есть clang-18 и clang-23; lld отсутствует (линкует через clang driver).

## 3. Статус поддержки Android: факты

- В доках и roadmap Android **не упоминается вообще** как цель. Цели M3: linux-x64, linux-arm64, macos-arm64, windows-x64, wasm32-wasi — все «done».
- В коде: `OperatingSystem.IsAndroid() => false` захардкожен в corelib (`src/Csharpc/corelib/OperatingSystem.cs:28`); feature-switch `ANDROID` всегда false (`FunctionCodeGen.IlFeatureSwitches.cs:104`). Это значит: BCL-код, заточенный под Android, будет компилироваться в linux-варианте.
- `TARGET_ANDROID` встречается только в портированном ICU-шиме (`src/runtime/globalization/pal_icushim.c`) — это унаследованный код .NET, а не след собственного порта.
- В issues (gh, state:all) по запросу «android» — пусто. Обсуждений нет вообще.
- iOS упоминается в roadmap как незакрытая работа: хостинг через `libxamarin-dotnet-nativeaot.a` (#528/#532/#534, открытые), при этом macOS/Windows hosting уже сделан в #922.

## 4. Эмпирика кросс-компиляции под aarch64-linux-android

NDK в системе есть: `~/Android/Sdk/ndk/28.2.13676358` (clang 19.0.1). Шаги и точки отказа:

1. `csharpc --target aarch64-linux-android hello.cs` с хостовым clang-18 → **отказ 1**: clang тащит glibc-заголовки хоста: `fatal error: 'gnu/stubs-32.h' file not found` — нет sysroot, ожидаемо.
2. С NDK clang как `CSHARPC_CC=aarch64-linux-android24-clang` → csrt компилируется под bionic **без ошибок**, но **отказ 2** на линковке: `ld.lld: error: cannot open crtbegin_dynamic.o`. Причина: csharpc передаёт `--target=aarch64-linux-android` (без API-level), и NDK clang не находит свой sysroot/CRT.
3. Обход: triple с API-level — `--target aarch64-linux-android24` (и далее `android30`) → **hello world собрался и линкуется**: ELF aarch64, `interpreter /system/bin/linker64`, 174 KiB.
4. **Запуск на телефоне (adb, PKJ110): `Hello from native C#!`, exit 0.** Старт по `time` в adb shell — меньше 10 мс (точнее не мерял, resolution shell).
5. test2 (строки/коллекции/LINQ/файлы) → **отказ 3, рантайм**: `Process terminated. Couldn't find a valid ICU package` — на Android нет системного libicu в ожидаемом виде. Обход: `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1` → **весь вывод совпал байт-в-байт с linux-хостом, exit 0**.
6. Потоки/GC/EH (test3: 8×Task.Run с мусором в куче, GC.Collect, Thread.Start/Join, try/catch) → **всё работает на телефоне, exit 0**. Это главный рискованный компонент (STW через сигналы SIGPWR, сканирование стеков потоков) — и он живой на bionic без единого патча.
7. NativeLib: `--nativelib` **не поддержан в релизе v0.1.0-alpha** (unknown option) — собранный из main csharpc поддерживает. Из main: `--nativelib` → `libtest.so` (ELF shared object aarch64, 507 KiB) с экспортами `add`, `fib`, `greet_len` через `[UnmanagedCallersOnly(EntryPoint)]`.
   - На API 24 **отказ 4**: `getentropy` не объявлен (появился в bionic с API 28) → минимальный реалистичный floor порта — API 28+ (Android 9), или патч на `/dev/urandom`.
   - С `aarch64-linux-android30` собралось. Проверка на телефоне через нативный loader: `dlopen` + `dlsym` + вызов → `add(20,22)=42 fib(20)=6765 greet_len=1290` (внутри — StringBuilder с кириллицей UTF-16 и GC-аллокации), exit 0. **То есть механизм, идентичный JNI `System.loadLibrary`, работает.**
8. Ограничение toolchain: NDK clang 19 пишет биткод, который libLLVM 18 не читает → обязателен `--no-runtime-lto` (без него runtime LTO невозможен). Цена: не инлайнятся аллокации/хелперы csrt в пользовательский код; размер hello 174 KiB против потенциально меньшего, плюс неизвестная разница в скорости.

Команды (воспроизводимо):
```
export PATH=<clang-18-shim>:$PATH   # чтобы host-side clang был 18
NDKCC=~/Android/Sdk/ndk/28.2.13676358/toolchains/llvm/prebuilt/linux-x86_64/bin/aarch64-linux-android30-clang
CSHARPC_CC=$NDKCC dotnet <csharpc-main>/csharpc.dll --target aarch64-linux-android30 \
    --no-runtime-lto --nativelib libtest.cs -O2 -o libtest.so
adb push libtest.so /data/local/tmp/ && adb shell ...   # dlopen/dlsym — работает
```

## 5. Оценка порта csrt на bionic + JNI (человеко-дни, опытный системный программист)

Удивительный факт этой разведки: **большая часть порта уже не нужна — она работает**. Оценки ниже — что осталось.

| Компонент | Статус на bionic | Остаток работ | дни |
|---|---|---|---|
| Потоки pthread, Monitor/Lock, Task-пул | Работает (test3) | — | 0 |
| GC: скан стеков, STW через SIGPWR/SIGUSR1, TLS-roots | Работает в тестах | Проверка corner cases: аттач JNI-потоков из Java (есть `csrt_gc_attach_native_thread`, но надо тестировать реальный JNI-сценарий), приоритеты сигналов могут конфликтовать с ART (ART сам использует SIGUSR1/SIGPWR-like сигналы для своего GC! — **главный скрытый риск**, нужен выбор свободных realtime-сигналов) | 3–6 |
| heap/trim | glibc-ветка (mallopt/malloc_trim/`__libc_stack_end`) отключается не-glibc фоллбеком — уже работает | опционально: bionic-оптимизации | 0–2 |
| Исключения (Itanium unwind) | Работает | — | 0 |
| Файлы, консоль, часы | Работают | пути Android (/data/data/<pkg>), `stderr`→logcat для отладки | 1–2 |
| epoll/сокеты | epoll в bionic есть; не тестировал | smoke-тесты сети | 1–2 |
| getentropy | требует API 28+ | фоллбек на `/dev/urandom` если нужен API 24–27 | 0–1 |
| TLS/крипто (System.Net.Security) | в Android нет системного OpenSSL — .NET на Android использует встроенные нативные либы Xamarin | это проблема BCL-уровня, не csrt: надо линковать/boringssl или тащить .NET Android-шимы; для StudyBible (офлайн-приложение) почти неважно | 0 (нам) / 5–10 (полноценно) |
| ICU/глобализация | системного ICU в пригодном виде нет; invariant mode работает | Для StudyBible **критично**: сортировки/регистр/нормализация Unicode нужны. Варианты: статическая линковка ICU data+lib (как делает .NET Android — `libSystem.Globalization.Native` + icudt), это умеет pal_icushim, код уже в дереве | 4–8 |
| JNI-хостинг (.so из APK) | dlopen/dlsym доказан; System.loadLibrary — тот же механизм | JNI-обвязка: имена экспортов `Java_com_...`, JNIenv-переходники, attach/detach потоков, вызов из `Application`/`Activity`. csharpc не генерирует JNI-стабы (и не должен) — пишется тонкий C-шим или JNI-экспорты вручную | 3–5 |
| Упаковка в APK/AAB, интеграция в gradle | — | стандартная инженерия | 2–3 |
| Баги глубинной интеграции (сигналы ART, seccomp, scoped storage, отсутствие hardening-флагов под bionic линкер) | неизвестно | буфер на непредвиденное | 5–10 |
| **Итого** | | | **≈ 19–37 человеко-дней** |

Важно: это оценка «порта как инженерной задачи поверх чужого проекта». Форкать csrt почти не придётся — уже сейчас патчей ноль (кроме getentropy для API<28). Основная работа — обвязка, интеграция и риск-буфер, а не системное программирование.

## 6. iOS

macos-arm64 — поддержанная CI-цель, в рантайме есть полноценная darwin-ветка (потоки, GC-roots через `LC_SEGMENT_64`, Mach-специфика). До aarch64-apple-ios остаётся: кросс-sysroot iPhoneOS (xcrun уже умеет через SDKROOT — механизм общий), отсутствие `fork`/`exec` (iOS запрещает), JIT-запреты не важны (код нативный), и главное — хостинг: приложение на iOS это не executable с main, а статическая/динамическая либа внутри Xamarin/NET-host. Roadmap прямо называет `libxamarin-dotnet-nativeaot.a` hosting как open work (#528/#532/#534). Оценка: компиляторная часть близка (дни), хостинг-контракт — недели (5–15 дней), плюс устройство/сертификаты для проверки. Реальный блокер — что даже .NET-овский iOS-хост контракт у них не готов.

## 7. Зрелость проекта

- Возраст: создан 2026-10-22 — **проекту ~2 месяца**. Коммитит практически один автор (jonathanperis), 4 контрибутора формально (с учётом ботов). Темп ненормально высокий: 55–68 коммитов в день в последнюю неделю, закрытые issues сотнями (#967 — актуальный номер, открытых всего 1–5). Похоже на интенсивную агент-assisted разработку.
- 58 звёзд, 5 форков — аудитории и внешних пользователей фактически нет.
- Заявления в README в целом честные по порядку величин (проверено), но 28 KiB не воспроизвелось, и корпус 99.2% — самоотчёт.
- Сами признают: compile time хуже NativeAOT (8.9 vs 6.5 с медиана на корпусе, до 84 vs 27 с на тяжёлых), open gaps по BCL, WASI NativeLib и iOS-хостинг не сделаны.
- Риск «bus factor = 1»: проект живёт темпом одного человека; если он остановится, у нас остаётся MIT-код, но без апстрима.

## 8. Вердикт

**(а) Можно ли использовать csharpc для миграции StudyBible сейчас — нет, как основную ставку.** Причины не технические (технически он доказал больше, чем ожидалось: Android aarch64 работает уже сегодня, включая потоки/GC/EH и .so через dlopen), а стратегические: проекту 2 месяца, один автор, нет коммитмента на Android как цель, hardening-флаги/линковка заточены под glibc, compile time хуже NativeAOT, а главное — BCL-совместимость это самооценка на их корпусе, и на реальном приложении AwAUI обязательно всплывут пробелы (рефлексия, сериализация, нестандартные API). Ставить миграцию всего приложения — неоправданный риск.

**(б) Следить/инвестировать — да, однозначно.** Это самый интересный из виденных вариантов по профилю «маленький бинарник + мгновенный старт + нативная .so без Mono-прослойки». Если он доживёт до зрелости (6–12 месяцев при текущем темпе) и объявит Android официальной целью, он может стать лучшим рантаймом для AwAUI. Осмысленно: подписаться на релизы, пере-проверять раз в 1–2 месяца, при желании — дать апстриму минимальный Android smoke-test (они принимают contributions) — дешёвый способ увеличить шанс, что Android станет целью.

**(в) Честное сравнение с NativeAOT для нашего случая.** NativeAOT выигрывает сейчас почти по всем практическим осям: официально поддерживает Android (linux-bionic RID с .NET 8/9/10, используется в .NET for Android), зрелый toolchain, документированный JNI-хостинг, корпоративная поддержка. Его минусы — размер (1.3 MiB против 35–175 KiB у csharpc — но для APK с AwAUI и ассетами это не критично) и старт (10.5 мс против 0.5–3 мс — на телефоне оба варианта незаметны на фоне старта активности). csharpc выигрывает по размеру/старту в 30–50 раз, но эти миллисекунды и килобайты — не наша боль; наша боль — UI-движок, а не рантайм-оверхед. **Рекомендация: миграцию вести на NativeAOT (или CoreCLR/Mono как планируется), а csharpc держать как отслеживаемый кандидат на вторую волну оптимизации, когда приложение уже будет работать на .NET.** Стоимость эксперимента «второй движок» потом будет низкой: весь прикладной код — чистый C#.

## Приложение: артефакты проверки

Все бинарники, исходники тестов (hello.cs, test2.cs, test3.cs, libtest.cs, loader.c) и логи — в `.empryo/tmp/csc-test/` воркспейса линии mito-csharpc-android; на телефоне — `/data/local/tmp/{hello,test2,test3}-android`, `libtest.so` (удаляемо).
