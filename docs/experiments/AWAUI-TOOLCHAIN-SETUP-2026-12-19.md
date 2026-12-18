# AwAUI toolchain setup — 2026-12-19

Дата фактического прогона на машине: `2026-12-18T18:55:50+03:00` (`date -Is`). Имя файла оставлено по исходному заданию.

## Итог

Официальный toolchain AwAUI скачан, проверен по SHA-256, установлен в `/home/ged300/oss-lab/awaui-tools/` и проверен в деле. Ключевой smoke-тест прошёл: standalone `awaui-lsp` + headless `awaui-preview` отрендерил минимальный проект `SmokeRender` в PNG без оконной системы.

Для линий, пишущих код на AwAUI, машиночитаемый файл правил `/home/ged300/oss-lab/awaui-tools/docs-packs/rules.txt` обязателен к подключению в бриф агента. Это официальный anti-hallucination набор AwAUI: он фиксирует допустимые intrinsic elements, casing атрибутов, lifetime-модель, запреты на Avalonia/XAML/DOM API и правила реактивных коллекций.

## Установлено

| Компонент | Версия | Расположение | Статус |
|---|---:|---|---|
| Standalone IDE server | пакет 0.2.9; `serverInfo` LSP сообщает 0.2.0 | `/home/ged300/oss-lab/awaui-tools/ide-server/` | распакован, LSP и preview работают |
| VS Code extension | 0.2.9 | `/home/ged300/oss-lab/awaui-tools/downloads/awaui-vscode-0.2.9.vsix`; распакована копия в `vscode-extension/` | скачан и проверен; установка в редактор не выполнена, потому что `code`, `code-insiders` и `codium` отсутствуют в PATH |
| AwAUI CLI | 0.2.26 | `/home/ged300/.dotnet/tools/awaui` | установлен глобально через `dotnet tool update --global AwAUI.Cli` |
| AwAUI templates | 0.2.26 | шаблоны `dotnet new` | установлены через `dotnet new install AwAUI.Templates` |
| Helper для headless render | локальный | `/home/ged300/oss-lab/awaui-tools/render_awaui_preview.py` | написан и проверен smoke-тестом |
| Smoke project | AwAUI 0.2.26 | `/home/ged300/oss-lab/awaui-tools/smoke/SmokeRender/` | создан из `awaui-app`, собран без ошибок |
| Samples | исходный срез AwAUI `d64737c` | `/home/ged300/oss-lab/awaui-tools/samples/` | скопированы `TodoApp` и `WorkspaceApp` |
| AI/docs packs | снапшот 2026-12-18 | `/home/ged300/oss-lab/awaui-tools/docs-packs/` | скачаны 9 файлов |

## Версии окружения

```text
dotnet --version: 11.0.100
SDKs: 10.0.115, 11.0.100
Microsoft.NETCore.App: 10.0.15, 11.0.0
awaui --version: awaui 0.2.26
```

`dotnet new list` видит шаблоны: `awaui-android-app`, `awaui-browser-app`, `awaui-lib`, `awaui-cross`, `awaui-app`, `awaui-harmony-app`, `awaui-ios-app`, `awaui-mvvm`, `awaui-csharp`, `awaui-shadcn`.

## SHA-256 проверка

Сверено с `https://awaui.com/downloads/ide/v0.2.9/awaui-ide-SHA256SUMS.txt`:

| Файл | SHA-256 | Результат |
|---|---|---|
| `awaui-ide-server-0.2.9.zip` | `7573fecabc90f32efee65e5ae18e2407cfee6150111caa1e67349aa4d52188a0` | совпал |
| `awaui-vscode-0.2.9.vsix` | `b6c39e48665e4fa27da3c0ed5a3673e429d3bcfb44d74bb21f2f2937473c6f81` | совпал |

Полный `sha256sum -c awaui-ide-SHA256SUMS.txt` дополнительно ругается на отсутствующие локально `tar.gz`, Rider и Visual Studio artifacts; они не входили в список загрузки. Оба фактически скачанных файла прошли проверку.

## Smoke-тест headless preview

Выполнено:

```bash
cd /home/ged300/oss-lab/awaui-tools/smoke
dotnet new awaui-app -n SmokeRender
cd SmokeRender
dotnet build -v:minimal
```

Результат сборки: `SmokeRender -> bin/Debug/net10.0/SmokeRender.dll`, 0 предупреждений, 0 ошибок.

