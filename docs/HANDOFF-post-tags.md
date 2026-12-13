- **Этап C — интеграция сделана**: `tools/strongs/semantic/step03c_llm.py`
  (запуск ПОСЛЕ step03b): llm-tags-clean → термины-алиасы концептов
  (label_en/label_ru/seeds, norm-дедуп — один vid на уникальный norm,
  union постингов по max весу) → vocab.tsv src='llm' (vid 87706..100756,
  13 051 термин) и post_topic.tsv (+312 816 пар, кэп 120, веса
  240/225). post_xref не трогается (точность курированных стихов).
  Идемпотентно: старые llm-строки срезаются при повторном запуске.
- **Этап C — пересобрано**: `stems_rust.tsv` регенерирован для нового
  vocab (58 284 слова, WSL `cargo run --bin stem_dump`); `step03` →
  `.sb`; WSL `studybible module reindex` → `.sbz` 51.6 МБ (<60).
- **Этап D — замер (step05_eval + абляция `*-nollm`, vec_term.source)**
  на frozen Nave/Torrey, один и тот же модуль:
  * вариант «labels+seeds» (13 051 термин): r50 −0.010 nave / −0.008
    torrey — seeds размывают топ-50. Не проходит гейт.
  * вариант «labels-only» (2 918 терминов, --labels-only): holdout
    nave r50 −0.002 / torrey −0.001 (паритет), P@10 +0.008/+0.010,
    nDCG +0.006/+0.018, pool_cov +0.012/+0.028, torrey MRR +0.033.
    Формальный гейт «r50 ≥ +0.01» не выполнен; вреда тоже нет.
  * baseline-контроль: старый прод-модуль (распакован из modules/
    semantic-vec.sbz → semantic-vec-old.sb) fused = 0.5641/0.5651 —
    совпадает с fused-nollm на новом модуле; регрессии пересборки нет.
    (report-recall.json 0.615 — от старого скорера, не сопоставимо.)
  * артефакты: report-eval-llm-labelonly.json (fused+llm),
    report-eval-v02.json (fused-nollm). Модуль на диске = labels-only.
  * вариант «гибрид» (`--seed-weight 180 --llm-freq 321`, seeds на
    пониженном весе + sif≈180 вместо 255): holdout nave r50 −0.001 /
    torrey −0.002 (паритет), P@10 +0.008/+0.016, nDCG +0.006/+0.025,
    torrey MRR +0.046, hit@50 +0.026, pool_cov +0.014/+0.034 —
    лучший профиль из трёх: покрытие seeds сохранено, размывания нет.
    Формальный гейт «r50 ≥ +0.01» по-прежнему не выполнен; канал
    recall@50-нейтрален, поднимает точность и покрытие пула.
    Модуль на диске = гибрид; `report-eval-llm-hybrid.json`.
