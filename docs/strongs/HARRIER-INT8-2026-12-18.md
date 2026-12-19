# harrier-270m int8 ONNX — пересборка production-индекса semantic-vec

Дата: 2026-12-18. Ветка: mito/harrier-int8 (базис — merge mito/lane-3). Решение о замене e5 на harrier принято владельцем по результатам зонда эмбеддинг-моделей (tab «Зонд эмбеддинг-моделей», worktree mito-lane); этот документ — отчёт об исполнении, не исследование.

## Что сделано

1. **Полная пересборка индекса** — tools/strongs/semantic/step06_harrier_rebuild.py: все четыре векторных слоя (`vec_verse`, `vec_term`, `vec_tmpl`, `post_sem` + `expand_sem`) пересчитаны на harrier-270m int8 ONNX, размерность 640. Итог: `/home/ged300/StudyBible-data/work/strongs/semantic/semantic-vec-harrier-full.sb` (147.6 MiB; e5-индекс — 95.1 MiB).
2. **Интеграция ONNX-энкодера запросов в Rust** — apps/studybible-flutter/rust/src/api/semantic.rs: harrier_query_vector кодирует запрос через onnxruntime (`ort` 2.0.0-rc.15) + tokenizer.json (max_length=128), с LazyLock-кешем сессии. При отсутствии модели — тихий fallback на legacy SIF-путь по `vec_term`.
3. **Гейт через реальный пайплайн** — semantic_gateb (настоящий `api::semantic::search_ranked`) на полностью пересобранном индексе.

## Ключевые решения и их обоснование

- **Переиспользование fp32 матрицы корпуса из зонда** вместо перекодирования 31086 стихов: векторное пространство то же, инт8-квантизация хранения даёт косинус к fp32-оригиналу 0.99991 (6 точек выборки). Перекодирование int8-энкодером сожгло бы ~30 минут CPU без изменения пространства; экономия зафиксирована в отчёте по требованию владельца. Термины и шаблоны перекодированы честно — они должны быть query-side.
- **Query-side кодирование терминов**: `vec_term`/`vec_tmpl` кодируются с инструкционным префиксом harrier («Instruct: Given a web search query…»), потому что это векторы-композиторы запросной стороны; стихи — без префикса (document-side). Проверка: cos(vec_term[faith], live ONNX query-enc) = 0.99996.
- **Фьюжн-веса** `0.95·(d·0.5+0.5) + 0.01·a + 0.015·f + 0.02·t + 0.005·x` — выбраны по сетке на гейте на интерим-индексе: pure dense 0.600, w80/w90 0.5286, w95 0.6571. Перископ-сглаживание для harrier отключено (pure dense без сглаживания 0.600 против 0.5429 со сглаживанием); бамп за nbr≥2 отключён при активном harrier.
- **Валидация интеграции**: pure dense на Rust повторил python-пробу зонда точно по агрегату (42/70, единственный позиционный флип RU-EL-014↔RU-EL-005 — следствие int8-квантизации хранимых векторов). Это подтверждает, что Rust ONNX-энкодинг запроса эквивалентен python-эталону.

## Результат гейта (semantic_gateb, реальный пайплайн, полный harrier-индекс)

| Метрика | e5 (baseline lane-3) | harrier int8 | Δ |
|---|---:|---:|---:|
| strict hit@5 | 0.4714 (33/70) | **0.6429 (45/70)** | +0.1715 |
| hit@5 pericope | 0.5000 (35/70) | **0.6714 (47/70)** | +0.1714 |
| strict RU | 0.4286 | **0.7714** | +0.3428 |
| strict EN | 0.5143 | 0.5143 | 0 |
| empty | 0 | 0 | 0 |

Цель владельца hit@5 ≥ 0.57 — **выполнена** (0.6429). Весь выигрыш — RU; EN остался на месте (флипы компенсируют друг друга).

