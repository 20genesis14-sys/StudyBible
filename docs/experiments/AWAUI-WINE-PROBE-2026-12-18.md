# AwAUI Windows/Wine smoke probe — 2026-12-18

Короткий дымовой зонд Этапа 0 .NET-миграции: собрать стоковый Windows-бинарник AwAUI на Linux и проверить, живёт ли он под Wine на этой машине. Это не доказательство поведения на настоящей Windows.

## Вердикт

**Дым зелёный, с инфраструктурными оговорками.** Self-contained win-x64 билд AwAUI Control Catalog запускается под Wine 11.23 x86_64, создаёт окно `AwAUI · Control Catalog (Fluent)` и рисует UI с читаемым текстом в обоих режимах: software (`--software`) и default/D3D11. Проверено в Xvfb; окно жило минимум 9 секунд до принудительного завершения пробы.

## Скриншоты и артефакты

- Основной скриншот default/D3D11: `docs/experiments/wine-probe-2026-12-18/awaui-gpu.png`
- Software-режим: `docs/experiments/wine-probe-2026-12-18/awaui-software-text.png`
- Первый software-запуск без шрифтов в префиксе, контролы есть, текста нет: `docs/experiments/wine-probe-2026-12-18/awaui-software.png`
- Публикация: `.empryo/tmp/wine-probe/publish-sc/` — 93 МиБ, 250 файлов, `ControlCatalog.Desktop.exe` PE32+ x86-64
- Логи: `.empryo/tmp/wine-probe/*.log`

## Что именно собрано

Использовалось стоковое демо `samples/ControlCatalog/ControlCatalog.Desktop` из `.empryo/tmp/awaui-lab/AwAUI`, не прототип интерлинеара: оно дешевле и всё равно проходит полный путь Win32 window + AwAUI UI/Text/Render.

Команда рабочей сборки:

```sh
dotnet publish samples/ControlCatalog/ControlCatalog.Desktop/ControlCatalog.Desktop.csproj \
  -c Release -r win-x64 -f net11.0 \
  -p:AwAUIDesktopTargetOS=Windows -p:SelfContained=true -p:PublishAot=false \
  -o .empryo/tmp/wine-probe/publish-sc
```

Среда: .NET SDK `10.0.115` и `11.0.100`; цель собрана как `net11.0/win-x64`, Wine `wine-11.23 (Staging)`.

## NativeAOT win-x64 на Linux-хосте

**Не работает штатно.** Попытка `dotnet publish ... -r win-x64 -p:NativeAot=true` дошла до компоновки ILCompiler и упала точной ошибкой:

```text
error : Cross-OS native compilation is not supported.
```

Вывод для сборочной стратегии: Windows NativeAOT-артефакты нельзя производить на этом Linux-хосте напрямую. Нужен Windows build agent/CI runner, либо для Linux-only разработки использовать self-contained/CoreCLR win-x64 зонды, а NativeAOT проверять отдельно на Windows.

## Что потребовалось для запуска под Wine

1. В системе изначально был только 32-битный `wine32`; x64 `.exe` завершался `Ошибка в формате EXE`. Установлен штатный пакет `wine-core.x86_64` через `sudo dnf install -y wine-core.x86_64`.
2. Для неинтерактивного capture установлен `xorg-x11-server-Xvfb`; съёмка сделана через `Xvfb :NN` + ImageMagick `import -window root`.
3. Первый запуск .NET упирался в Wine ICU: `module not found for forward 'icu.u_charsToUChars' ... Cannot get symbol u_charsToUChars from libicuuc`, `Error: 127`. Для зонда выставлено `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1`.
4. Свежий Wine-prefix имел пустой `C:\Windows\Fonts`; первый запуск рисовал контролы, но вообще без текста. В префикс скопированы Noto Sans Regular/Bold как `segoeui.ttf`/`segoeuib.ttf` и зарегистрированы в `HKLM\Software\Microsoft\Windows NT\CurrentVersion\Fonts` как `Segoe UI`. Это подмена только внутри одноразового префикса пробы, не изменение AwAUI/StudyBible.
5. После этого UI стал полностью читаемым. В default-режиме Wine использовал D3D11 поверх `llvmpipe`; в логе есть `fixme:d3d:wined3d_swapchain_init Unimplemented swap effect 0x2`, но кадр на экране корректный.

## Наблюдаемое поведение

- `xdotool` видит окно: title `AwAUI · Control Catalog (Fluent)`, geometry `1180x780`, position `50,73`.
- Лог содержит ожидаемые Wine-заглушки: DPI context, DwmSetWindowAttribute/DwmGetColorizationColor, ETW, manipulation/viewport, `call_user_apc_dispatcher flags 0x3`.
- Критичных исключений .NET после обхода ICU нет; процесс оставался жив через 9 секунд в обоих режимах.
- Текст на скриншоте читаемый: меню, заголовки, кнопки, чекбоксы и radio buttons видны нормально.

## Что это доказывает

- Код AwAUI Win32-пути в принципе не мёртв: окно создаётся, framebuffer/D3D-путь выводит кадр, UI и собственный текстовый рендер доходят до пикселей.
- win-x64 self-contained/CoreCLR сборка AwAUI может использоваться как дешёвый smoke-артефакт на Linux+Wine.
- NativeAOT-кросс-компиляция Windows-цели с Linux исключена из сборочной стратегии без Windows-раннера.

## Что это НЕ доказывает

- Не доказывает корректность на настоящей Windows: Wine отличается в ICU, DWM, DPI, COM/UIA, DXGI и драйверах.
- Не доказывает производительность: D3D11 здесь шёл через `llvmpipe`, а Xvfb не является нормальной оконной средой.
- Не доказывает работу прототипа интерлинеара StudyBible: зонд использовал стоковый Control Catalog.
- Не доказывает globalization-correct behaviour: зонд запускался с `DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1` из-за пробела Wine ICU.
- Не доказывает NativeAOT runtime-поведение: NativeAOT win-x64 на Linux даже не собрался.

Итог: **гейт можно считать условно зелёным для вопроса «в принципе живо/мертво»**, но Windows NativeAOT и реальное поведение на Windows остаются отдельными обязательными проверками.
