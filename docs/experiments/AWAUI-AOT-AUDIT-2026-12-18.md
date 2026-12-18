# AwAUI: аудит совместимости с NativeAOT

Дата: 2026-12-18. Линия: оценка миграции StudyBible на .NET + AwAUI.
Метод: механический grep ~1300 кандидатных строк рефлексии по 77 проектам репозитория AwAUI (`/home/ged300/StudyBible/.empryo/tmp/awaui-lab/AwAUI`), классификация каждой строки по коду (BLOCKER / RISK / SAFE / NOISE) в пяти батчах, затем независимая выборочная верификация: все 30 заявленных BLOCKER/RISK-мест проверены по коду, 40 случайных SAFE/NOISE-строк и 25 случайных hits проверены на покрытие.

**TL;DR: в runtime-библиотеках AwAUI ровно один настоящий блокер NativeAOT — строковые property-path биндинги в `src/AwAUI.Mvvm/PropertyPath.cs`. Плюс ~4 места RISK (DataGrid, ServiceProviderExtensions.Activate, LocalizationContentProvider). Все остальные 22 BLOCKER — dev-инструменты в `src/tools`, которые под NativeAOT не собираются и на миграцию не влияют. Рантайм-ядро AwAUI по сути AOT-чистое.**

## 1. Главный итог

Единственный настоящий BLOCKER рантайм-библиотек — `src/AwAUI.Mvvm/PropertyPath.cs:323-455`. `PropertyPathSegment` резолвит свойства и индексаторы по строковому пути через `type.GetProperty(Name, ...)` и `PropertyInfo.GetValue/SetValue` на `current.GetType()` — типе пользовательской VM, неизвестном триммеру. Методы помечены `[RequiresUnreferencedCode]`, `[DynamicallyAccessedMembers]` стоит только на параметре, но реальный тип приходит из объекта в рантайме — под NativeAOT свойства VM будут вырезаны, строковые биндинги (`Binding Path="..."`) перестанут работать. Автор сам помечает обходной путь в шапке файла: для NativeAOT использовать `ObservableStateAdapter`/`CollectionView`.

Плюс ~4 места RISK в рантайме:

- `src/AwAUI.Controls.DataGrid/DataGridBinding.cs` — поиск свойств по строке пути биндинга на типе строки пользователя (`GetProperty(name, Public|Instance)` :44-45, `GetType()` → `Resolve()` :58,66,107,113, `GetProperties()` + `GetGetMethod()` для AutoGenerateColumns :324-327). Автор сам пометил `UnconditionalSuppressMessage(IL2070)` с justification «AOT apps should use DataGridTemplateColumn or preserve row types».
- `src/AwAUI.Controls.DataGrid/DataGrid.cs:671` — `_sourceItemType ??= item?.GetType()` идёт в `GenerateAutoColumns` → `DataGridBinding.GetBindableProperties` (:704). Цепочка подтверждена ревью.
- `src/AwAUI.Mvvm/ServiceProviderExtensions.cs:56-65` — `GetConstructors` + сортировка + `ctor.Invoke` по `Type` от вызывающего (`Activate`). Параметр аннотирован `DynamicallyAccessedMembers(PublicConstructors)`, но сработает только если приложение сохранит конструкторы активируемых типов.
- `src/Localization/AwAUI.Localization/Sources/LocalizationContentProvider.cs` — `EmbeddedResourceContentProvider` (:274-289): `GetManifestResourceNames()` + `GetManifestResourceStream()`. Под trimming embedded-ресурсы без явного сохранения могут вырезаться; библиотека этот путь ничем не аннотирует. Спорно: manifest-ресурсы под NativeAOT работают, если ресурс не вырезан триммером — проверить на практике.

## 2. Остальные BLOCKER — dev-инструменты

22 из 23 BLOCKER сидят в `src/tools` и под NativeAOT не собираются в принципе:

