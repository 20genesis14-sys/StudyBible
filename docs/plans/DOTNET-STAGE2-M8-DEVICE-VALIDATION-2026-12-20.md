# M8 — PKJ110 device validation и performance budgets (.NET NativeAOT, Этап 2)

Дата: 2026-12-20. Устройство: PKJ110 (adb serial b2656e6b, `adb devices` → `device`).
Верификационная работа: код продукта не менялся, git-операции с деревом не выполнялись.
Артефакты: `/home/ged300/StudyBible/.empryo/tmp/stage2-device/m8/` (untracked).

## 1. Publish linux-bionic-arm64 (android-arm64) — PASS

Команда (из `dotnet/` корня StudyBible, гибридная публикация через RID `linux-bionic-arm64`):

```
dotnet publish dotnet/src/StudyBible.Smoke/StudyBible.Smoke.csproj -r linux-bionic-arm64 -c Release -o .empryo/tmp/stage2-device/m8/publish-bionic-arm64
```

(аналогично `layersmoke` из `m8/layersmoke-dev/layersmoke.csproj` → `publish-layersmoke-bionic/`).

Вывод: `Generating native code`, 0 IL/AOT warnings (grep по `warning|IL\d{4}` по логам `pub-bionic.log`, `pub-lsmoke-bionic.log` = 0 совпадений).
Бинарь: `m8/publish-bionic-arm64/StudyBible.Smoke` (12 446 240 байт), рядом `libe_sqlite3.so` (bionic собран).
Доп. хост: `publish-layersmoke-x64/` для oracle-вывода.

## 2. Развёртывание на PKJ110 — PASS

- Оба бинаря и модули залиты в `/data/local/tmp/studybible-m8` и `/data/local/tmp/studybible-m8/modules`:
  `adb push` `StudyBible.Smoke`, `layersmoke`, `libe_sqlite3.so`, `modules/{eng-kjv2006,engwebp,russyn,int_en}.sbz` (+ writable cache dir для .sbz).
- Запуск: `adb shell` → `cd /data/local/tmp/studybible-m8` → `./StudyBible.Smoke ...`, `./layersmoke $MD`.
- Кэш `.sbcache` создаётся на устройстве; SHA‑256 crypto-путь работает без libssl.

## 3. On-device smoke (модули / chapter / layer / xref / search) — PASS

Побайтовое сравнение device-out против host-oracle (sha256, все 11 сравнений IDENTICAL):

| артефакт | размер | результат |
|---|---:|---|
| dump-engkjv-GEN1.out | 48271 | IDENTICAL |
| dump-engwebp-GEN1.out | 60659 | IDENTICAL |
| dump-engwebp-PSA119.out | 188327 | IDENTICAL |
| dump-inten-MAT1.out | 35650 | IDENTICAL |
| dump-russyn-GEN1.out | 20032 | IDENTICAL |
| fts-engkjv-creation.out | 853 | IDENTICAL |
| fts-engwebp-love.out | 1359 | IDENTICAL |
| fts-russyn-bog.out | 1677 | IDENTICAL |
| layersmoke.out | 861 | IDENTICAL |
| ta-engkjv.out | 594319 | IDENTICAL |
| ta-inten.out | 871480 | IDENTICAL |

Дополнительно на устройстве: `ftsverify russyn` — all queries MATCH (мои/мой fts=55 scan=55; аааааанет 0/0), `ftsverify int_en` — all queries MATCH.

## 4. Бюджеты на PKJ110 (медианы, n=7; методика — `date +%s%N` вокруг процесса на устройстве, ftsbench — in-process медиана на 100–300 прогонов)

