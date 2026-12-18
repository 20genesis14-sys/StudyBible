# AwAUI × NativeAOT — эмпирический отчёт (реальные публикации)

Дата: 2026-12-18 (UTC). Машина: Fedora-подобный Linux x64, 16 ГБ.
- dotnet SDK: **11.0.100** (сборка таргетирует `net10.0`, см. global.json `11.0.100` + TargetFrameworks репозитория)
- clang: **23.1.6** (Fedora 23.1.6-1.fc45) — уже стоял
- zlib: `zlib-devel` в репозитории нет — Fedora 45 использует `zlib-ng-compat-devel`, он **уже был установлен** (`/usr/lib64/libz.so` присутствует); ничего устанавливать не потребовалось. Линковка NativeAOT прошла.
- Дерево: чистый `git clone` из `awaui-lab/AwAUI` в `awaui-aot-probe` (коммит `d64737c perf(core)`), локальные правки грязной копии НЕ вошли.
- Команды выполнялись с `-p:AwAUIDesktopTargetOS=Linux` для смоук-теста.

## (а) tests/AwAUI.AotSmokeTests — публикация и запуск

Команда: `dotnet publish tests/AwAUI.AotSmokeTests -c Release -r linux-x64 -p:NativeAot=true -p:AwAUIDesktopTargetOS=Linux`

- **Собирается: да.** Полная публикация с нуля (все зависимости + native codegen) заняла ~76 с.
- **Предупреждений триммера/AOT (IL2xxx/IL3xxx): НОЛЬ.** grep по всему логу `warning` — 0 совпадений, `IL\d{4}` — 0. Репозиторий действительно вылизан под AOT: это задокументировано в csproj («ноль裁剪警告») и подтверждено эмпирически.
- **Запуск: работает.** `./AwAUI.AotSmokeTests` → exit 0, вывод `AOT smoke passed: 960x640 -> aot-smoke.png` — headless-окно, клик по кнопке, рендер кадра в PNG. Весь стек (AwAUI.UI + Controls + Markup + Desktop.Linux + Render + Headless) под NativeAOT функционален.

Важный контекст: смоук-тест НЕ трогает `AwAUI.Mvvm` и `AwAUI.Controls.DataGrid` — см. (б).

## (б) Зонд AwAUI.AotMvvmProbe — MVVM + DataGrid под NativeAOT

Проект создан в `tests/AwAUI.AotMvvmProbe/` (есть только в этой копии, не в апстриме). Тестирует: `Binding("Name")`/`Binding("Nested.Value")`/`Binding("Scores[1]")` через `Attach`, `PropertyPath.TryGetValue/TrySetValue` напрямую, TwoWay write-back, DataGrid с `AutoGenerateColumns=true` по коллекции пользовательских объектов, монтируемый в headless `UIRoot`.

### Предупреждения публикации (TreatWarningsAsErrors выключен сознательно)

Публикация успешна (exit 0, ELF x86-64, stripped). Все предупреждения — **14 × IL2026**, все указывают на вызовы в зонде, ни одного внутри библиотек (они аннотированы):

| Строка в Program.cs | API | Сообщение (суть) |
|---|---|---|
| 80, 93, 106, 128 | `AwAUI.Mvvm.Binding.Attach(object, IBindingTarget)` | RequiresUnreferencedCode: строковые пути — reflection по runtime-типам, не trim-совместимы |
| 117 | `AwAUI.Mvvm.PropertyPath.TryGetValue` | то же |
| 119 | `AwAUI.Mvvm.PropertyPath.TrySetValue` | то же |
| 131 | `AwAUI.Mvvm.BindingExpression.UpdateSource` | то же |

(каждое дублируется дважды в логе — compile-time и trim-analysis — поэтому 14 строк на 7 точек). **DataGrid генерирует НОЛЬ предупреждений** — но только потому, что внутренние рефлексивные места задавлены `UnconditionalSuppressMessage(IL2070)` (см. ниже — подавлено ≠ безопасно).

### Поведение в рантайме — ключевой результат

Прогон нативного бинаря **без** дополнительной сохранности типов:

```
FAIL binding.simple.initial:   expected='Ann'  actual=<null>     ← молчит, не падает
FAIL binding.simple.notified:  expected='Bob'  actual=<null>
FAIL binding.nested.initial:   expected='deep' actual=<null>
FAIL binding.nested.notified:  expected='deeper' actual=<null>
FAIL binding.indexer.initial:  expected='s1'   actual=<null>
FAIL propertypath.get:         tryget = false                    ← путь не резолвится
FAIL propertypath.set:         write не происходит
FAIL binding.twoway.writeback: expected=41 actual=30             ← двусторонняя запись молча не работает
FAIL datagrid.autogen:         колонок 0 вместо 4                ← GetProperties() вернул пустой список
FAIL datagrid.rendered.alice:  ячейки пустые / не созданы
PROBE-RESULT: 13-FAILURES of 14 checks
```