- `src/tools/AwAUI.HotReload.Agent/HotReloadAgentClient.cs` — 14 строк: `AssemblyLoadContext.LoadFromStream`, `MakeGenericType`, `GetMethod` + `MethodInfo.Invoke` по именам, `CreateDelegate`, `asm.GetType(name)` по строке. Collectible ALC и делегаты из произвольных сборок под NativeAOT не работают.
- `src/tools/AwAUI.PreviewWorker/PreviewSession.cs` — 8 мест: загрузка пользовательской сборки через `LoadFromStream`, `Activator.CreateInstance`, `GetProperties`/`SetValue` по именам из IDE-протокола, скан `[AwAuiPreview]`-атрибутов, `GetMethod("Register").Invoke`, `GetTypes()` + `ctor.Invoke` для Application-подкласса.

На миграцию это не влияет: hot-reload агент и preview-воркер остаются десктопными dev-инструментами и в AOT-приложение не входят.

## 3. Вывод для миграции

Рантайм-ядро AwAUI по сути AOT-чистое: вся остальная «рефлексия» в выдаче — это `?.Invoke` делегатов и событий, `typeof(T)`-сравнения, `GetType().Name` в текстах ошибок, `[UnmanagedCallersOnly]`-колбэки, source-gen JSON (`[JsonSerializable]`), `JsonElement.TryGetProperty` в CLI/LanguageServer и `CollectionBuilder`-атрибуты. Работа по миграции сводится к замене/переписыванию строковых биндингов в MVVM-слое и DataGrid на compile-time подход (source generators / явные акцессоры), либо к отказу от этих функций. Это хорошая новость для оценки объёма миграции: реальный фронт работ — один кластер в `AwAUI.Mvvm` плюс DataGrid, а не весь движок.

Оговорка: SAFE-вердикты для аннотированной рефлексии (`RouteTable.cs:91-97` — `GetConstructor` + `ConstructorInfo.Invoke` по `TPage`, `ViewLocator.cs:121` — `Activator.CreateInstance<TView>`) корректны только пока пользователь вызывает аннотированные перегрузки (`[DynamicallyAccessedMembers(PublicConstructors)]`); factory-перегрузки существуют как fallback.

## 4. Приложение: все BLOCKER/RISK-места

Пути относительно `src/` репозитория AwAUI. Адреса — из batch-отчётов; при чинке перепроверять точные строки (см. оговорку ниже).