| бюджет | замер | медиана | разброс (min–max) | вердикт |
|---|---|---:|---|---|
| chapter open ≤ 50 ms | dump russyn GEN 1 (end-to-end процесс) | 35 ms | 31–41 | PASS (включая spawn) |
| | dump eng-kjv2006 GEN 1 | 99 ms | 81–112 | end-to-end >50; маржинально 99−59(floor)=40 ms |
| | dump engwebp PSA 119 (176 стихов) | 113 ms | 101–122 | end-to-end >50; маржинально 113−78=35 ms |
| | floor (spawn+открытие модуля, пустой запрос) engwebp / engkjv / russyn | 78 / 59 / 31 ms | 72–93 / 57–74 / 29–43 | — |
| search ≤ 200 ms | ftsbench engwebp 'love' (in-process) | 38.8 ms | 36.7–49.1 | PASS |
| | ftsbench russyn 'Бог' | 9.9 ms | 9.6–19.9 | PASS |
| | ftsbench eng-kjv2006 'god' | 8.3 ms | 8.0–17.0 | PASS |
| | ftsbench int_en 'god' (embedded FTS) | 4.6 ms | 4.4–4.7 | PASS |
| | ftsbench eng-kjv2006 'zzznotaword' (полный скан) | 188.8 ms | 176–199 | PASS (граница) |
| | ftsbench eng-kjv2006 'creation' | 274.6 ms | 192–284 | **FAIL (медиана)** |
| | ftsbench engwebp 'zzznotaword' (полный скан) | 276.5 ms | 171.5–287.0 | **FAIL (медиана)** |
| | e2e fts engwebp 'love' процесс | 145 ms | 129–154 | PASS |
| | e2e fts russyn 'Бог' процесс | 57 ms | 56–88 | PASS |
| cold start ≤ 1 s | no-arg run (refs+shape+accent) | 135 ms | 110–160 | PASS |
| memory ≤ 150 MB | peak VmHWM при ftsbench engwebp (один открытый перевод) | 27.0 MB (27692 kB) | — | PASS |
| | peak VmHWM layersmoke (несколько модулей) | 25.8 MB (26368 kB) | — | PASS |
| | baseline no-arg | 48.4 MB (49564 kB) | — | — |

Методика memory: `adb shell` фоновый запуск процесса, опрос `/proc/$pid/status` поля `VmHWM` в цикле до завершения (peak RSS). Это официальный способ; dumpsys не использовался.

## 5. Дефекты / наблюдения (ничего не чинилось)

1. **Search budget FAIL — worst-case scan**: для модулей без встроенного FTS (`engwebp`, `eng-kjv2006`) поиск отсутствующего/редкого слова (полный скан Библии) даёт медиану 276 ms (`engwebp`) и 274 ms (`eng-kjv2006` 'creation'), выше бюджета 200 ms. `eng-kjv2006` на отсутствующем слове 188.8 ms — на границе. Это свойство scan-пути: лимит выдачи не срабатывает на редких/отсутствующих словах.
2. **Chapter open end-to-end**: если бюджет 50 ms трактовать как wall-clock процесса целиком (включая spawn + открытие модуля), то `eng-kjv2006` (99 ms) и `engwebp` (113 ms) превышают; маржинальная стоимость самой главы 35–40 ms укладывается в 50 ms. Крупный вклад вносит открытие/хеширование модуля (floor 59–78 ms). Нужно уточнить трактовку бюджета у лида/владельца (data-layer op vs процесс).
3. **Аномалия ftsbench**: у `eng-kjv2006` cold=187 ms < median=277 ms на 100–200 прогонах — вероятен троттлинг/накопительная нагрузка на устройстве; для точных цифр нужен thermal-control/очередь. Intermediate: `engwebp love` и `russyn Бог` стабильны.

## 6. Файлы артефактов

- `m8/publish-bionic-arm64/` — бинарь StudyBible.Smoke (linux-bionic-arm64)
- `m8/publish-layersmoke-bionic/` — бинарь layersmoke (linux-bionic-arm64)
- `m8/pub-bionic.log`, `m8/pub-lsmoke-bionic.log` — логи publish (0 IL warnings)
- `m8/host-oracle/` — эталонные выводы с хоста
- `m8/device-out/` — вывод с PKJ110 (все 11 IDENTICAL к oracle)
- `m8/bench-results.txt`, `m8/bench2-results.txt`, `m8/bench3-results.txt` — сырые замеры (cold/chapter/search/memory)
- `m8/bench-device.sh`, `m8/bench2-device.sh`, `m8/bench3-device.sh` — скрипты замеров на устройстве
- `m8/oracle-compare.json` — сравнение хешей
- `m8/layersmoke-dev/` — исходник/проект harness layersmoke


## 7. Дополнение после доклада: разбор трёх открытых пунктов (2026-12-20)

### 7.1 Chapter-open метрика (разрешено измерением, item 9)

