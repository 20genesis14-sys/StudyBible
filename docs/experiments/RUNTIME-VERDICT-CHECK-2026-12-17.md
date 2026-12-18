# RUNTIME-VERDICT-CHECK — что реально мерили замеры .NET на Android, и правильная матрица

Дата: 2026-12-17. Лаборатория: `.worktrees/mito-nativeaot-net-android-d7d7792506/.empryo/tmp/tabs/tab-mxr69tdck8uz/aotlane/`. Телефон: adb `b2656e6b` (PKJ110). SDK: dotnet 11.0.101 (и net10 workload для таргета net10.0-android).

## 1. Вердикт по каждому APK: что внутри vs что думали

Метод: `unzip -l` по `lib/arm64-v8a/`. Сигнатуры рантаймов:
- Mono: `libmonosgen-2.0.so` (+ `libaot-*.dll.so` при Mono AOT)
- CoreCLR: `libcoreclr.so` + `libclrjit.so`
- NativeAOT: ни того ни другого — один большой `lib<App>.so` (весь managed код в нативном образе)

| Проект | Конфиг | Что думали | Что реально в APK | Вердикт |
|---|---|---|---|---|
| `app` (net10.0-android) | Release | Mono | `libmonosgen-2.0.so` + 16 `libaot-System.*.dll.so` | **Mono + MonoAOT, net10 — как задумано** |
| `app-aot` (net10, PublishAot) | Release | NativeAOT | один `libInterlinearProto.so` (17.5 МБ), никаких mono/coreclr | **NativeAOT, net10 — как задумано** |
| `p11mono` (net11, `UseMonoRuntime=true`) | — | «Mono на net11» | **APK не существует — сборка падает** | **Фантом: NETSDK1242, см. §2** |
| `p11clr` (net11) | Debug | CoreCLR | `libcoreclr.so` + `libclrjit.so` | CoreCLR net11 — но Debug-конфигурация |
| `p11clr` (net11) | Release | CoreCLR | `libcoreclr.so` + `libclrjit.so` + `libassembly-store.so` | **CoreCLR net11 — как задумано** (собран заново 17.12, см. §3) |
| `p11aot` (net11, PublishAot) | Debug | NativeAOT | `libcoreclr.so` + `libclrjit.so` | **В Debug ILC не запускается — едет CoreCLR** (вчерашний вывод подтверждён) |
| `p11aot` (net11, PublishAot) | Release | NativeAOT | один `libInterlinearProto.so` (12.4 МБ) | **NativeAOT, net11 — как задумано** |
| `mt10m` / `memtest` (net10) | Release | Mono | `libmonosgen-2.0.so` + `libaot-*` | Mono net10 — корректно |
| `mt11` / `mt11c` (net11) | Release | CoreCLR | `libcoreclr.so` + `libclrjit.so` | CoreCLR net11 — корректно |
| `mt11a` / `memtest-aot` (PublishAot) | Release | NativeAOT | один `libmemtest.so` | NativeAOT — корректно |

## 2. «Mono на net11» — фантом, причём громкий, а не молчаливый

`p11mono/InterlinearProto.csproj` содержит `<UseMonoRuntime>true</UseMonoRuntime>`. SDK 11 **не игнорирует его молча** — сборка падает за 2.7 секунды (`b11mono.log`):

```
error NETSDK1242: Сборка проектов Android с использованием среды выполнения Mono не поддерживается
в .NET 11.0 и более поздних версиях. Используйте среду выполнения CoreCLR или целевую платформу .NET 10.0.
```

Ни одного APK у `p11mono` нет и никогда не было. Значит:
- **Замера «Mono на net11» в природе не существовало** — не потому что mono молча подменили на CoreCLR, а потому что APK не собрался вообще.
- Все вчерашние замеры по net11 (`aw11clr`, `aw11aot`, `mt11c`, `mt11a`) мерили то, что написано: CoreCLR и NativeAOT соответственно. Подмены рантайма не было.
- Один реальный изъян вчерашних данных: на момент замеров `cold11.txt`/`coldext.txt` у `p11clr` существовал **только Debug APK** (`bin/Release` отсутствовал; Release-лог `b11clr.log` есть, но артефакт не сохранился). Т.е. цифры `aw11clr` TotalTime≈230 мс / PSS≈129 МБ — это, скорее всего, **Debug CoreCLR** (без тримминга, с отладочными настройками JIT). Для сравнения в матрице ниже CoreCLR пересобран в Release.

## 3. Правильная матрица (замерено 17.12.2026, всё Release, холодный старт)

Метод: `am start -W` TotalTime, 5 прогонов после `force-stop`, медиана; PSS через `dumpsys meminfo` после старта. Сырые данные: `results/matrix-verified.txt` в лаборатории. Все четыре APK установлены на одно устройство одновременно, прогоны чередовались по пакетам.

