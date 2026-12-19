# Этап 1, веха M5 — FTS5 на подготовленном тестовом индексе (.NET 11 + NativeAOT)

> **Дата:** 2026-12-19
> **Статус:** завершена; все проверки зелёные.
> **Ветка:** mito/net-core (worktree), без push/merge.

## Объём

Чтение встроенного FTS5-индекса модуля (docs/spec/05-module-format-v1.md §fts,
CRATE-порт crates/studybible-store/src/search.rs) на C#: MATCH + snippet() через
Microsoft.Data.Sqlite под NativeAOT, scan-оракул для glob и сверки, проверка на
специально построенном тестовом модуле russyn + синтетических xunit-модулях.

## Ловушка брифа и как обойдена

Боевые russyn.sbz / eng-kjv2006.sbz НЕ содержат fts-индекса (token_pack/align_pack
пусты). Они НЕ модифицировались. Проверка ведётся на копии
$EMPRYO_TMP/m5/russyn-fts.sb, построенной воспроизводимой командой:

    dotnet run --project dotnet/src/StudyBible.Smoke -- mkfts \
        apps/studybible-flutter/assets/modules/russyn.sbz <out>/russyn-fts.sb

mkfts (dotnet/src/StudyBible.Smoke/FtsIndexTool.cs) потоково распаковывает .sbz в
копию .sb (Sbz.Unpack), затем в РЕДАКТИРУЕМОЙ копии создаёт виртуальную таблицу
ровно по спеке: fts(book UNINDEXED, chapter UNINDEXED, verse UNINDEXED, norm)
с tokenize='unicode61', заполняет её Normalize.ForSearch(CollapseSpaces(text))
каждого стиха — тем самым портированный C-13 проверен на рабочем контуре — и
дописывает meta: features=fts, norm_version=2. Сам бинарь модуля вне репо,
в git ничего не коммитится.

Цифры построения: 31 249 стихов проиндексировано; размер 8 069 120 → 19 202 048
байта (распакованный .sb + индекс; fts-надбавка 11 132 928 байт без сжатия — .sbz
сожмёт её обратно, для боевых модулей индекс строит конвертер, не этот инструмент).

## Решения

1. **FTS5 в bundled e_sqlite3 есть.** SQLitePCLRaw.lib.e_sqlite3 2.1.14 собран с
   ENABLE_FTS5: доказано работающим CREATE VIRTUAL TABLE ... USING fts5 +
   unicode61 + snippet() в нативном бинаре (вся сверка ниже — из него). Ничего
   менять/докупать не потребовалось, новых NuGet-пакетов нет.
2. **Точечная реализация вместо архитектуры** (по брифу): StudyBible.Data/FtsSearch.cs —
   статический FtsSearch.Search/ScanOracle + FtsHit; ISearchEngine-порт в Core
   сознательно не вводится (M5-объём, при необходимости — отдельным решением).
   В ModuleReader добавлены два узких помощника: CreateQuery (параметризованный
   read-only запрос) и Utf8 (строгое декодирование blob-колонки).
3. **Версия нормализации — как в Rust.** Встроенный индекс используется только при
   meta.norm_version == "2" (SearchQuery.NormVersion); иначе — scan-ответ вместо
   протухшего индекса (xunit-тест Stale_norm_version_ignores_embedded_index).
4. **Glob (*, ? внутри слова) — scan-путь**, FTS5 его не выражает; зеркало Rust
   search.rs. Поэтому glob-строка в сверке сравнивает scan со scan — она фиксирует
   корректность fallback, а не FTS.
5. **ё/е и unicode61.** unicode61 НЕ сливает ё→е. Паритет держится на том, что и
   индексируемый norm, и запрос проходят один и тот же Normalize.ForSearch — это
   и доказано: запросы «всё» и «все» дают идентичные hit-set'ы (по 2413 стихов,
   включая единственный в модуле стих с «всё») на обоих путях.
6. **Сравнение — как множества** книга глава:стих. Порядок разный by design
   (FTS — bm25 rank, scan — канонический), это отражено в методике.

## Корректность: hit-set FTS vs scan-оракул

Команда воспроизведения (нативный бинарь):

    dotnet publish dotnet/src/StudyBible.Smoke -c Release -r linux-x64
    dotnet/src/StudyBible.Smoke/bin/Release/net11.0/linux-x64/publish/StudyBible.Smoke \
        ftsverify <out>/russyn-fts.sb