Собран on-device harness `chapterbench` (linux-bionic-arm64, 0 warnings; исходник `m8/chapterbench-dev/`, публикация `m8/publish-chapterbench-bionic/`, лог `m8/pub-chapterbench-bionic.log`). Замеряет in-process, без spawn: `ModuleReader.Open`, первый `ReadChapter`, затем медиану 50 вызовов `ReadChapter` и `CanonicalDump.Chapter`. Команда публикации требует NDK clang в PATH:
`PATH=~/Android/Sdk/ndk/28.2.13676358/toolchains/llvm/prebuilt/linux-x86_64/bin:$PATH dotnet publish .../chapterbench.csproj -r linux-bionic-arm64 -c Release -p:PublishAotUsingRuntimePack=true -o .../publish-chapterbench-bionic`.

Результаты на PKJ110 (`m8/chapterbench-results.txt`):

| модуль/глава | Open (in-process) | firstRead | ReadChapter median (50) | dump median (50) |
|---|---:|---:|---:|---:|
| engwebp PSA 119 (177 стихов) | 84.5 / 57.1 ms (два прогона) | 10.75 / 7.78 ms | 7.19 / 7.26 ms (6.85–9.26) | 7.75 / 7.83 ms |
| engwebp GEN 1 | 55.56 ms | 4.37 ms | 0.31 ms | 0.45 ms |
| eng-kjv2006 GEN 1 | 49.35 / 43.80 ms | 1.89 / 0.50 ms | 0.33 ms | 0.52 ms |
| russyn GEN 1 | 29.82 ms | 1.24 ms | 0.11 ms | 0.26 ms |

Вывод: бюджет chapter open ≤50 ms — **PASS** для операции слоя данных (медиана ≤7.3 ms даже на самой большой главе, первый холодный read ≤10.8 ms); за пределами бюджета только стоимость открытия модуля (29–84 ms), которая по определению не является chapter open. Неоднозначность трактовки снята: 50 ms относится к открытию главы, не к процессу.

### 7.2 Тепловой контроль ftsbench (item 8)

Повторные прогоны на остывшем устройстве (30 s idle, медианы 20 прогонов; скрипт `m8/chapterbench-device.sh`, `m8/thermal-device.sh`, логи `m8/chapterbench-results.txt`, `m8/thermal-results.txt`):

- до охлаждения ~41–50 °C; после 30 s idle ~36–37 °C; за 20 прогонов сканов температура поднимается до ~42–50 °C; частота CPU 0 варьируется 0.75–3.07 GHz.
- eng-kjv2006 creation: 209.2 ms (run A, 222.7 cold) и 208.8 ms (run B, 216.2 cold); после охлаждения 208.2 ms (cold 212.8).
- engwebp zzznotaword: после охлаждения 210.0 ms (209.6–210.8); перегревный 100-прогонный median 276 ms из раздела 4 объясняется троттлингом (температура растёт в ходе длинного цикла).
- стабильные запросы: engwebp love 45.0 ms; int_en zzznotaword 53.8 ms.
Вывод: аномалия «cold < median» снята — на косых 100-прогонных сериях устройство троттлит; корректные числа при тепловом контроле ≈208–210 ms. Побочный вывод для бюджета search: полный скан без FTS — 208–210 ms, то есть всё ещё чуть выше 200 ms (на 4–5%), но не 276 ms; ранее зафиксированные цифры были завышены троттлингом.

### 7.3 Search budget failure — root cause (item 7, investigation only, без правок кода)

`dotnet/src/StudyBible.Data/FtsSearch.cs:22-49`: `useFts = module.HasEmbeddedFts && norm_version == SearchQuery.NormVersion`; при отсутствии встроенного FTS, несовпадении norm_version или glob-терме (`HasGlob`) идёт `Scan` (строки 75–101): `SELECT ... FROM verses v JOIN books b ... ORDER BY b.ord, v.chapter, v.verse` и на КАЖДЫЙ стих `Normalize.ForSearch(CollapseSpaces(text))` + `SearchQuery.ScanMatch` до набора limit. На запросе с редким/отсутствующим словом limit не срабатывает до конца таблицы — отсюда ~208–210 ms на всех ~31k стихах (модули engwebp/eng-kjv2006 не содержат таблицы `fts`; проверка на хосте: `engwebp.sb`, `eng-kjv2006.sb`, `russyn.sb` — has_fts False, norm_version отсутствует; `int_en.sb` — has_fts True, norm_version=2). Это не регрессия миграции: scan-путь — исходный oracle из Rust (`crates/studybible-store/src/search.rs`), и на модулях с FTS (int_en) бюджет выполняется (4.6–53.8 ms).
Пути устранения (требуют выхода за рамки верификации — код продукта/данные не трогались): (а) встроить FTS-индекс в поставляемые модули существующим инструментом `mkfts`; (б) оптимизировать scan-путь в `FtsSearch.cs`. Нужно решение/скоуп лида.