PNG получен через standalone IDE server по JSON-RPC/LSP:

```bash
python3 /home/ged300/oss-lab/awaui-tools/render_awaui_preview.py   /home/ged300/oss-lab/awaui-tools/smoke/SmokeRender   /home/ged300/oss-lab/awaui-tools/smoke/SmokeRender/MainPage.awaui   /home/ged300/oss-lab/awaui-tools/smoke/awaui-headless-smoke.png   --width 800 --height 500
```

Результат:

```json
{"output":"/home/ged300/oss-lab/awaui-tools/smoke/awaui-headless-smoke.png","bytes":46672,"width":800,"height":500,"scale":1,"frame":"4d396f399d7c44a485f0c0bd12bc73d5"}
```

Проверка файла:

```text
PNG image data, 800 x 500, 8-bit/color RGBA, non-interlaced
sha256: b482255f83343aeb9f25cb3f3cd33e056307a1df5eb5cf8cacc7bb16ae496978
```

PNG визуально проверен: это не пустой кадр, а отрендеренная стартовая страница шаблона `Welcome to SmokeRender` с карточкой, кнопками и текстовыми блоками.

### Как работает helper

`render_awaui_preview.py` запускает `dotnet /home/ged300/oss-lab/awaui-tools/ide-server/awaui-lsp.dll` и отправляет stdio JSON-RPC/LSP кадры:

1. `initialize` с `rootUri` проекта;
2. `initialized`;
3. `textDocument/didOpen` для `.awaui`;
4. `awaui/preview/open` с `uri`, `sessionId`, `text`;
5. при необходимости `awaui/preview/command` `{cmd:"env", width, height, scale, dark}`;
6. декодирует `result.pngBase64` в PNG.

Важно: сервер может прислать `textDocument/publishDiagnostics` до ответа на request. Клиент обязан сопоставлять ответы по `id`, а не читать первое входящее сообщение.

## CLI checks

Отдельных команд `awaui doctor` и `awaui env` в CLI 0.2.26 нет: обе завершаются как `未知命令` / unknown command. Есть специализированный `awaui mobile doctor`.

Выполненные проверки:

```bash
cd /home/ged300/oss-lab/awaui-tools/smoke/SmokeRender
awaui format .
awaui format --check .
awaui check .
```

Результат: `format --check` exit 0, `check` exit 0.

`awaui mobile doctor` завершился exit 0 и показал:

```text
[OK] dotnet SDK /usr/bin/dotnet
[缺失] workload ios — не найден, нужен dotnet workload install ios
[OK] workload android — установлен
[跳过] Xcode/xcrun/simctl — только для macOS
[OK] JAVA_HOME /home/ged300/jdk-17
[OK] ANDROID_HOME /home/ged300/Android/Sdk
[OK] adb /home/ged300/Android/Sdk/platform-tools/adb
[OK] keytool /home/ged300/jdk-17/bin/keytool
```

Итог doctor: одна мобильная зависимость не готова — iOS workload; на Linux это ожидаемо и не блокирует desktop/headless сценарий.

## Примеры проектов

Со страницы samples отдельных архивов нет; samples живут в официальном репозитории `https://github.com/AwAUI/AwAUI.git`. В `/home/ged300/oss-lab/AwAUI` уже был клон на коммите `d64737c` (`2026-12-16T17:12:10+08:00 perf(core): reduce rendering and layout overhead and fix scaling and flex behavior`).

Скопированы два наиболее близких к читалке/спискам примера:

1. `/home/ged300/oss-lab/awaui-tools/samples/TodoApp/` — списки, `State<T>`, `Computed<T>`, `@key`, разделение `.awaui` / `.awaui.cs` / `.awaui.css`.
2. `/home/ged300/oss-lab/awaui-tools/samples/WorkspaceApp/` — product-style shell, страницы, CRUD/validation, многооконность, desktop/browser host separation.

Скопированные `bin/` и `obj/` из исходного клона удалены из samples переносом в trash, чтобы остались только исходники.

## Документация для ИИ-агентов

Каталог: `/home/ged300/oss-lab/awaui-tools/docs-packs/`