**Вердикт по режиму отказа: МОЛЧИТ.** Никаких исключений, никакого краша. `PropertyPath.TryGetValue` возвращает `false`, `BindingExpression` пишет `null` в цель, `DataGridBinding.GetBindableProperties` возвращает пустой список → `AutoGenerateColumns` просто не создаёт ни одной колонки, ячейки — пустые. Это худший режим отказа: приложение выглядит «работающим», но данные не текут. Корень: под NativeAOT у пользовательских типов нет метаданных свойств, `GetProperty(name)`/`GetProperties()` возвращают null/пусто, а API везде спроектирован «не бросать» (`TryGet`/`TrySet`/catch-all в DataGridBinding).

### Контрольный эксперимент: корневание сборки

Повторная публикация с `-p:RootProbe=true` (`<TrimmerRootAssembly Include="AwAUI.AotMvvmProbe"/>` — сохраняет ВСЕ метаданные сборки зонда): **13/13 ALL-PASS**: все биндинги, индексаторы, nested-пути, TwoWay, автогенерация колонок и рендер ячеек работают. То есть механика AwAUI сама по себе под AOT исправна — ломается именно reflection-разрешение строковых путей по урезанным метаданным. Добавление `[DynamicallyAccessedMembers(PublicProperties)]` на класс VM **НЕ помогло** (проверено) — атрибут на типе не дотягивается через `object`-экземпляр; нужен TrimmerRootAssembly/rd.xml на типы VM или отказ от строковых путей.

Замечание: сообщение IL2026 советует «use the delegate-based overloads» — в публичном API `Binding`/`PropertyPath` таких перегрузок фактически НЕТ (есть только `SortDescription.Create<T>(Func<T,…>)`/`GroupDescription.Create<T>` в CollectionView). Реальная AOT-совместимая альтернатива в AwAUI — реактивный `State<T>`/`Computed` и прямые обращения (чем и пользуется разметка .awaui), а не Binding.

## (в) Дополнительные риски — не-grep-овые находки с адресами

1. **`src/AwAUI.Controls.DataGrid/DataGridBinding.cs:17-54`** — `Resolve()` ходит по `type.GetProperty` цепочкой сегментов; задавлено `UnconditionalSuppressMessage(IL2070)` с обоснованием «AOT apps should use DataGridTemplateColumn». Подавление скрывает предупреждение от разработчика, но runtime-поведение остаётся сломанным (подтверждено в (б)). То же `GetBindableProperties` (`DataGridBinding.cs:311-334`) и парсинг значений `Enum.Parse` (`DataGridBinding.cs:205`) при редактировании enum-колонок.
2. **`src/AwAUI.Mvvm/`** — весь пакет по сути reflection-first: `PropertyPath.cs` (GetProperty в `PropertyPathSegment.GetProperty:374`, индексаторы `GetDefaultIndexer:450`), `Binding.Attach/AttachTo` (`Binding.cs:71-93`), `PropertyBindingTarget` (`Binding.cs:180`), `ObservableStateAdapter(source, path)` (`ObservableStateAdapter.cs:31`), `SortDescription(string)`/`GroupDescription(string)` в `CollectionView.cs:29-105` — везде RUC-аннотации, все молча деградируют. Пакету не хватает честного `<IsAotCompatible>false</IsAotCompatible>` (как у DataGrid — там он выставлен, `AwAUI.Controls.DataGrid.csproj`).
3. **`src/AwAUI.Mvvm/ViewLocator.cs:121`** — `Activator.CreateInstance<TView>()`: безопасен только благодаря `[DynamicallyAccessedMembers(PublicConstructors)]` на generic-параметре (`ViewLocator.cs:52`) — корректно аннотировано, но это ещё одна точка, где неверное использование (Register без аннотации со стороны вызывающего кода невозможно — хорошо) требует сохранности конструкторов.
4. **`src/AwAUI.UI/Navigation/RouteTable.cs:20-41`** — `Map<TPage>() where TPage : new()` + вариант с `DynamicallyAccessedMembers(PublicConstructors)` — аннотировано корректно, низкий риск.
5. **`src/AwAUI.UI/HotReload/AwAuiMetadataUpdateHandler.cs:39-70`** — `type.GetMethods` + `MethodInfo.Invoke` для повторной регистрации стилей после hot reload. Задавлено UnconditionalSuppressMessage с корректным обоснованием: hot reload не работает в AOT-процессе вообще. Не риск для публикаций, но код физически в рантайм-сборке.
6. **`.awaui` разметка — риска НЕТ.** Разметка компилируется source-генератором `AwAUI.Markup.Generator` в C# на этапе сборки (`src/Markup/AwAUI.Markup.Compiler` — Roslyn-пайплайн, только compile-time). В рантайме нет ни загрузчика разметки, ни резолва классов по именам из строк — подтверждено нулём IL-предупреждений смоук-теста, который рендерит реальный `SmokeView.awaui`. Разрешение тегов — по namespace-подсказкам MSBuild (`AwAUIMarkupNamespaces` в `AwAUI.Markup.props`) на этапе компиляции.
7. **JSON — риска НЕТ в рантайме.** `AwAUI.UI/DevTools/AgentProtocol.cs:51-56` использует source-generated `JsonSerializerContext` (AOT-правильно). Рефлексивный `JsonSerializer` встречается только в `tools/` (CLI, LanguageServer, PreviewWorker) — это девелоперские инструменты, не публикуемый рантайм.
8. **Динамическая загрузка сборок — риска НЕТ в рантайме.** `Assembly.Load`/`AssemblyLoadContext`/`Assembly.GetType` — только в `tools/AwAUI.HotReload.Agent`, `AwAUI.PreviewWorker`, `AwAUI.LanguageServer` (dev-инструментарий). Ядро грузит нативные библиотеки через `NativeLibrary` (`src/Rhi/AwAUI.Rhi.Gles/Interop/NativeLibraryLoader.cs`) — это нормально для AOT.
9. **`System.ComponentModel`/`TypeDescriptor` — риска НЕТ.** `using System.ComponentModel` в Mvvm/Controls — это только `INotifyPropertyChanged`/`EditorBrowsable` атрибуты; `TypeDescriptor` (тяжёлая reflection-машинерия) не используется нигде в рантайм-сборках.
10. **Сериализация XML/PO локализации** (`src/Localization/*`) — потоковый `XmlReader` без сериализаторов, ручной парсинг — AOT-безопасно.

