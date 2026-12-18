# IOS-NATIVEAOT-PROBE — жизнеспособность net11 + NativeAOT на iOS (вариант Е)

Дата: 2026-12-18. Лаборатория: облачный macOS Devin. Архивы-источники: `/home/ged300/Загрузки/net11-ios-nativeaot-probe-results-20261218-012459.zip` (pristine-прогон, матрица `probe-output/status.tsv` + логи) и `/home/ged300/Загрузки/net11-ios-nativeaot-probe-supplemental-20261218-013652.zip` (supplemental, `supplemental-logs/SUPPLEMENTAL-SUMMARY.txt`).

## 1. Цель зонда

Проверить жизнеспособность **варианта Е** (.NET 11 + NativeAOT на всех платформах, включая iOS) — ключевой вход решения владельца о направлении миграции. Зонд делался на прототипе интерлинеара `InterlinearProto.iOS` (не на полном приложении и не на AwAUI).

## 2. Окружение

- macOS 26.6.2 (arm64), Xcode 27.2 (27B52)
- .NET SDK 11.0.101, workload ios 27.2.11078/11.0.100
- Симулятор iPhone 17 / iOS 27.2 (также доступны 26.5, 27.0)

## 3. Главный результат: NativeAOT iOS работает end-to-end

Симулятор (`iossimulator-arm64`):

| Метрика | NativeAOT | CoreCLR (контроль) |
|---|---|---|
| FIRST_FRAME `cold_ms` | **37.7 мс** | 64.4 мс |
| Бандл | **27.0 МБ** | 434.5 МБ |
| Рантайм-строка | `.NET 11.0.1 aot=nativeaot backend=GPU (Metal)` | — |

- Wall-clock launch → first frame: **2.7 с** на уже загруженном симуляторе (второй замер); первый в истории запуск на свежесозданном симуляторе — 12.8 с (`manual-aot-measure/`).
- Разбор FIRST_FRAME: total=22.43 build=0.01 layout=0.01 paint=0.00 raster=22.41 — внутреннее время после холодного старта; backend GPU (Metal), скриншот `manual-aot-measure/interlinear.png`.
- Устройство (`ios-arm64`): компиляция и линковка NativeAOT успешны, нативный код сгенерирован (бандл 26.2 МБ, executable 26.6 МБ). **Запуск на реальном железе не проверялся** — нет подписанного устройства.

## 4. Ключевая оговорка: штатный publish сломан, рабочий путь — документированный обход

`dotnet publish -r iossimulator-arm64 -p:PublishAot=true` **не работает** в .NET SDK 11 по двум причинам сразу:

1. Параметр командной строки `-p:PublishAot=true` — глобальное MSBuild-состояние: оно протекает в референсы на net10.0/netstandard2.0 и роняет их сборку с **NETSDK1203/NETSDK1207** ещё до шага iOS publish.
2. Блокер `_PrePublish` для NativeAOT-симулятора в Xamarin.Shared.Sdk.Publish.targets остаётся активным — даже собственный override-таргет не помогает, потому что импортируется раньше `Microsoft.iOS.Sdk.targets` и потом перезаписывается.

Рабочий путь — **документированный Microsoft обход** через `_IsPublishing` (обе команды — SUCCESS, 0 ошибок, native code generated):

```
dotnet build app-ios/InterlinearProto.iOS.csproj -c Release -r iossimulator-arm64 -p:_IsPublishing=true -p:EnableCodeSigning=false
dotnet build app-ios/InterlinearProto.iOS.csproj -c Release -r ios-arm64         -p:_IsPublishing=true -p:EnableCodeSigning=false
```

Логи: `supplemental-logs/aot-sim-build-ispublishing.log`, `aot-device-build-ispublishing.log`.

## 5. Pristine-матрица: что падало до обхода

| Шаг | exit | Что показал |
|---|---|---|
| workload-rollback / workload-set | 1 | интерактивный workload install не работает; помог `sudo` fallback (exit 0) |
| aot-sim-stock | 1 | штатный publish симулятора — сломан (см. §4) |
| aot-sim-override | 1 | override-таргет бессилен против `_PrePublish` (порядок импорта) |
| aot-device / aot-device-build | 1 | то же через publish |
| coreclr-sim-publish | 1 | контрольный publish тоже падает |
| coreclr-sim-build | 0 | контрольный build CoreCLR собирается за 36.9 с |
| measure | 13 | измерение упало на дефектах harness (см. §6) |

Вывод pristine-прогона был бы «всё сломано» — но это в основном дефекты harness и сломанный publish, а не NativeAOT. Supplemental-прогон это разделил.

## 6. Дефекты harness зонда (чтобы никто не повторил)

1. `copy_apps` в run-probe.sh копировал промежуточный `obj/.../codesign/*.app` поверх полного `bin/*.app` — измерение пыталось установить неполный бандл и падало с Missing bundle ID.
2. `measure.sh` искал FIRST_FRAME только в stdout, а приложение пишет его в **stderr**.
3. Автовыбранный симулятор iPhone Duo имеет два дисплея — `simctl io screenshot` требует `--display`.
4. Собственный `NativeAotSimulatorPublishOverride.targets` импортируется до Xamarin-таргетов и перезаписывается — override-таргеты против `_PrePublish` не работают, только `_IsPublishing=true`.

## 7. Вердикт и риски

**Вариант Е технически подтверждён:** NativeAOT на iOS собирается, запускается, рисует первый кадр за 37.7 мс через GPU/Metal и даёт бандл в 16 раз меньше CoreCLR (27.0 vs 434.5 МБ). Оговорки, которые держим в уме:

- iOS-workload для net11 — превью-линейка (RTM-манифестов нет, см. RUNTIME-VERDICT-CHECK-2026-12-17 §4).
- Штатный publish сломан — полагаемся на обход `_IsPublishing=true`, который Microsoft может изменить.
- Нет прогона на реальном железе (подпись, CADisplayLink, safe area, память) — закрывается позже на этапе iOS.
- Зонд мерил **рантайм NativeAOT**, а не бэкенд AwAUI — жизнеспособность `AwAUI.iOS` на нашем приложении этим не доказана.

Источники: архивы `net11-ios-nativeaot-probe-results-20261218-012459.zip` и `net11-ios-nativeaot-probe-supplemental-20261218-013652.zip` в `/home/ged300/Загрузки/`; ключевая сводка — `supplemental-logs/SUPPLEMENTAL-SUMMARY.txt`.