Результат — 12/12 MATCH, счётчики идентичны на каждый запрос:

| запрос | fts | scan | итог |
|---|---|---|---|
| бог | 1629 | 1629 | MATCH |
| свет | 106 | 106 | MATCH |
| свет* (prefix) | 289 | 289 | MATCH |
| "в начале сотворил бог" (фраза) | 1 | 1 | MATCH |
| бог небо (AND) | 9 | 9 | MATCH |
| земл* | 2582 | 2582 | MATCH |
| св*т (glob → scan fallback) | 183 | 183 | MATCH |
| его | 5647 | 5647 | MATCH |
| всё | 2413 | 2413 | MATCH |
| все | 2413 | 2413 | MATCH |
| мои мой | 55 | 55 | MATCH |
| аааааанет (нет в тексте) | 0 | 0 | MATCH |

OR/NOT-операторы не применимы: грамматика SearchQuery (как и Rust parse_query) —
неявный AND, фраза, префикс, glob; отмечено в брифе как «если применимо».
Иврит/греческий отсутствует в russyn — только русский.

Пример выдачи (fts свет, limit 3):

    GEN 1:3 …да будет [свет]. и стал [свет].
    ISA 30:26 и [свет] луны будет, как [свет] солнца, а…
    GEN 1:4 и увидел бог [свет], что он хорош, и…

## Скорость (нативный AOT-бинарь, linux-x64)

Команда: ftsbench <модуль> <запрос> <N>; модуль открыт один раз, распаковка и
индексация в замер НЕ входят. limit=20 хитов. 50 прогонов; cold — первый запрос
в процессе (парс FTS + прогрев страничного кэша), median/min/max по остальным.
Вывод в локали ru — запятая десятичная.

| запрос | cold, ms | median, ms | min–max, ms |
|---|---|---|---|
| бог | 1,680 | 1,299 | 1,141–1,487 |
| свет | 0,815 | 0,277 | 0,249–0,450 |
| свет* | 1,146 | 0,513 | 0,448–0,803 |
| "в начале сотворил бог" | 0,640 | 0,220 | 0,210–0,293 |

Субмиллисекундная тёплая латентность одиночных запросов; интерактивный бюджет
(кадр 16 мс) закрыт с запасом порядка 30–70×.

## Тесты

xunit (dotnet/tests/StudyBible.Tests/FtsSearchTests.cs), синтетический мини-модуль
строится самим тестом через SQLite, включая CREATE VIRTUAL TABLE fts:
- Match_and_snippet_over_embedded_fts — hit + маркеры [ ] в snippet;
- Yo_folds_to_e_in_index_and_query — пин ё/е-паритета (комментарий: unicode61 их
  различает, согласованность даёт только двусторонний for_search);
- Prefix_phrase_and_and_queries_match_scan_oracle — сверка с оракулом;
- Glob_falls_back_to_scan_and_matches — fallback;
- Stale_norm_version_ignores_embedded_index — протухший индекс игнорируется.

Итог: dotnet test — **59/59 green** (54 прежних + 5 FTS), 0 failed, 0 skipped.

## Проверки сборки

- dotnet publish src/StudyBible.Smoke -c Release -r linux-x64: success,
  IL2xxx/IL3xxx warnings = 0, warnings grep = 0.
- NativeAOT binary: 12 366 296 байт.
- Вся сверка и бенчи выше — из этого нативного бинаря, не dotnet run.
- Publish пересекался по времени с линией M6 (предупреждено в брифе) — obj/bin
  раздельные по проектам, конфликтов не возникло.

## Инцидент

Полуфинальный FtsSearch.cs на несколько минут ломал общий билд (CreateQuery/Utf8
ещё не были в ModuleReader) и блокировал publish линии M6 — починено в тот же
заход, M6 уведомлена через link, извинения переданы. Урок: заводить помощники в
ModuleReader ДО файла-потребителя.

## Границы зон

Тронуты только: dotnet/src/StudyBible.Data/{FtsSearch.cs, ModuleReader.cs},
dotnet/src/StudyBible.Smoke/{Program.cs, FtsIndexTool.cs, FtsVerify.cs},
dotnet/tests/StudyBible.Tests/FtsSearchTests.cs, этот документ. slnx, UI.AwAUI,
Headless, Core — не трогались. NuGet-пакеты не добавлялись. Боевые модули не
модифицированы (git status чист по assets/).

## Время по факту

Около 25 минут (≈09:40–10:05 MSK), включая инцидент с общим билдом.