## (г) Итоговый список реальной несовместимости с NativeAOT (по важности)

1. **`AwAUI.Mvvm` строковые биндинги — несовместимы фатально и молча.** `PropertyPath`/`Binding.Attach`/`ObservableStateAdapter`/строковые `SortDescription`/`GroupDescription`. Режим отказа: тихий null/false/нет-записи, краша нет. Обход: корневание сборок VM (`TrimmerRootAssembly`/rd.xml) — работает (проверено), но это грубая сохранность всех метаданных; предпочтительно — не использовать строковые пути, а `State<T>`/Computed/прямые вызовы (идиоматический путь AwAUI, подтверждённый нулём предупреждений смоук-теста).
2. **`AwAUI.Controls.DataGrid` строковые колонки и AutoGenerateColumns — несовместимы и молча, причём предупреждения скрыты подавлением.** Автогенерация даёт ноль колонок; явные `Binding="Name"`-колонки дают пустые ячейки. Сам проект честно помечен `IsAotCompatible=false`. Обход: `DataGridTemplateColumn` с делегатами значений (как рекомендуют сами авторы в justification), иначе — корневание типов строк.
3. **Редактирование enum/bool/convert-значений в DataGrid** — `Enum.Parse`/`Convert.ChangeType` (`DataGridBinding.cs:205,293`) частично выживут (это BCL-рефлексия по enum-типу, обычно сохраняемая), но не проверено на редактируемых enum-колонках; под вопросом при полной урезке.
4. **Всё остальное ядро (UI/Controls/Render/Desktop/Headless/Markup/Localization) — совместимо** с нулём предупреждений и рабочим рендером; dev-инструментарий (HotReload/PreviewWorker/CLI) reflection-heavy, но в публикации не входит.

### Рекомендация для потребителя AwAUI под NativeAOT

- Писать UI на `.awaui`-разметке + `State<T>` — это полностью AOT-проверенный путь.
- `AwAUI.Mvvm` использовать только частично: `ObservableObject`, `RelayCommand`, `CollectionView` с `Create<T>(Func<…>)` — безопасны; строковые пути — нет.
- DataGrid — только с явными `DataGridTemplateColumn` или принять корневание сборок с моделями (`<TrimmerRootAssembly>` либо `TrimmerRootDescriptor` по типам строк) как сознательную цену.

## Приложение: воспроизведение

```bash
git clone /path/to/AwAUI awaui-aot-probe && cd awaui-aot-probe
dotnet publish tests/AwAUI.AotSmokeTests -c Release -r linux-x64 -p:NativeAot=true -p:AwAUIDesktopTargetOS=Linux
tests/AwAUI.AotSmokeTests/bin/Release/net10.0/linux-x64/publish/AwAUI.AotSmokeTests
# зонд: tests/AwAUI.AotMvvmProbe (есть только в этой копии)
dotnet publish tests/AwAUI.AotMvvmProbe -c Release -r linux-x64 -p:NativeAot=true          # публикация по умолчанию → 13/14 FAIL
dotnet publish tests/AwAUI.AotMvvmProbe -c Release -r linux-x64 -p:NativeAot=true -p:RootProbe=true  # корневание → ALL-PASS 13/13
tests/AwAUI.AotMvvmProbe/bin/Release/net10.0/linux-x64/publish/AwAUI.AotMvvmProbe
```
