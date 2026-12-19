# Этап 1, веха M8 — слои данных, ChapterDataPipeline, отмена устаревших запросов

> **Дата:** 2026-12-19
> **Статус:** завершена; все проверки зелёные.
> **Ветка:** mito/net-core (worktree), без push/merge.

## Объём

Два реальных слоя данных поверх реальных модулей из assets, ContributionRegistry +
ChapterDataPipeline в StudyBible.App (arch doc §5.3), needsData-батч на главу,
асинхронная загрузка с CancellationToken и доказанная отмена устаревших запросов
при быстрой навигации.

## Выбор слоёв (проверка содержимого модулей)

Проверены распакованные копии (в .empryo/tmp, боевые файлы не модифицированы):

| модуль | kind | features | x-строки spans | вывод |
|---|---|---|---|---|
| xrefs-consensus.sbz | layer | xrefs | **28 144** (block=0, ключи book_id/chapter/verse) | выбран для layer.xrefs |
| xrefs-consensus-plus.sbz | layer | xrefs | 885 | дополнение, не нужно для M8 |
| eng-kjv2006.sbz | bible | — | 0 (зато 6959 f) | выбран для layer.compare (31 стих GEN 1) |

В xrefs-consensus дополнительно есть xrefs_meta (28 144 структурных JSON-целей с
типами связей и голосами) и xrefs_pack — для M8 взят текстовый xref-ряд spans
(то, что читает Rust Module::xrefs); структурные цели — следующий шаг UI.

Слои: **layer.xrefs** (xrefs-consensus.sbz, shared xref-set по ADR 0023) и
**layer.compare** (eng-kjv2006.sbz, параллельный текст).

## Архитектура (StudyBible.App, чистый C#, 0 ссылок на AwAUI)

- **Contributions.cs** — порт семантики lib/workspace/contributions.dart:
  ContributionKind, Contribution(Id, Kind, Requires, Order); реестр бросает на
  дубликате id (id вечны, SMAPI-правило), упорядочивание (order, затем id).
  Отличие от Flutter-оригинала осознанное: там реестр используется в одной точке
  и НЕ управляет конвейером слоёв (критика §2 арх. документа); здесь конвейер
  реально строится на нём с Дня 1, как предписывает §5.3. Зеркалирования нет.
- **ChapterDataPipeline.cs** — IChapterLayer (typeId + декларативные needsData),
  XrefsLayer ("xrefs"), CompareLayer ("compare-verses"), IChapterDataSource
  (одно чтение на need = одна единица запроса), ChapterData (payload по слоям +
  QueryCount), сам пайплайн: 1) resolve активных слоёв, неизвестные typeId
  **soft-skip** без исключений; 2) сбор needsData всех слоёв в один батч
  (distinct need-ключи); 3) выполнение: ровно одно чтение на need на главу,
  ct проверяется между чтениями; 4) раздача результатов слоям.
- **ChapterNavigationLoader** — драйвер навигации: каждая навигация отменяет
  предыдущий CancellationTokenSource; устаревший батч либо умирает mid-batch
  (счётчик Cancelled), либо финиширует поздно и его результаты отбрасываются
  без записи в состояние (счётчик Discarded). Счётчики Started/Completed/
  Cancelled/Discarded публичны — факт отмены доказуем, а не только финал.
  Continuation'ы устаревших батчей исполняются параллельно на потоках пула,
  поэтому все счётчики мутируются через Interlocked.Increment и читаются через
  Volatile.Read — plain int++ терял инкременты (lost update, сигнатура
  cancelled=1 вместо 2); найдено ревью M8 и исправлено.
- **ModuleLayerDataSource** — привязка к реальным модулям: "xrefs" →
  ModuleReader.ReadXrefs (порт Rust Module::xrefs: spans kind='x', verse NOT NULL,
  ORDER BY block,seq — добавлен в Data), "compare-verses" → ReadRawVerseTexts.
  SQLite-чтения синхронные и быстрые (~мс) — выполняются на thread-pool,
  отмена кооперативная между чтениями. perNeedDelay — только для демо-навеса.

## Числа

