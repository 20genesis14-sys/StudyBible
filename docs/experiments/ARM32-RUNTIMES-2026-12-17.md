# Фактчек: 32-битный ARM Android (armeabi-v7a) в рантаймах .NET

Дата проверки: 2026-12-17. Машина: Linux x64, .NET SDK 11.0.100 + 10.0.115, workload `android` 37.2.65/11.0.100, Android SDK + JDK 21.

**Итог одной строкой: выпускать приложение для armeabi-v7a на NativeAOT можно только на .NET 11 — APK собирается и линкуется в настоящий 32-битный ARM native-код; но Microsoft официально помечает Android NativeAOT как experimental, т.е. «собирается, живьём на 32-битном железе почти никем не проверено». На .NET 10 — нет: пакета arm32 для NativeAOT не существует в стабильных версиях вовсе.**

## Сводная таблица: рантайм × 32-бит ARM Android

| Рантайм / версия | Заявлено официально | Пакет arm32 существует (стабильный) | Собирается фактически (эта машина) |
|---|---|---|---|
| **.NET 11 CoreCLR** android-arm | Да — один из трёх поддерживаемых RID [1] | Да: `Microsoft.Android.Runtime.CoreCLR.37.android-arm` 37.2.29/31/65 [4] | **ДА** — `dotnet publish -r android-arm` exit 0, в APK `lib/armeabi-v7a/libcoreclr.so` (ELF 32-bit ARM, «for Android 24», NDK r27c) |
| **.NET 11 NativeAOT** android-arm | Да, но «experimental» — тот же набор RID, что у CoreCLR [1] | Да: `Microsoft.Android.Runtime.NativeAOT.37.android-arm` 37.2.29/31/65 [4]; нижележащий `Microsoft.NETCore.App.Runtime.NativeAOT.linux-bionic-arm` 11.0.0/11.0.1 [5] | **ДА** — publish exit 0, в APK единственный `lib/armeabi-v7a/libnet11aot.so` (ELF 32-bit ARM, «for Android 24», NDK r28c; ILCompiler 11.0.0, фаза `Generating native code` прошла) |
| **.NET 11 Mono** android-arm | Да (в .NET 11 Mono не дефолт, но в манифесте присутствует) | Да: `Microsoft.Android.Runtime.Mono.37.android-arm` 37.2.65 [6] | Не собирал отдельно: net11 Mono не запрошен задачей, факт пакета в манифесте документирован |
| **.NET 10 Mono** android-arm | Да — единственный 32-бит ARM рантайм .NET 10 | Да: `Microsoft.Android.Runtime.Mono.36.android-arm` до 36.1.135 (2026-12-07) [7] | **ДА** — publish exit 0, в APK `lib/armeabi-v7a/libmonosgen-2.0.so` + Mono-AOT `libaot-*.dll.so` на каждую сборку |
| **.NET 10 NativeAOT** android-arm | Нет | **НЕТ**: `Microsoft.Android.Runtime.NativeAOT.36.android-arm` — только preview/rc (последний 36.0.0-rc.1.285 от 2025-09-09), стабильных 36.x нет [8]; в манифесте 36.1.135 NativeAOT есть только для android-arm64 и android-x64 | **НЕТ** — падает на restore: `error NETSDK1181: ошибка при получении версии пакета: пакет "Microsoft.Android.Runtime.NativeAOT.36.android-arm" отсутствует в манифестах рабочей нагрузки` |
| **.NET 10 CoreCLR** android-arm | Нет | **НЕТ**: `Microsoft.Android.Runtime.CoreCLR.36.android-arm` — только preview/rc, стабильных нет [9]; в манифесте 36.1.135 CoreCLR есть только для android-arm64/x64 | Не собирал (бессмысленно — пакета нет апстрим) |

Правильный RID для приложений — `android-arm` (не `linux-bionic-arm`; последний — bare-metal RID для консольных/ shared-lib NativeAOT-сценариев вне Android-ворклоада, и в нём официально документированы только arm64/x64 [10]).

