# M7 — Сквозной конвейер android-arm64: NativeAOT-приложение читает и рендерит главу на устройстве

Дата: 2026-12-20. Ветка: mito/net-core. Статус: **конвейер доказан** (рендер-артефакты первой фазы — черновые, см. «Две фазы»).

## Результат

Опубликованное NativeAOT-приложение `StudyBible.Headless` (linux-bionic-arm64) выполнено на реальном
Android-устройстве **PKJ110, Android 17**: прочитало Руфь 1 и Бытие 1 из `russyn` и отрендерило PNG.
Все самопроверки конвейера прошли на устройстве: `RENDER-RESULT: ALL-PASS`, exit 0 для обеих глав.

## Доказательства эквивалентности android vs linux

| Проверка | Результат |
|---|---|
| layout-TSV Руфь 1: android vs linux-x64 | **побайтово идентичны** (diff пуст) |
| layout-TSV Бытие 1: android vs linux-x64 | **побайтово идентичны** |
| PNG Руфь 1: pixel-diff (ImageChops) | **0 несовпадающих пикселей из 1 661 600** (800×2077), max diff level 0 |
| PNG Бытие 1: pixel-diff | **0 несовпадающих пикселей из 1 899 200** (800×2374) |
| sha256 PNG-файлов | различаются — кодировщик PNG даёт разный байтовый поток при идентичных пикселях; доказательством считается pixel-diff, не хэш файла |

Шейпинг гарантированно идентичен: skia/HarfBuzzSharp — одни и те же исходники, скомпилированные AwAUI
для обеих платформ; layout-дампы это подтверждают побайтово.

Артефакты: `.empryo/tmp/stage1-shared/m7/android-{ruth,gen}-ch1.{png,tsv}` + runlog'и,
linux-эталоны в `.empryo/tmp/stage1-shared/m6/`.

## Тулчейн linux-bionic-arm64

- Publish: `dotnet publish -c Release -r linux-bionic-arm64 -p:DisableUnsupportedError=true -p:PublishAotUsingRuntimePack=true`
  с `PATH`/`ANDROID_NDK_ROOT` на NDK 28.2.13676358 (`toolchains/llvm/prebuilt/linux-x86_64/bin`).
  Флаги нужны потому, что linux-bionic — неподдерживаемый кросс-таргет и runtime-pack берётся с хоста.
- IL-warnings при публикации: **0** (grep по логу).
- Размер бинаря: 19 873 192 байта.

## Три найденных дефекта платформы и их решения

### 1. SQLitePCLRaw: glibc-сборка вместо bionic (root cause M7)

SQLitePCLRaw.lib.e_sqlite3 не несёт runtime-asset для `linux-bionic-*`; RID-фолбэк NuGet молча выбирает
glibc-сборку `linux-arm64` (NEEDED `libc.so.6` — на Android её нет, в bionic `libc.so`). Тот же пакет
содержит корректную bionic-сборку в `runtimes/android-arm64` (NEEDED `libc.so`, `liblog.so` — подтверждено readelf).