| Файл:строка | Класс | Пояснение |
|---|---|---|
| AwAUI.Mvvm/PropertyPath.cs:323-455 | BLOCKER | `GetProperty(current.GetType())` + `PropertyInfo.GetValue/SetValue`, индексатор `GetDefaultIndexer(instance.GetType())` — строковый путь биндинга по runtime-типу пользовательской VM; `[RequiresUnreferencedCode]` на методах, обход — ObservableStateAdapter/CollectionView |
| AwAUI.Mvvm/ServiceProviderExtensions.cs:56-65 | RISK | `GetConstructors` + `ctor.Invoke` по `Type` от вызывающего; DAM(PublicConstructors) на параметре :49, зависит от сохранения конструкторов приложением |
| Localization/AwAUI.Localization/Sources/LocalizationContentProvider.cs:5 | RISK | `using System.Reflection`; реальное место — `EmbeddedResourceContentProvider` :274-289 (`GetManifestResourceNames`/`GetManifestResourceStream`), embedded-ресурсы под триммером — спорно, проверить на практике |
| AwAUI.Controls.DataGrid/DataGridBinding.cs:44-45 | RISK | `current.GetProperty(name, Public\|Instance)` — поиск свойства по строке пути биндинга на типе строки пользователя; suppress IL2070 :19-22 |
| AwAUI.Controls.DataGrid/DataGridBinding.cs:58,66,107,113 | RISK | `item.GetType()` → `Resolve()` — GetType кормит строковую рефлексию по типам пользователя |
| AwAUI.Controls.DataGrid/DataGridBinding.cs:324-327 | RISK | `GetBindableProperties`: `type.GetProperties()` + `GetGetMethod()` для AutoGenerateColumns; suppress :313-316 |
| AwAUI.Controls.DataGrid/DataGrid.cs:671 | RISK | `_sourceItemType ??= item?.GetType()` → `GenerateAutoColumns` → `GetBindableProperties` (:704) |
| tools/AwAUI.HotReload.Agent/HotReloadAgentClient.cs:7,233,236,249,252,259,262,314,327,330,336,352,420,421 | BLOCKER | Hot-reload агент: `LoadFromStream`, `MakeGenericType`, `GetMethod`+`MethodInfo.Invoke` по именам, `CreateDelegate`, `asm.GetType(name)` — dev-tool, в шипящийся движок не входит |
| tools/AwAUI.PreviewWorker/PreviewSession.cs:198,228,268 | BLOCKER | `typeof(Component).IsAssignableFrom(t)` по типам из `LoadFromStream` (:191-193,:263-264) — collectible ALC + IL-загрузка несовместимы с NativeAOT; dev-tool |
| tools/AwAUI.PreviewWorker/PreviewSession.cs:316 | BLOCKER | `chosen.Factory.Invoke(null, null)` — MethodInfo.Invoke по статическому методу пользовательского компонента |
| tools/AwAUI.PreviewWorker/PreviewSession.cs:322 | BLOCKER | `Activator.CreateInstance(componentType)` без аннотаций |
| tools/AwAUI.PreviewWorker/PreviewSession.cs:352-363 | BLOCKER | `GetProps()`: `GetType().GetProperties()` + `p.GetValue()` по public-свойствам пользовательского компонента |
| tools/AwAUI.PreviewWorker/PreviewSession.cs:373-378 | BLOCKER | `SetProp()`: `GetProperty(name)` + `SetValue` по имени из IDE-протокола |
| tools/AwAUI.PreviewWorker/PreviewSession.cs:653-656 | BLOCKER | `GetCustomAttribute<AwAuiPreviewHostAttribute>()` + `Activator.CreateInstance(attr.HostType)` |
| tools/AwAUI.PreviewWorker/PreviewSession.cs:749-759 | BLOCKER | `DiscoverVariants`: `GetMethods` + `GetCustomAttributes<AwAuiPreviewAttribute>` по пользовательскому компоненту |
| tools/AwAUI.PreviewWorker/PreviewSession.cs:933 | BLOCKER | `GetMethod("Register").Invoke` по методу AwAUI.Shadcn.ShadcnTheme |
| tools/AwAUI.PreviewWorker/PreviewSession.cs:948-955 | BLOCKER | `userAssembly.GetTypes()` + `GetConstructor` + `ctor.Invoke` для Application-подкласса пользователя |
| tools/AwAUI.PreviewWorker/PreviewSession.cs:591-592,604-605 | RISK | `GetCustomAttribute<ComponentSourceAttribute>()` — атрибут может быть вырезан триммером; избыточно, весь файл уже BLOCKER как dev-tool |

## 5. Методологическая оговорка

Независимое ревью (`REVIEW.md`) дало вердикт «да с оговорками»: фактическая точность по коду 100% (ничего не выдумано), ошибок класса в runtime-библиотеках нет, покрытие hits полное (25/25), выборка SAFE/NOISE 40/40 верна. Оговорки:

- 22 из 23 BLOCKER — dev-инструменты (`src/tools`), которые под NativeAOT не собираются; реальный объём миграционной работы — 1 BLOCKER + ~4 RISK в рантайме.
- Единичные неточности адресов: `LocalizationContentProvider.cs:5` указывает на `using System.Reflection`, а не на тело `EmbeddedResourceContentProvider` (:274-289); формулировка «manifest-ресурсы не поддерживаются под NativeAOT» неточна. При чинке перепроверять точные адреса — местами ссылка на using-строку вместо тела класса.
- SAFE-вердикты для аннотированной рефлексии корректны только при вызове аннотированных перегрузок.

## 6. Эмпирическая проверка (2026-12-18)

Статический аудит подтверждён реальными публикациями NativeAOT: смоук-тест ядра (`tests/AwAUI.AotSmokeTests`) собрался с нулём предупреждений триммера/AOT и отработал рендер. Зонд `AwAUI.AotMvvmProbe` показал, что строковые биндинги MVVM и DataGrid молча ломаются: 13/14 проверок FAIL без единого исключения, а контрольная публикация с корневанием сборки зонда — 13/13 ALL-PASS. Режим отказа худший: `TryGet`/`TrySet` возвращают false/null, автогенерация колонок даёт ноль колонок, приложение «работает», но данные не текут. По итогам отправлено внешнее issue в AwAUI/AwAUI#61. Полный отчёт: [AWAUI-AOT-EMPIRICAL-2026-12-18.md](AWAUI-AOT-EMPIRICAL-2026-12-18.md).