## Минимальный API level

- **.NET 11: API 24 (Android 7.0) для всех трёх рантаймов — Mono, CoreCLR и NativeAOT.** Официальный breaking change: «.NET for Android также использует уровень API 24 как минимум для Mono, CoreCLR и NativeAOT» [2]. Подтверждено эмпирически: обе .so в собранных APK помечены `for Android 24`.
- **.NET 10: API 21 (Android 5.0).**
- Практический вывод: под armeabi-v7a устройства с Android 5.x/6.x (которых среди 32-битных немало) .NET 11 в принципе не попадает — независимо от рантайма. Если нужны API 21–23, единственный путь — .NET 10 + Mono.

## x86 (32-бит)

- **.NET 11: `android-x86` не существует вовсе** — breaking change: «CoreCLR doesn't have an android-x86 runtime identifier. The .NET 11 Android workload doesn't provide CoreCLR runtime files for 32-bit x86». Только `android-x64` [3].
- В .NET 10 `android-x86` был Mono-only (пакет `Microsoft.Android.Runtime.Mono.36.android-x86` есть в манифесте 36.1.135).
- Заметь: 32-битный x86 и 32-битный ARM — разные судьбы: x86 выкинули, ARM32 наоборот вернули/включили в .NET 11 для всех трёх рантаймов.

## Хронология из dotnet/android (почему советники противоречили)

- **PR dotnet/android#11172 «Enable CoreCLR runtime pack for android-arm (armeabi-v7a)» — влит в main 2026-07-06** [11]. До этого (середина 2026) CoreCLR-пакета arm32 действительно не было — утверждение первого советника было верно *на тот момент и для CoreCLR .NET 10/ранних превью*, но устарело к .NET 11 GA (2026-11-10).
- **PR dotnet/android#11423 «Enable android-arm NativeAOT pack wiring» — влит 2026-06-26** (в ветку фичи CoreCLR-arm) [12]. Включает `SupportNativeAOT` для android-arm, вайринг в манифесты, `armeabi-v7a` в список NativeAOT ABI. То есть NativeAOT arm32 — осознанно завезённая фича .NET 11, а не случайный артефакт.
- «NativeAOT под 32-бит ARM на Android не поддерживается вовсе» — **неверно для .NET 11**, верно для всех стабильных .NET ≤ 10.
- «Официально заявлен и для CoreCLR, и для NativeAOT, но на практике мало проверено» — **ближе к правде для .NET 11**: заявлено и собирается; «experimental» — дословный статус из документации Microsoft [1], а не оценка советника.

## Эмпирика: точные команды и результаты

Все сборки — минимальное Android-приложение (одна Activity), `dotnet publish -c Release -r android-arm -p:AndroidPackageFormat=apk`, JAVA_HOME=jdk21, строго по одной. Лаборатория: `.empryo/tmp/arm32fact/`.

| Проект | Команда | Результат |
|---|---|---|
| net11clr (net11.0-android, без PublishAot) | publish -r android-arm | exit 0; APK 1.7 МБ: `libcoreclr.so` 3.0 МБ, `libclrjit.so` 1.4 МБ, `libmonodroid.so`, `libSystem.*` под `lib/armeabi-v7a/` |
| net11aot (net11.0-android, PublishAot=true) | publish -r android-arm | exit 0; APK 1.7 МБ: единственная `libnet11aot.so` 3.4 МБ — всё AOT-скомпилировано в один нативный бинарь, никаких libcoreclr/libmono |
| net10mono (net10.0-android, SDK 10.0.115 через global.json) | publish -r android-arm | exit 0; `libmonosgen-2.0.so` + Mono-AOT `libaot-<assembly>.dll.so` под `lib/armeabi-v7a/` |
| net10aot (net10.0-android, PublishAot=true) | publish -r android-arm | **exit 1 на restore**: `error NETSDK1181 … пакет "Microsoft.Android.Runtime.NativeAOT.36.android-arm" отсутствует в манифестах рабочей нагрузки` |