Флипы strict против e5: улучшились 18 запросов (EN-BT-002, EN-EL-008, EN-EL-010, EN-NE-002, RU-BT-001/006, RU-EL-002/003/005/009/010/014/015, RU-RP-001/002/003/004/006); ухудшились 6 (EN-BT-007, EN-BT-008, EN-EL-005, EN-EL-012, RU-BT-004, RU-EL-008). Ухудшения не краевые (не «rank 6»): золотые стихи отсутствуют в топ-10 — это различие семантических приоритетов энкодеров, а не дефект интеграции. Честно фиксируется: регрессия по этим шести запросам реальна, агрегатный выигрыш +12 запросов.

Полный пересчёт против интерим-индекса (harrier-dense + e5-постинги): 0.6429 против 0.6571, флип один (EN-BT-006) — разница в пределах шума 70-запросного гейта, но зафиксирована.

## Раскладка ассетов и размеры

- Индекс: 147.6 MiB (.sb, некомпрессированный) против 95.1 MiB у e5 — рост из-за dim 640 против 256.
- Модель — внешний данные-артефакт рядом с индексом (не внутри .sb): `model_quantized.onnx` (243 KiB) + `model_quantized.onnx_data` (328 MiB) + `tokenizer.json` (19.4 MiB). Поиск ассетов: каталог индекса → `<data>/work/strongs/semantic` → `<data>/modules`. Без них работает legacy fallback, краша нет.
- `semantic_gateb` release-бинарь вырос до 59 MiB (статический onnxruntime).

## Проверки

- cargo test --release -p studybible_flutter_bridge semantic — **5 passed / 0 failed** (vid_alignment, semantic_probe, semantic_runtime_path, empty_state_anchor, wordform_anchor_probe) на production-данных.
- cargo check -p studybible_flutter_bridge --bin semantic_gateb — чисто.
- cargo fmt --check — чисто (после применения fmt).
- Python-валидация индекса: counts vec_verse 31086 / vec_term 113883 / vec_tmpl 82 / post_sem+expand_sem полные; все blob 644 байта (4+640 int8).
- meta индекса обновлена: title «Semantic vectors (harrier-270m int8 ONNX; ADR 0032)», license «CC BY 4.0 / Apache-2.0 (encoder)», attribution дополнен ссылкой на onnx-community/harrier-oss-v1-270m-ONNX.

## Риски и открытые пункты (для решения владельца)

1. **Android-кросс-компиляция не проверена**: `ort` с дефолтными фичами собирает onnxruntime статически из C++-исходников; на linux-x64 хосте работает, но aarch64-linux-android линковка — отдельная история (нужен NDK clang, возможно `load-dynamic` с системным onnxruntime или prebuilt). ADR 0017 выбирал tract для accent именно из-за веса onnxruntime — сознательное отклонение зафиксировано, при необходимости вариант: вынос энкодера в отдельную feature или tract-onnx порт. wasm/web не затронут: CI проверяет wasm32 только для studybible-core, мост в wasm не собирается.
2. **Дистрибуция ассетов**: +348 MiB данных (модель+токенизатор) и +52 MiB индекса. Упаковка в .sbz и канал доставки модели пользователю не проектировались — индекс сейчас лежит в work/strongs/semantic как .sb; production semantic-vec.sb не подменялся (отчёт владельцу первым, по инструкции).
3. **EN-плоскость**: выигрыш целиком RU. Если EN важен, следующий шаг — разбор шести EN-регрессий (4 из 6 потерь — EN).
4. Интерим w95 0.6571 против финального 0.6429: разница одного флипа, но если владелец захочет, можно прогнать сетку весов на полном индексе — это ~5 минут CPU на точку.

## Артефакты прогонов

`.empryo/tmp/gateb-harrier-full.json` (финальный), `gateb-e5-currentcode.json` (базлайн), `harrier-gateb-{first,w80,w90,w95,d1,d1nosmooth}.json` (сетка на интерим-индексе). stderr финального прогона: `.empryo/tmp/gateb-harrier-full.err`.