| Файл | Байт | Назначение |
|---|---:|---|
| `rules.txt` | 30499 | обязательные anti-hallucination правила |
| `quickstart.txt` | 324945 | быстрый вход и создание приложений |
| `platforms.txt` | 162238 | desktop, browser, mobile, HarmonyOS, сервисы платформы |
| `visuals.txt` | 207570 | charts, icons, drawing, media, headless primitives, animation |
| `testing.md` | 8164 | testing and headless UI |
| `mobile.md` | 7941 | mobile workflow |
| `input-events.md` | 6504 | input events |
| `rendering.md` | 12015 | rendering pipeline |
| `high-performance-components.md` | 24659 | high-performance component patterns |

SHA-256 снапшота:

```text
716249a6132b2583b6e1b3714e0b3cd269ac766eccda3e2033438884c8981f07  rules.txt
8e4ab181b0ea943c5abadf412ce4718f1f7c9c068153df0e508b746d92dcd9e8  quickstart.txt
987eb62aa59c33d924f953a117563f99412362ccfeba6c6acef437e53e0dcb4e  platforms.txt
2898be170ed622d68eda307618c7237d7da1391656c24862d86ccb2152b1c7f4  visuals.txt
d5bc7fe3370180bbbd48980dd562a120f591a40c51df8b5ceaff8997b6d2093b  testing.md
e275262925046caf988e2d3759472bbd7e6bd5ea923964c7644888ec50f5aebf  mobile.md
ce6a52992d13259a9b2f8eebdd5bcab80d3e519552ef17afbd9bca5609a97ea7  input-events.md
177ab33d70912220080eb59370cf1916bab54eddbd582d7a071d22f859c3a9fb  rendering.md
a022a32bc6d8785b1fe3310fa5ab700b9e250c6e9fe4b20c7aaca48d784e8fb5  high-performance-components.md
```

## Команды для повторного использования

Добавить CLI в PATH текущей shell:

```bash
export PATH="$HOME/.dotnet/tools:$PATH"
```

Создать новый desktop проект:

```bash
dotnet new awaui-app -n MyApp
cd MyApp
dotnet build
```

Отрендерить `.awaui` headless:

```bash
python3 /home/ged300/oss-lab/awaui-tools/render_awaui_preview.py   /path/to/project   /path/to/project/MainPage.awaui   /path/to/output.png   --width 800 --height 500
```

Опции helper: `--scale 2` для HiDPI, `--dark` для dark mode, `--server /path/to/awaui-lsp.dll` для другого среза IDE server.

## Что не завелось / ограничения

- VS Code extension не установлен в редактор: исполняемые `code`, `code-insiders`, `codium` не найдены. Сам `.vsix` скачан, проверен и распакован для инспекции.
- В CLI 0.2.26 нет общего `doctor`; доступен только `awaui mobile doctor`.
- `awaui mobile doctor` сообщает об отсутствующем iOS workload. Это не влияет на desktop/headless.
- Пакет IDE server имеет версию загрузки 0.2.9, но `initialize` возвращает `serverInfo.version = 0.2.0`. Это зафиксировано как несоответствие внутренней строки версии, а не как сбой.
- Шаблон и CLI на NuGet уже новее страницы ecosystem: установлены 0.2.26, тогда как IDE artifacts остаются 0.2.9.

## Мусор, перемещённый в trash

Билд-артефакты, случайно скопированные вместе с samples, перенесены без удаления в `/home/ged300/StudyBible/.empryo/tmp/trash/`:

```text
awaui-sample-build-artifact-20261218185623-1  <- samples/TodoApp/bin
awaui-sample-build-artifact-20261218185623-2  <- samples/TodoApp/obj
awaui-sample-build-artifact-20261218185623-3  <- samples/WorkspaceApp/WorkspaceApp.Browser/bin
awaui-sample-build-artifact-20261218185623-4  <- samples/WorkspaceApp/WorkspaceApp.Browser/obj
awaui-sample-build-artifact-20261218185623-5  <- samples/WorkspaceApp/WorkspaceApp.Desktop/bin
awaui-sample-build-artifact-20261218185623-6  <- samples/WorkspaceApp/WorkspaceApp.Desktop/obj
awaui-sample-build-artifact-20261218185623-7  <- samples/WorkspaceApp/WorkspaceApp.NetWasm/bin
awaui-sample-build-artifact-20261218185623-8  <- samples/WorkspaceApp/WorkspaceApp.NetWasm/obj
awaui-sample-build-artifact-20261218185623-9  <- samples/WorkspaceApp/WorkspaceApp/bin
awaui-sample-build-artifact-20261218185623-10 <- samples/WorkspaceApp/WorkspaceApp/obj
```