| Вариант | Рантайм (проверен в APK) | Холодный старт, медиана | PSS после старта | Размер APK |
|---|---|---|---|---|
| **net10.0-android** `app` | Mono + MonoAOT | **469 мс** (459–507) | **85 МБ** | **6.5 МБ** |
| **net11.0-android** `p11clr` | CoreCLR | **241 мс** (233–284) | **117 МБ** | **12.4 МБ** |
| **net10.0-android** `app-aot` | NativeAOT | **174 мс** (166–201) | **58 МБ** | **7.2 МБ** |
| **net11.0-android** `p11aot` | NativeAOT | **150 мс** (134–164) | **54 МБ** | **5.5 МБ** |

Сравнение с вчерашними (coldext.txt): mono 466–524 (совпадает, тот же APK), aw11clr 214–244 (Debug! — Release оказался не быстрее, 233–284, но PSS ниже: 117 vs 129 МБ), aw11aot 138–155 (совпадает).

Время сборок Release (машина 16 ГБ, последовательно): NativeAOT net11 ~52–56 с, CoreCLR net11 ~56–71 с, микроправка Debug CoreCLR ~12.6 с.

## 4. iOS на net10: Mono или CoreCLR?

**Mono.** По официальным источникам:

- dotnet/macios wiki, .NET 11 release notes: «iOS, tvOS and Mac Catalyst apps **now** use CoreCLR, joining macOS, which has used CoreCLR since .NET 6» — т.е. до .NET 11 iOS/tvOS/MacCatalyst были на Mono. https://github.com/dotnet/macios/wiki/.NET-11-release-notes
- Microsoft Learn (macios/interpreter): «In .NET 11+, CoreCLR is the runtime… **In .NET 10, Mono is the default runtime** on these platforms; experimental CoreCLR opt-in configurations are documented separately.» https://learn.microsoft.com/en-us/dotnet/maui/macios/interpreter
- dotnet/macios build-properties: «Runtime-specific Mono properties… apply to supported builds targeting **.NET 10 or earlier that use the Mono runtime**». https://github.com/dotnet/macios/blob/main/docs/building-apps/build-properties.md
- What's new in .NET MAUI for .NET 11: «If your app must keep using Mono, keep it on .NET 10». https://learn.microsoft.com/en-us/dotnet/maui/whats-new/dotnet-11

Нюанс по версии: `Microsoft.NET.Sdk.iOS.Manifest-10.0.100` версии **27.0.10722** (28.09.2026) — это манифест workload **.NET 10** (линейка 10.0.1xx) с поддержкой Xcode 27; нумерация 27.x — это версия биндингов Xcode, а не .NET 11. Для .NET 11 канала 11.0.1xx публичного RTM-манифеста iOS/tvOS/MacCatalyst на момент проверки нет — только превью/RC (напр. `27.0.12212-net11-rc.2`). https://www.nuget.org/packages/Microsoft.NET.Sdk.iOS.Manifest-10.0.100

Вывод для облачного iOS-теста: сборка `net10.0-ios` через манифест 27.0.10722 идёт на **Mono** (с Mono AOT — на iOS JIT запрещён, так что full-AOT). Это валидный supported-путь Microsoft на сегодня.

## 5. Выводы для развилки миграции

1. **Mono на net11 не существует и не подменяется молча** — SDK падает с NETSDK1242. Риск «замерили не то» для mono/net11 исключён полностью.
2. Реальная развилка Microsoft на 12.2026:
   - **net10 + Mono** — классика: холодный старт 469 мс, 85 МБ PSS, APK 6.5 МБ. Поддерживаемый путь, но .NET 10 — предпоследний мажор.
   - **net11 + CoreCLR** — старт в 2 раза быстрее Mono (241 мс), но **+32 МБ PSS** (117 vs 85) и **APK в 2 раза больше** (12.4 vs 6.5 МБ). Плюс для net11 нет RTM-манифестов iOS — миграция iOS на net11 пока упирается в превью.
   - **net11 + NativeAOT** — лучший по всем трём метрикам: 150 мс, 54 МБ, 5.5 МБ. Быстрее и легче даже net10 NativeAOT. Но: NativeAOT на Android у Microsoft остаётся opt-in/экспериментальным, рефлексия/динамика требуют rd.xml/тримминг-аннотаций, а тулчейн ILC для android-arm64 идёт через превью-пакеты.
3. Вчерашний вывод «Debug p11aot едет на CoreCLR» подтверждён статическим анализом: Debug не запускает ILC, в APK лежат `libcoreclr.so`/`libclrjit.so`. Для честных замеров NativeAOT — только Release.
4. Цифры `aw11clr` из вчерашних cold11.txt/coldext.txt — Debug-сборка (единственная существовавшая на тот момент). Переснято в Release: разница по старту малая (241 vs 230 мс — в пределах шума), по памяти Release лучше на ~12 МБ.

Источники замеров: `results/matrix-verified.txt` (новые), `results/cold11.txt`, `results/coldext.txt` (вчерашние), логи `b11*.log` в лаборатории aotlane.