Решение (в `StudyBible.Headless.csproj`, только под bionic-RID): pin `SQLitePCLRaw.lib.e_sqlite3` 3.53.3
(первая линия версий с android-asset'ами; ≥2.1.14 требуется для CVE-2025-6965) + MSBuild-target
`SwapSqliteNativeForBionic` после Publish, копирующий `android-arm64/native/libe_sqlite3.so` в publish-директорию.
Проверено: `cmp` publish-копии с android-asset — идентичны; на линуксовый publish (M6) условие не влияет.

### 2. OpenSSL/libssl — «Cannot get required symbol a2d_ASN1_OBJECT»

В Android нет openssl inbox; .NET crypto-шим падает при первом использовании. Единственный потребитель
crypto в нашем пути — `SHA256` в `ModuleCache` (хэш при распаковке .sbz). Решение для пилота: на устройство
пушится **предраспакованный `.sb`** (`russyn-77d9be76….sb`, 8.1 МБ — push занимает 0.04 с при ~190 МБ/с):
`Sbz.IsSbz` возвращает false, хэш не считается, crypto не инициализируется. Согласуется с решением пилота
«скорость передачи не важна». Для продакшн-пути .sbz на Android — вопрос к M8+ (libssl из NDK-портов или
managed-хэш), зафиксирован как открытый.

### 3. ICU — работает, подтверждено прямым зондом

Зонд `icu-probe` (отдельный NativeAOT-бинарь, не входит в slnx): NFD-вход `е+U+0301, и+U+0308` (4 UTF-16
code units) после `Normalize()` → 3 code units, `equal=False` — нормализация **активно трансформирует**
строки на устройстве (при отсутствии ICU процесс упал бы на старте / Normalize был бы no-op).
Вывод: managed-NFC-костыль в Data-слое НЕ нужен; `string.Normalize` на bionic-arm64 работает через
системный ICU устройства.

## Прогон на устройстве

```
adb push publish/StudyBible.Headless + libe_sqlite3.so + russyn.sb → /data/local/tmp/studybible-pilot/
adb shell: ./StudyBible.Headless render russyn.sb RUT 1 ruth-ch1.png --layout ruth-ch1-layout.tsv  → exit 0
           ./StudyBible.Headless render russyn.sb GEN 1 gen-ch1.png --layout gen-ch1-layout.tsv    → exit 0
```

Лог устройства (RUT 1): verses=22 words=527, lines=61 height=2077, PASS glyphs/reconstruct/geometry/raster,
`RENDER-RESULT: ALL-PASS`. mmap/кэш: `.sb` открыт `ModuleReader`'ом как plain-файл, повторные прогоны без
распаковки — деградаций не наблюдалось.

## Две фазы прогона (по steering от Mito)

Фаза 1 (этот документ): рендер-независимая часть доведена до конца — тулчейн, sqlite, ICU, деплой,
запуск движка, эквивалентность конвейера. PNG/layout-TSV получены бинарём **до** раунда исправлений M6
(дефект «30а», суперскрипции, самопроверки) — они валидны как доказательство конвейера и эквивалентности
платформ (обе стороны — один и тот же код), но **не финальные** как образцы рендеринга.
Фаза 2: после раунда исправлений M6 все рендер-зависимые доказательства (linux PNG RUT1/GEN1/PSA2 и
android PNG/layout) будут перегенерированы исправленным бинарём, цифры здесь обновлены.

## Фаза 2 — перегенерация после раунда исправлений M6 (2026-12-20)

Раунд исправлений M6 выполнен (подробности в M6-документе §9): дефект «30а» (root cause — GEN 1:30,
inline-метка номера стиха сливалась с однобуквенным словом «а»; исправлено per-word positioned
rendering с суперскриптными бронзовыми номерами), суперскрипции без номера в курсиве, самопроверки
усилены (raw-verses cross-check, notdef-глифы, ink-coverage по перекодированному PNG).

Статус перегенерации:

- **linux-x64: ВЫПОЛНЕНО.** Опубликованный NativeAOT-бинарь перегенерировал RUT 1, GEN 1, PSA 2 —
  все ALL-PASS, exit 0; артефакты в `.empryo/tmp/stage1-shared/m6/` заменены, цифры в M6 §9.
- **android-arm64: ВЫПОЛНЕНО (2026-12-19, устройство вернулось в adb).** Бинарь пересобран с
  финальными исправлениями из коммита `4406772` (publish linux-bionic-arm64 exit 0, sqlite-swap
  подтверждён cmp, 20 407 016 байт), push на PKJ110 + распакованный `russyn.sb` (обход crypto,
  зафиксирован в открытых вопросах). Все три главы отрендерены на устройстве: `RUT1 exit=0`,
  `GEN1 exit=0`, `PSA2 exit=0`, все самопроверки ALL-PASS включая новые (`italic-font:
  advance-reg=3859 advance-italic=3614`, `superscript: bottom-offset=6px num-ink=11px
  word-ink=15px`). Артефакты: `.empryo/tmp/stage1-shared/m7/final/android-{ruth,gen,psa}.{png,layout.tsv,runlog.txt}`.

  Сверка android-arm64 vs linux-x64 (linux-сторона — чистый `git archive HEAD` в
  `.empryo/tmp/repro-m6-head-archive/`, опубликованный NativeAOT):

  | глава | layout TSV | raster PNG (пиксели) |
  |---|---|---|
  | RUT 1 | побайтово идентичен (cmp) | diff-bbox=None — попиксельно идентичен |
  | GEN 1 | побайтово идентичен | diff-bbox=None — попиксельно идентичен |
  | PSA 2 | побайтово идентичен | diff-bbox=None — попиксельно идентичен |

  (SHA PNG-файлов различаются — байты кодера/метаданные; растр после декодирования совпадает
  полностью: `ImageChops.difference` пуст во всех трёх главах.) Внешние проверки поверх
  android-артефактов: structure-check PASS ×3, superscript-pixel-check PASS ×3
  (offset=6, num-ink=11, word-ink=15/16 — те же числа, что на linux). Кросс-архитектурная
  эквивалентность конвейера доказана вплоть до растра.

Доказательство ловли дефектов усиленными проверками (требование находки 3): внешний
structure-check (`.empryo/tmp/stage1-shared/m6/structure-check.py`, те же правила, что
in-program self-check 5) на стенде ревьюера `.empryo/tmp/review-m6-aot-100526/` — **FAIL на всех
доремонтных TSV** (psa: vnum-at-zero + полноразмерные номера; gen/ruth: полноразмерные номера,
зазор до однобуквенного слова 4.4px) и **PASS на всех исправленных** — см. M6 §9.

## Открытые вопросы к M8+

- crypto для .sbz-распаковки на Android (libssl из NDK-порта vs managed SHA256 в ModuleCache — зона Data).
- ICU-зависимость от системного ICU устройства: нормализация покрыта, collation/culture — invariant
  (зонд: `culture=` пуст); для пилота достаточно.