Оговорка о чистоте net10aot-прогона: локально установленный манифест net10 на машине — 36.1.2 (устаревший). Но ошибка репрезентативна: свежий манифест 36.1.135 (2026-12-07) скачан с NuGet и проверен напрямую — `Microsoft.Android.Runtime.NativeAOT.36.android-arm` отсутствует и в нём; arm32 там есть только у Mono. NETSDK1181 — не артефакт локальной машины, а точное отражение апстрима.

## Что это значит для миграции

1. Если 32-бит ARM нужен и целимся в .NET 11 — любой из трёх рантаймов технически доступен, включая NativeAOT; ограничение не в arm32, а в статусе NativeAOT «experimental» и в API 24+.
2. Если нужны устройства Android 5.x–6.x — только .NET 10 Mono (и тогда никакого NativeAOT/CoreCLR ни на каком ABI 32-бит).
3. «Никто не проверял вживую» — корректная формулировка: ILC arm32-linux кодеген mature (linux-arm glibc поддерживается с .NET 8), но связка NativeAOT+Android+arm32 именно как Android-ворклоад вышла в .NET 11 и в документации прямо названа experimental. Рекомендуется smoke-тест на реальном/эмулированном arm32 устройстве до решения.

## Источники

1. Microsoft Learn, .NET for Android warning XA0036: «In .NET 11, CoreCLR supports these three RIDs [android-arm;android-arm64;android-x64]. Android NativeAOT is experimental and supports the same set.» — https://learn.microsoft.com/en-us/dotnet/android/messages/xa0036
2. Microsoft Learn, Breaking change: Minimum Android API level raised to 24 — https://learn.microsoft.com/en-us/dotnet/core/compatibility/maui/11/android-minimum-api-level
3. Microsoft Learn, Breaking change: Android x86 is not supported — https://learn.microsoft.com/en-us/dotnet/core/compatibility/maui/11/android-x86-unsupported
4. NuGet `Microsoft.Android.Runtime.NativeAOT.37.android-arm` / `Microsoft.Android.Runtime.CoreCLR.37.android-arm` — стабильные 37.2.29 (2026-11-10), 37.2.31, 37.2.65 (2026-12-08). Проверено через registration API nuget.org.
5. NuGet `Microsoft.NETCore.App.Runtime.NativeAOT.linux-bionic-arm` — стабильные 10.0.11–10.0.16 и 11.0.0/11.0.1 (последние 2026-12-08).
6. Манифест `Microsoft.NET.Sdk.Android.Manifest-11.0.100` 37.2.65 (data/WorkloadManifest.json, скачан и проверен напрямую): 19 пакетов, включая Mono/CoreCLR/NativeAOT для android-arm.
7. NuGet `Microsoft.Android.Runtime.Mono.36.android-arm` — стабильные до 36.1.135 (2026-12-07).
8. NuGet `Microsoft.Android.Runtime.NativeAOT.36.android-arm` — только 36.0.0-preview.3…36.0.0-rc.1.285 (последний 2025-09-09); стабильных нет.
9. NuGet `Microsoft.Android.Runtime.CoreCLR.36.android-arm` — только preview/rc, стабильных нет. Манифест `Microsoft.NET.Sdk.Android.Manifest-10.0.100` 36.1.135 (проверен напрямую): CoreCLR и NativeAOT — только android-arm64/android-x64; Mono — все четыре ABI включая arm и x86.
10. dotnet/runtime, docs `src/coreclr/nativeaot/docs/android-bionic.md` (main): «only possible to publish for two Bionic RID: linux-bionic-arm64 and linux-bionic-x64»; minimum API 24 в .NET 11. — https://github.com/dotnet/runtime/blob/main/src/coreclr/nativeaot/docs/android-bionic.md
11. dotnet/android PR #11172 — https://github.com/dotnet/android/pull/11172 (merged 2026-07-06)
12. dotnet/android PR #11423 — https://github.com/dotnet/android/pull/11423 (merged 2026-06-26)