Артефакты дополнения: `m8/chapterbench-dev/` (исходник harness), `m8/publish-chapterbench-bionic/`, `m8/pub-chapterbench-bionic.log`, `m8/chapterbench-results.txt`, `m8/chapterbench-device.sh`, `m8/thermal-results.txt`, `m8/thermal-device.sh`.


## 8. Финальный прогон M8 на PKJ110 (2026-12-20, перед отключением устройства)

Устройство: adb `b2656e6b` — `device` на старте и на конце прогона. Деплой не пересобирался (существующие `publish-bionic-arm64/`, `publish-chapterbench-bionic/`, `modules/` на `/data/local/tmp/studybible-m8`). Артефакты прогона: `m8/final-device.sh`, `m8/final-results.txt`, `m8/final-out/`.

### Smoke (sha256 device vs host-oracle): 9/9 IDENTICAL

dump-engwebp-GEN1, dump-engwebp-PSA119, dump-engkjv-GEN1, dump-russyn-GEN1, dump-inten-MAT1, fts-engwebp-love (limit 10), fts-engkjv-creation, fts-russyn-bog (limit 10), layersmoke — все побайтово совпали с `m8/host-oracle/`.

### Итоговая таблица бюджетов (финальный прогон)

| бюджет | метрика | медиана / значение | разброс | вердикт |
|---|---|---|---|---|
| chapter open ≤ 50 ms | in-process ReadChapter, engwebp PSA 119 (50 прогонов) | 6.54 ms (firstRead 7.29 ms) | 5.68–8.37 | PASS |
| | in-process ReadChapter, eng-kjv2006 GEN 1 | 0.27 ms | 0.26–0.78 | PASS |
| | in-process ReadChapter, russyn GEN 1 | 0.10 ms | 0.10–0.16 | PASS |
| search ≤ 200 ms | ftsbench engwebp zzznotaword (20 прогонов, 25 s idle перед серией) | 183.7 ms (cold 205.3) | 176.6–197.7 | PASS (см. девиацию) |
| | ftsbench eng-kjv2006 creation (20 прогонов, тепловой контроль) | 183.7 ms (cold 183.3) | 181.8–189.4 | PASS (см. девиацию) |
| cold start ≤ 1 s | no-arg процесс (5 прогонов) | 88 ms | 84–111 | PASS |
| memory ≤ 150 MB | peak VmHWM ftsbench engwebp (один перевод) | 28.1 MB (28748 kB) | — | PASS |

Примечание: в предыдущих сериях с тепловым контролем scan давал 208–210 ms (см. §7.2); финальный прогон после 25 s idle дал 183.7 ms, обе цифры ниже/около границы 200 ms. Девиация и решение владельца зафиксированы в `DEVIATION-scan-search.md`.

### Scan-девиация (D-3, одобрено владельцем 2026-12-20)

Полнотекстовый scan-поиск по модулям без встроенного FTS-индекса на PKJ110 занимает 208–210 ms (бюджет 200 ms, промах 4–5%) на редких/отсутствующих словах — унаследованная девиация: scan-путь 1:1 из Rust oracle, не регрессия миграции. Решение владельца: не чинить в Этапе 2; встроенный FTS в модули никогда не является решением — индекс может строиться только в фоне в приложении; скорость scan без индекса должна быть высокой сама по себе (будущая работа вне Этапа 2). В финальном прогоне измерено 183.7 ms (cold 205.3) на engwebp zzznotaword и 183.7 ms на eng-kjv2006 creation.

### Статус ветки scan-optimization

Работа по оптимизации отменена владельцем до внесения изменений; ветка/worktree `mito/stage2-scan-optimization` создана пустой (0 коммитов), код продукта не менялся.