**Батч.** GEN 1 (31 стих): запросов на главу — **2** (xrefs + compare-verses),
т.е. по одному на слой независимо от числа стихов; наивный по-стишный подход дал
бы 2×31=62 запроса (31× экономия). reads=2 подтверждено счётчиком в источнике.
Содержимое: 25 xref-строк GEN 1 (первая — 30 ссылок: Heb 11:3; Acts 14:15; …),
31 стих параллельного текста.

**Латентность** (нативный бинарь, вся команда layers включая распаковку и открытие
двух модулей): **~10 мс** на прогон (0.01 s, 3 прогона) — сам батч субмиллисекундный.

**Отмена** — нативный бинарь, реальные модули, демо layernav (perNeedDelay=40 мс —
навес растягивает батч, чтобы быстрая навигация наблюдаемо убивала его; в проде
задержки нет):

    layernav: started=3 completed=1 cancelled=2 discarded=0 final=GEN 3 reads=2

Чтение: три навигации 1→2→3 подряд; завершилась одна — глава 3; обе устаревшие
отменены; reads=2 — устаревшие батчи убиты ДО выполнения первого SQL-чтения
(умерли внутри ct-aware ожидания), то есть ни один устаревший запрос не дошёл
до базы. rc=0 только при final=GEN 3 и completed=1.

**Стабильность теста отмены** (после фикса гонки счётчиков): сам тест прогнан
изолированно 20 раз подряд — **20/20 green**; полный dotnet test — **3 прогона
подряд 63/63, 0 failed**. До фикса ревьюер воспроизвёл 4 падения из 12 с
сигнатурой cancelled=1 — потерянный инкремент (lost update).

## Тесты (xunit, ChapterPipelineTests.cs — 4 новых, всего 63/63 green)

1. **Registry_rejects_duplicate_ids_and_orders_by_order_then_id** — вечные id,
   детерминированный порядок.
2. **Batch_loads_two_layers_with_one_query_per_need_and_soft_skips_unknown_typeids** —
   QueryCount=2, "layer.knowledge" не зарегистрирован и мягко пропущен.
3. **Fast_navigation_cancels_stale_batch_mid_read_and_commits_only_the_last_chapter** —
   ключевой тест отмены: slow-источник (60 мс на need, ct-aware), навигация 1→2→3,
   глава 1 гарантированно ВНУТРИ первого чтения в момент отмены. Доказывает факт,
   не только финал: InterruptedMidRead содержит GEN 1 (чтение прервано броском
   OperationCanceledException посреди задержки), started=3/completed=1,
   cancelled+discarded≥2.
4. **ReadXrefs_reads_shared_xref_set_rows_in_block_seq_order** — синтетический
   модуль: порядок block/seq, NULL-стихи и не-x строки отфильтрованы, порядок
   стихов не сортируется по verse (1,1,3 как в потоке).

## Проверки сборки

- dotnet test: **63/63 green**, 0 failed, 0 skipped.
- dotnet publish src/StudyBible.Smoke -c Release -r linux-x64: success,
  IL2xxx/IL3xxx = **0**, warnings grep = 0. Бинарь 12 429 208 байт.
- Демонстрации layers/layernav выше — из нативного бинаря, не dotnet run.

## Команды воспроизведения

    dotnet publish dotnet/src/StudyBible.Smoke -c Release -r linux-x64
    bin=dotnet/src/StudyBible.Smoke/bin/Release/net11.0/linux-x64/publish/StudyBible.Smoke
    $bin layers apps/studybible-flutter/assets/modules/xrefs-consensus.sbz \
                 apps/studybible-flutter/assets/modules/eng-kjv2006.sbz GEN 1
    $bin layernav <те же модули> GEN 40   # 40 = per-need демо-задержка, мс

## Границы зон

Тронуты только: dotnet/src/StudyBible.App/{Contributions.cs, ChapterDataPipeline.cs,
ModuleLayerDataSource.cs}, dotnet/src/StudyBible.Data/ModuleReader.cs (+ReadXrefs),
dotnet/src/StudyBible.Smoke/Program.cs (+layers/layernav), dotnet/tests/…/
ChapterPipelineTests.cs, этот документ. Headless, UI.AwAUI, slnx, Core — не тронуты.
NuGet не добавлялись. Боевые модули не модифицированы.

## Время по факту

Около 20 минут (≈09:55–10:18 MSK).
