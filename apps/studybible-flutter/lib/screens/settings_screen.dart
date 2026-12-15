import 'dart:async' show unawaited;

import 'package:flutter/foundation.dart'
    show TargetPlatform, defaultTargetPlatform, kIsWeb;
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_tts/flutter_tts.dart';

import '../data.dart';
import '../error_log.dart';
import '../l10n.dart';
import '../native_bridge_stub.dart'
    if (dart.library.js_interop) '../native_bridge_web.dart'
    if (dart.library.io) '../native_bridge_io.dart';
import '../routes.dart';
import '../state.dart';
import '../theme.dart';
import 'interlinear_study_screen.dart';
import 'licenses_screen.dart';

/// Edit the native module disk-cache budget (MB, 100–2000).
Future<void> editModuleCacheBudget(BuildContext context) async {
  final form = GlobalKey<FormState>();
  var value = settings.moduleCacheMb.toString();
  final mb = await showDialog<int>(
    context: context,
    builder: (context) => AlertDialog(
      title: Text(tr('Размер кэша модулей', 'Module cache size')),
      content: Form(
        key: form,
        child: TextFormField(
          key: const ValueKey('module-cache-input'),
          initialValue: value,
          autofocus: true,
          keyboardType: TextInputType.number,
          inputFormatters: [FilteringTextInputFormatter.digitsOnly],
          decoration: InputDecoration(
            labelText: tr('МБ (100–2000)', 'MB (100–2000)'),
            helperText: tr('По умолчанию: 400 МБ', 'Default: 400 MB'),
          ),
          onChanged: (v) => value = v,
          validator: (v) {
            final n = int.tryParse(v ?? '');
            return n == null ||
                    n < Settings.minModuleCacheMb ||
                    n > Settings.maxModuleCacheMb
                ? tr('Введите число от 100 до 2000', 'Enter 100 to 2000')
                : null;
          },
        ),
      ),
      actions: [
        TextButton(
          onPressed: () => Navigator.of(context).pop(),
          child: Text(tr('Отмена', 'Cancel')),
        ),
        TextButton(
          onPressed: () {
            if (form.currentState!.validate()) {
              Navigator.of(context).pop(int.parse(value));
            }
          },
          child: Text(tr('Сохранить', 'Save')),
        ),
      ],
    ),
  );
  if (mb != null) await settings.setModuleCacheMb(mb);
}

/// Настройки прототипа: темы, шрифт, вёрстка, колонка, выбор стиха.
class SettingsScreen extends StatelessWidget {
  const SettingsScreen({super.key});

  @override
  Widget build(BuildContext context) {
    final wide = MediaQuery.of(context).size.width >= 700;
    return ListenableBuilder(
      listenable: settings,
      builder: (context, _) {
        final p = context.palette;
        // Scaffold + AppBar нужны, когда экран открыт поверх
        // (push с Главной): без них фон чёрный и «назад» нечем.
        return CallbackShortcuts(
          bindings: {
            const SingleActivator(LogicalKeyboardKey.escape): () =>
                Navigator.of(context).maybePop(),
          },
          child: Focus(
            autofocus: true,
            child: Scaffold(
              backgroundColor: p.background,
              appBar: AppBar(
                backgroundColor: p.background,
                title: Text(
                  tr('Настройки', 'Settings'),
                  style: TextStyle(color: p.ink),
                ),
                iconTheme: IconThemeData(color: p.ink),
              ),
              body: Center(
                child: ConstrainedBox(
                  constraints: BoxConstraints(
                    maxWidth: wide ? 760 : double.infinity,
                  ),
                  child: ListView(
                    padding: EdgeInsets.all(wide ? 32 : 16),
                    children: [
                      _section(p, tr('Оформление', 'Appearance')),
                      _themePicker(p),
                      // Оттенок бумаги относится только к светлой теме;
                      // тёмные (в т.ч. ночные) его не показывают.
                      if (settings.effectiveTheme == AppTheme.light)
                        _paperToneRow(p),
                      _autoNightRow(context, p),
                      const SizedBox(height: 8),
                      Row(
                        children: [
                          Expanded(
                            child: _futureTheme(p, tr('Сепия', 'Sepia')),
                          ),
                          const SizedBox(width: 12),
                          Expanded(
                            child: _futureTheme(
                              p,
                              tr('Тёплые тона', 'Warm tones'),
                            ),
                          ),
                        ],
                      ),
                      _section(p, tr('Язык', 'Language')),
                      _card(
                        p,
                        _row(
                          p,
                          tr('Язык интерфейса', 'Interface language'),
                          SegmentedButton<String>(
                            segments: const [
                              ButtonSegment(
                                value: 'ru',
                                label: Text('Русский'),
                              ),
                              ButtonSegment(
                                value: 'en',
                                label: Text('English'),
                              ),
                            ],
                            selected: {settings.lang},
                            onSelectionChanged: (s) =>
                                settings.update(() => settings.lang = s.first),
                          ),
                        ),
                      ),
                      _section(p, tr('Шрифт', 'Typeface')),
                      Card(
                        color: p.card,
                        shape: RoundedRectangleBorder(
                          borderRadius: BorderRadius.circular(8),
                          side: BorderSide(color: p.edge),
                        ),
                        child: Padding(
                          padding: const EdgeInsets.all(16),
                          child: Column(
                            crossAxisAlignment: CrossAxisAlignment.start,
                            children: [
                              _labeled(
                                p,
                                tr('Шрифт текста', 'Reading font'),
                                DropdownMenu<ReadingFont>(
                                  initialSelection: settings.readingFont,
                                  // Никакого expandedInsets: _labeled
                                  // кладёт контрол в горизонтальный
                                  // scroll — растянутый DropdownMenu
                                  // получил бы бесконечную ширину и
                                  // уронил бы layout всего экрана.
                                  onSelected: (f) async {
                                    if (f != null &&
                                        await ensureReadingFontLoaded(f)) {
                                      settings.update(
                                        () => settings.readingFont = f,
                                      );
                                    }
                                  },
                                  dropdownMenuEntries: [
                                    for (final f in ReadingFont.values.where(
                                      (f) => !kRemovedReadingFonts.contains(f),
                                    ))
                                      DropdownMenuEntry(
                                        value: f,
                                        label: f == ReadingFont.system
                                            ? tr('Системный', 'System')
                                            : readingFontLabel(f),
                                        style: TextButton.styleFrom(
                                          textStyle: TextStyle(
                                            fontFamily: readingFontFamily(f),
                                            fontSize: 15,
                                          ),
                                        ),
                                      ),
                                  ],
                                ),
                              ),
                              const SizedBox(height: 12),
                              Row(
                                children: [
                                  Text(
                                    tr('Размер шрифта', 'Font size'),
                                    style: TextStyle(color: p.ink),
                                  ),
                                  const Spacer(),
                                  Text(
                                    'x${settings.fontScale.toStringAsFixed(2)}',
                                    style: TextStyle(
                                      color: p.muted,
                                      fontSize: 13,
                                    ),
                                  ),
                                ],
                              ),
                              Slider(
                                value: settings.fontScale,
                                min: 0.8,
                                max: 1.6,
                                divisions: 8,
                                onChanged: (v) => settings.update(
                                  () => settings.fontScale = v,
                                ),
                              ),
                              _labeled(
                                p,
                                tr('Насыщенность', 'Font weight'),
                                SegmentedButton<int>(
                                  showSelectedIcon: false,
                                  style: SegmentedButton.styleFrom(
                                    visualDensity: VisualDensity.compact,
                                    padding: const EdgeInsets.symmetric(
                                      horizontal: 2,
                                    ),
                                    textStyle: const TextStyle(fontSize: 12),
                                  ),
                                  segments: [
                                    ButtonSegment(
                                      value: 0,
                                      label: Text(tr('Обычный', 'Regular')),
                                    ),
                                    ButtonSegment(
                                      value: 1,
                                      label: Text(tr('Средний', 'Medium')),
                                    ),
                                    ButtonSegment(
                                      value: 2,
                                      label: Text(tr('Полужирный', 'Semibold')),
                                    ),
                                    ButtonSegment(
                                      value: 3,
                                      label: Text(tr('Жирный', 'Bold')),
                                    ),
                                  ],
                                  selected: {settings.fontWeightStep},
                                  onSelectionChanged: (s) => settings.update(
                                    () => settings.fontWeightStep = s.first,
                                  ),
                                ),
                              ),
                              _labeled(
                                p,
                                tr('Размер сносок', 'Footnote size'),
                                Text(
                                  'x${settings.footScale.toStringAsFixed(2)}',
                                  style: TextStyle(
                                    color: p.muted,
                                    fontSize: 13,
                                  ),
                                ),
                              ),
                              Slider(
                                value: settings.footScale,
                                min: 0.8,
                                max: 1.6,
                                divisions: 8,
                                onChanged: (v) => settings.update(
                                  () => settings.footScale = v,
                                ),
                              ),
                              _labeled(
                                p,
                                tr(
                                  'Размер параллельных мест',
                                  'Cross-ref size',
                                ),
                                Text(
                                  'x${settings.xrefScale.toStringAsFixed(2)}',
                                  style: TextStyle(
                                    color: p.muted,
                                    fontSize: 13,
                                  ),
                                ),
                              ),
                              Slider(
                                value: settings.xrefScale,
                                min: 0.8,
                                max: 1.6,
                                divisions: 8,
                                onChanged: (v) => settings.update(
                                  () => settings.xrefScale = v,
                                ),
                              ),
                              Text(
                                tr(
                                  'Блаженны нищие духом, ибо их есть Царство Небесное.',
                                  'Blessed are the poor in spirit, for theirs is the kingdom of heaven.',
                                ),
                                style: TextStyle(
                                  fontFamily: readingFontFamily(
                                    settings.readingFont,
                                  ),
                                  fontSize: 17 * settings.fontScale,
                                  fontWeight: settings.readingWeight,
                                  color: p.ink,
                                  height: 1.55,
                                ),
                              ),
                            ],
                          ),
                        ),
                      ),
                      _section(p, tr('Чтение', 'Reading')),
                      _card(
                        p,
                        Column(
                          children: [
                            _row(
                              p,
                              tr('Вёрстка текста', 'Text layout'),
                              SegmentedButton<LayoutMode>(
                                segments: [
                                  ButtonSegment(
                                    value: LayoutMode.paragraphs,
                                    label: Text(tr('Абзацы', 'Paragraphs')),
                                  ),
                                  ButtonSegment(
                                    value: LayoutMode.versePerLine,
                                    label: Text(tr('По стихам', 'By verse')),
                                  ),
                                  ButtonSegment(
                                    value: LayoutMode.book,
                                    label: Text(tr('Книга', 'Book')),
                                  ),
                                ],
                                selected: {settings.layoutMode},
                                onSelectionChanged: (s) => settings.update(
                                  () => settings.layoutMode = s.first,
                                ),
                              ),
                            ),
                            _row(
                              p,
                              tr(
                                'Ширина колонки (десктоп)',
                                'Column width (desktop)',
                              ),
                              SegmentedButton<ColumnWidth>(
                                segments: [
                                  ButtonSegment(
                                    value: ColumnWidth.reading,
                                    label: Text(tr('Чтение', 'Reading')),
                                  ),
                                  ButtonSegment(
                                    value: ColumnWidth.full,
                                    label: Text(tr('Вся ширина', 'Full width')),
                                  ),
                                ],
                                selected: {settings.columnWidth},
                                onSelectionChanged: (s) => settings.update(
                                  () => settings.columnWidth = s.first,
                                ),
                              ),
                            ),
                            _switchRow(
                              context,
                              p,
                              tr(
                                'Полные имена книг в сетке',
                                'Full book names in grid',
                              ),
                              value: settings.bookFullNames,
                              onChanged: (v) => settings.update(
                                () => settings.bookFullNames = v,
                              ),
                            ),
                            _row(
                              p,
                              tr('Названия книг', 'Book naming'),
                              SegmentedButton<String>(
                                segments: [
                                  ButtonSegment(
                                    value: 'synodal',
                                    label: Text(tr('Синодальные', 'Synodal')),
                                  ),
                                  ButtonSegment(
                                    value: 'modern',
                                    label: Text(tr('Современные', 'Modern')),
                                  ),
                                ],
                                selected: {settings.bookNames},
                                onSelectionChanged: (s) => settings.update(
                                  () => settings.bookNames = s.first,
                                ),
                              ),
                            ),
                            _switchRow(
                              context,
                              p,
                              tr(
                                'Выбор стиха при выборе главы',
                                'Verse picker after choosing chapter',
                              ),
                              value: settings.versePickerEnabled,
                              onChanged: (v) => settings.update(
                                () => settings.versePickerEnabled = v,
                              ),
                            ),
                          ],
                        ),
                      ),
                      _section(
                        p,
                        tr('Основной перевод', 'Default translation'),
                      ),
                      _card(
                        p,
                        // Открывается по умолчанию при запуске приложения
                        // и в новых переходах без явного moduleId.
                        ListenableBuilder(
                          listenable: settings,
                          builder: (context, _) => Column(
                            children: [
                              for (final e in installedModules.entries)
                                ListTile(
                                  dense: true,
                                  leading: const Icon(
                                    Icons.menu_book_outlined,
                                    size: 18,
                                  ),
                                  title: Text(e.value),
                                  trailing: e.key == settings.defaultModule
                                      ? Icon(
                                          Icons.check,
                                          color: p.accent,
                                          size: 18,
                                        )
                                      : null,
                                  onTap: () => settings.update(
                                    () => settings.defaultModule = e.key,
                                  ),
                                ),
                            ],
                          ),
                        ),
                      ),
                      // ADR 0023: общий слой параллельных подмешивается
                      // модулям без собственных ссылок; отключаемо.
                      _card(
                        p,
                        ListenableBuilder(
                          listenable: settings,
                          builder: (context, _) => SwitchListTile(
                            dense: true,
                            title: Text(
                              tr(
                                'Общие параллельные места',
                                'Shared cross-references',
                              ),
                            ),
                            subtitle: Text(
                              tr(
                                'Для переводов без своих ссылок',
                                'For translations without their own',
                              ),
                            ),
                            value: settings.externalXrefs,
                            onChanged: (v) => settings.update(() {
                              settings.externalXrefs = v;
                              unawaited(bridgeSetXrefLayer(v));
                            }),
                          ),
                        ),
                      ),
                      _section(
                        p,
                        tr(
                          'Перевод параллельных мест',
                          'Cross-reference translation',
                        ),
                      ),
                      _card(
                        p,
                        // Тексты стихов в карточках сносок/«°» — из этого
                        // перевода; по умолчанию — из основного.
                        ListenableBuilder(
                          listenable: settings,
                          builder: (context, _) => Column(
                            children: [
                              ListTile(
                                dense: true,
                                leading: const Icon(
                                  Icons.star_outline,
                                  size: 18,
                                ),
                                title: Text(
                                  tr(
                                    'Как открытый перевод',
                                    'Same as open translation',
                                  ),
                                ),
                                trailing: settings.xrefModule.isEmpty
                                    ? Icon(
                                        Icons.check,
                                        color: p.accent,
                                        size: 18,
                                      )
                                    : null,
                                onTap: () => settings.update(
                                  () => settings.xrefModule = '',
                                ),
                              ),
                              for (final e in installedModules.entries)
                                ListTile(
                                  dense: true,
                                  leading: const Icon(
                                    Icons.menu_book_outlined,
                                    size: 18,
                                  ),
                                  title: Text(e.value),
                                  trailing: e.key == settings.xrefModule
                                      ? Icon(
                                          Icons.check,
                                          color: p.accent,
                                          size: 18,
                                        )
                                      : null,
                                  onTap: () => settings.update(
                                    () => settings.xrefModule = e.key,
                                  ),
                                ),
                            ],
                          ),
                        ),
                      ),
                      _section(
                        p,
                        tr('Переводы для сравнения', 'Compare translations'),
                      ),
                      _card(
                        p,
                        // Экран «стих во всех переводах» (тап по стиху →
                        // «Сравнить») показывает только отмеченные модули;
                        // все отмечены == все установленные.
                        ListenableBuilder(
                          listenable: settings,
                          builder: (context, _) {
                            // Порядок показа «стих во всех переводах» —
                            // порядок списка; выбранные сверху, стрелки
                            // переставляют. Пустая настройка == все модули.
                            final sel = settings.compareModules.isEmpty
                                ? installedModules.keys.toList()
                                : settings.compareModules
                                      .split(',')
                                      .where(installedModules.containsKey)
                                      .toList();
                            void save(List<String> next) => settings.update(
                              () => settings.compareModules =
                                  next.length == installedModules.length
                                  ? ''
                                  : next.join(','),
                            );
                            return Column(
                              children: [
                                for (var i = 0; i < sel.length; i++)
                                  CheckboxListTile(
                                    dense: true,
                                    value: true,
                                    title: Text(
                                      installedModules[sel[i]] ?? sel[i],
                                    ),
                                    activeColor: p.accent,
                                    secondary: Row(
                                      mainAxisSize: MainAxisSize.min,
                                      children: [
                                        IconButton(
                                          icon: const Icon(
                                            Icons.arrow_upward,
                                            size: 16,
                                          ),
                                          visualDensity: VisualDensity.compact,
                                          onPressed: i > 0
                                              ? () {
                                                  sel.insert(
                                                    i - 1,
                                                    sel.removeAt(i),
                                                  );
                                                  save(sel);
                                                }
                                              : null,
                                        ),
                                        IconButton(
                                          icon: const Icon(
                                            Icons.arrow_downward,
                                            size: 16,
                                          ),
                                          visualDensity: VisualDensity.compact,
                                          onPressed: i < sel.length - 1
                                              ? () {
                                                  sel.insert(
                                                    i + 1,
                                                    sel.removeAt(i),
                                                  );
                                                  save(sel);
                                                }
                                              : null,
                                        ),
                                      ],
                                    ),
                                    onChanged: (on) {
                                      if (on != true) {
                                        sel.removeAt(i);
                                        save(sel);
                                      }
                                    },
                                  ),
                                for (final e in installedModules.entries)
                                  if (!sel.contains(e.key))
                                    CheckboxListTile(
                                      dense: true,
                                      value: false,
                                      title: Text(e.value),
                                      activeColor: p.accent,
                                      onChanged: (on) {
                                        if (on ?? false) {
                                          sel.add(e.key);
                                          save(sel);
                                        }
                                      },
                                    ),
                              ],
                            );
                          },
                        ),
                      ),
                      _section(p, tr('Чтение вслух', 'Read aloud')),
                      _card(
                        p,
                        Column(
                          children: [
                            _row(
                              p,
                              tr('Движок', 'Engine'),
                              SegmentedButton<String>(
                                segments: [
                                  ButtonSegment(
                                    value: 'auto',
                                    label: Text(tr('Авто', 'Auto')),
                                  ),
                                  ButtonSegment(
                                    value: 'system',
                                    label: Text(tr('Системный', 'System')),
                                  ),
                                ],
                                // sherpa_onnx вырезан до послерелизной доработки:
                                // сохранённое 'neural' показываем как 'auto'.
                                selected: {
                                  settings.voiceEngine == 'neural'
                                      ? 'auto'
                                      : settings.voiceEngine,
                                },
                                onSelectionChanged: (s) => settings.update(
                                  () => settings.voiceEngine = s.first,
                                ),
                              ),
                            ),
                            _row(
                              p,
                              tr('Скорость', 'Speed'),
                              Row(
                                mainAxisSize: MainAxisSize.min,
                                children: [
                                  Text(
                                    'x${settings.voiceRate.toStringAsFixed(2)}',
                                    style: TextStyle(
                                      color: p.muted,
                                      fontSize: 13,
                                    ),
                                  ),
                                  SizedBox(
                                    width: 180,
                                    child: Slider(
                                      value: settings.voiceRate,
                                      min: 0.6,
                                      max: 1.6,
                                      divisions: 10,
                                      onChanged: (v) => settings.update(
                                        () => settings.voiceRate = v,
                                      ),
                                    ),
                                  ),
                                ],
                              ),
                            ),
                            _switchRow(
                              context,
                              p,
                              tr('Подсветка слов', 'Word highlight'),
                              value: settings.voiceWords,
                              onChanged: (v) => settings.update(
                                () => settings.voiceWords = v,
                              ),
                            ),
                            if (!kIsWeb) const _VoicesCard(),
                          ],
                        ),
                      ),
                      if (!kIsWeb) ...[
                        _section(p, tr('Хранилище', 'Storage')),
                        _card(
                          p,
                          ListTile(
                            key: const ValueKey('module-cache-setting'),
                            title: Text(tr('Кэш модулей', 'Module cache')),
                            subtitle: Text(
                              tr(
                                'Распакованные копии, 1 МБ = 1 048 576 байт. '
                                    'Открытые модули могут превышать лимит. '
                                    'Установленные модули и заметки не удаляются.',
                                'Unpacked copies, 1 MB = 1,048,576 bytes. '
                                    'Open modules may exceed the limit. '
                                    'Installed modules and notes are not deleted.',
                              ),
                            ),
                            trailing: Text(
                              tr(
                                '${settings.moduleCacheMb} МБ',
                                '${settings.moduleCacheMb} MB',
                              ),
                            ),
                            onTap: () => editModuleCacheBudget(context),
                          ),
                        ),
                      ],
                      _section(p, tr('Прогресс', 'Progress')),
                      _card(
                        p,
                        ListenableBuilder(
                          listenable: progress,
                          builder: (context, _) => ListTile(
                            title: Text(
                              tr(
                                'Прочитано глав: ${progress.read.length}',
                                'Chapters read: ${progress.read.length}',
                              ),
                            ),
                            trailing: TextButton(
                              onPressed: progress.read.isEmpty
                                  ? null
                                  : progress.reset,
                              child: Text(tr('Сбросить', 'Reset')),
                            ),
                          ),
                        ),
                      ),
                      _section(p, tr('Диагностика', 'Diagnostics')),
                      _card(
                        p,
                        Column(
                          children: [
                            // Журнал ошибок (BUGS 18.10.2026, «молчаливые
                            // ошибки»): счётчик записей, тап — список
                            // с копированием и очисткой.
                            ListenableBuilder(
                              listenable: errorLog,
                              builder: (context, _) => ListTile(
                                dense: true,
                                leading: Icon(
                                  errorLog.count == 0
                                      ? Icons.check_circle_outline
                                      : Icons.bug_report_outlined,
                                  size: 18,
                                ),
                                title: Text(
                                  errorLog.count == 0
                                      ? tr('Ошибок нет', 'No errors')
                                      : tr(
                                          'Ошибок: ${errorLog.count}',
                                          'Errors: ${errorLog.count}',
                                        ),
                                ),
                                trailing: errorLog.count == 0
                                    ? null
                                    : Icon(Icons.chevron_right, color: p.muted),
                                onTap: errorLog.count == 0
                                    ? null
                                    : () => _showDiagnostics(context),
                              ),
                            ),
                            const Divider(height: 1),
                            ListTile(
                              dense: true,
                              leading: const Icon(
                                Icons.view_week_outlined,
                                size: 18,
                              ),
                              title: Text(
                                tr(
                                  'Подстрочник (studybible-text)',
                                  'Interlinear (studybible-text)',
                                ),
                              ),
                              subtitle: Text(
                                tr(
                                  'Эксперимент ADR 0021 · токенное выделение',
                                  'ADR 0021 experiment · token selection',
                                ),
                                style: TextStyle(fontSize: 12, color: p.muted),
                              ),
                              trailing: Icon(
                                Icons.chevron_right,
                                color: p.muted,
                              ),
                              onTap: () => pushFast(
                                context,
                                const InterlinearStudyScreen(),
                              ),
                            ),
                          ],
                        ),
                      ),
                      _section(p, tr('О приложении', 'About')),
                      _card(
                        p,
                        ListTile(
                          title: Text(tr('Лицензии', 'Licenses')),
                          trailing: Icon(Icons.chevron_right, color: p.muted),
                          onTap: () =>
                              pushFast(context, const LicensesScreen()),
                        ),
                      ),
                      const SizedBox(height: 24),
                      Center(
                        child: Text(
                          tr(
                            'Учебная Библия · прототип UI · ядро Rust',
                            'Study Bible · UI prototype · Rust core',
                          ),
                          style: TextStyle(fontSize: 12, color: p.muted),
                        ),
                      ),
                    ],
                  ),
                ),
              ),
            ),
          ),
        );
      },
    );
  }

  Widget _section(Palette p, String title) => Padding(
    padding: const EdgeInsets.fromLTRB(4, 20, 0, 8),
    child: Text(
      title.toUpperCase(),
      style: TextStyle(
        fontSize: 12,
        fontWeight: FontWeight.w600,
        color: p.muted,
        letterSpacing: 0.8,
      ),
    ),
  );

  Widget _card(Palette p, Widget child) => Card(
    color: p.card,
    margin: EdgeInsets.zero,
    shape: RoundedRectangleBorder(
      borderRadius: BorderRadius.circular(8),
      side: BorderSide(color: p.edge),
    ),
    child: child,
  );

  Widget _row(Palette p, String label, Widget control) => Padding(
    padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 10),
    child: _labeled(p, label, control, padding: EdgeInsets.zero),
  );

  /// Подпись слева + свитч справа в одну строку: текст не влезает —
  /// ужимается шрифтом поменьше и переносится на вторую строку
  /// внутри той же строки, свитч остаётся у правого края.
  Widget _switchRow(
    BuildContext context,
    Palette p,
    String label, {
    required bool value,
    required ValueChanged<bool> onChanged,
  }) {
    return Padding(
      padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 4),
      child: Row(
        children: [
          Expanded(
            child: LayoutBuilder(
              builder: (_, c) {
                final fits14 =
                    (TextPainter(
                      text: TextSpan(
                        text: label,
                        style: TextStyle(fontSize: 14, color: p.ink),
                      ),
                      maxLines: 1,
                      textDirection: Directionality.of(context),
                    )..layout(maxWidth: c.maxWidth)).didExceedMaxLines ==
                    false;
                return Text(
                  label,
                  maxLines: 2,
                  style: TextStyle(
                    fontSize: fits14 ? 14 : 12.5,
                    color: p.ink,
                    height: 1.2,
                  ),
                );
              },
            ),
          ),
          Switch(value: value, onChanged: onChanged),
        ],
      ),
    );
  }

  /// Подпись + контрол: на узких экранах контрол уходит под подпись
  /// и умещается в горизонтальную прокрутку вместо переполнения.
  Widget _labeled(
    Palette p,
    String label,
    Widget control, {
    EdgeInsets? padding,
  }) {
    final inner = LayoutBuilder(
      builder: (_, c) {
        final narrow = c.maxWidth < 480;
        final ctrl = SingleChildScrollView(
          scrollDirection: Axis.horizontal,
          child: control,
        );
        if (narrow) {
          return Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text(label, style: TextStyle(fontSize: 14, color: p.ink)),
              const SizedBox(height: 8),
              ctrl,
            ],
          );
        }
        return Row(
          children: [
            Expanded(
              child: Text(label, style: TextStyle(fontSize: 14, color: p.ink)),
            ),
            const SizedBox(width: 8),
            Flexible(child: ctrl),
          ],
        );
      },
    );
    return padding != null ? Padding(padding: padding, child: inner) : inner;
  }

  /// Авто-ночной режим по времени: переключатель, интервал ночи
  /// и тёмная тема для ночи (дневная — обычный выбор выше).
  Widget _autoNightRow(BuildContext context, Palette p) {
    String fmt(int m) =>
        '${(m ~/ 60).toString().padLeft(2, '0')}:${(m % 60).toString().padLeft(2, '0')}';
    Future<void> pickTime(bool start) async {
      final cur = start ? settings.nightStart : settings.nightEnd;
      final t = await showTimePicker(
        context: context,
        initialTime: TimeOfDay(hour: cur ~/ 60, minute: cur % 60),
      );
      if (t == null) return;
      settings.update(() {
        if (start) {
          settings.nightStart = t.hour * 60 + t.minute;
        } else {
          settings.nightEnd = t.hour * 60 + t.minute;
        }
      });
    }

    return Column(
      children: [
        SwitchListTile(
          dense: true,
          contentPadding: EdgeInsets.zero,
          title: Text(
            tr('Ночная тема по времени', 'Night theme by time'),
            style: TextStyle(fontSize: 14, color: p.ink),
          ),
          subtitle: Text(
            '${fmt(settings.nightStart)} – ${fmt(settings.nightEnd)}',
            style: TextStyle(fontSize: 12, color: p.muted),
          ),
          value: settings.autoNight,
          onChanged: (v) => settings.update(() => settings.autoNight = v),
        ),
        if (settings.autoNight)
          Row(
            children: [
              TextButton(
                onPressed: () => pickTime(true),
                child: Text(fmt(settings.nightStart)),
              ),
              Text('—', style: TextStyle(color: p.muted)),
              TextButton(
                onPressed: () => pickTime(false),
                child: Text(fmt(settings.nightEnd)),
              ),
              const Spacer(),
              SegmentedButton<AppTheme>(
                showSelectedIcon: false,
                style: const ButtonStyle(visualDensity: VisualDensity.compact),
                segments: [
                  ButtonSegment(
                    value: AppTheme.dark,
                    label: Text(tr('Тёмная', 'Dark')),
                  ),
                  const ButtonSegment(
                    value: AppTheme.amoled,
                    label: Text('AMOLED'),
                  ),
                ],
                selected: {settings.nightTheme},
                onSelectionChanged: (s) =>
                    settings.update(() => settings.nightTheme = s.first),
              ),
            ],
          ),
      ],
    );
  }

  /// Оттенок бумаги светлой темы (DECISIONS 18.10.2026): три градации
  /// фона/плитки/рамки; тушь и киноварь у всех общие. Показывается
  /// только при действующей светлой теме (условие в build).
  Widget _paperToneRow(Palette p) {
    String label(int t) => switch (t) {
      0 => tr('Классическая', 'Classic'),
      1 => tr('Светлая', 'Light'),
      _ => tr('Сепия', 'Sepia'),
    };
    return _card(
      p,
      _row(
        p,
        tr('Оттенок бумаги', 'Paper tone'),
        SegmentedButton<int>(
          showSelectedIcon: false,
          style: SegmentedButton.styleFrom(
            visualDensity: VisualDensity.compact,
            padding: const EdgeInsets.symmetric(horizontal: 2),
            textStyle: const TextStyle(fontSize: 12),
          ),
          segments: [
            for (var i = 0; i < kPaperTones.length; i++)
              ButtonSegment(
                value: i,
                label: Row(
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    _paperSwatch(i),
                    const SizedBox(width: 6),
                    Text(label(i)),
                  ],
                ),
              ),
          ],
          selected: {settings.paperTone.clamp(0, kPaperTones.length - 1)},
          onSelectionChanged: (s) =>
              settings.update(() => settings.paperTone = s.first),
        ),
      ),
    );
  }

  /// Мини-образец оттенка: фон «бумаги» с рамкой-краем и плиткой внутри.
  Widget _paperSwatch(int tone) {
    final k = kPaperTones[tone];
    return Container(
      width: 22,
      height: 14,
      padding: const EdgeInsets.all(3),
      decoration: BoxDecoration(
        color: k.background,
        borderRadius: BorderRadius.circular(3),
        border: Border.all(color: k.edge),
      ),
      alignment: Alignment.center,
      child: DecoratedBox(
        decoration: BoxDecoration(
          color: k.card,
          borderRadius: BorderRadius.circular(1),
        ),
      ),
    );
  }

  Widget _themePicker(Palette p) {
    Widget card(AppTheme t, String label) {
      final tp = Palette.of(t);
      final sel = settings.theme == t;
      return Expanded(
        child: GestureDetector(
          onTap: () => settings.update(() => settings.theme = t),
          child: Container(
            padding: const EdgeInsets.all(10),
            decoration: BoxDecoration(
              color: tp.card,
              borderRadius: BorderRadius.circular(8),
              border: Border.all(
                color: sel ? p.accent : p.edge,
                width: sel ? 2 : 1,
              ),
            ),
            child: Column(
              children: [
                Container(
                  height: 56,
                  decoration: BoxDecoration(
                    color: tp.background,
                    borderRadius: BorderRadius.circular(6),
                    border: Border.all(color: tp.edge),
                  ),
                  alignment: Alignment.center,
                  child: Text(
                    'Аа',
                    style: TextStyle(
                      fontSize: 22,
                      fontWeight: FontWeight.w600,
                      color: tp.ink,
                    ),
                  ),
                ),
                const SizedBox(height: 6),
                Row(
                  mainAxisAlignment: MainAxisAlignment.center,
                  children: [
                    if (sel)
                      Icon(Icons.check_circle, size: 14, color: p.accent),
                    if (sel) const SizedBox(width: 4),
                    Text(label, style: TextStyle(fontSize: 12, color: tp.ink)),
                  ],
                ),
              ],
            ),
          ),
        ),
      );
    }

    return Row(
      children: [
        card(AppTheme.light, tr('Светлая', 'Light')),
        const SizedBox(width: 12),
        card(AppTheme.dark, tr('Тёмная', 'Dark')),
        const SizedBox(width: 12),
        card(AppTheme.amoled, 'AMOLED'),
      ],
    );
  }

  Widget _futureTheme(Palette p, String label) => Opacity(
    opacity: 0.45,
    child: Container(
      padding: const EdgeInsets.symmetric(vertical: 14),
      decoration: BoxDecoration(
        color: p.card,
        borderRadius: BorderRadius.circular(8),
        border: Border.all(color: p.edge),
      ),
      alignment: Alignment.center,
      child: Text(
        '$label · ${tr('скоро', 'soon')}',
        style: TextStyle(fontSize: 12, color: p.muted),
      ),
    ),
  );

  /// Журнал ошибок (BUGS 18.10.2026): нижний лист со списком записей
  /// (время, контекст, ошибка, хвост стека), копированием всего
  /// журнала в буфер обмена и очисткой.
  void _showDiagnostics(BuildContext context) {
    final p = context.palette;
    unawaited(
      showModalBottomSheet<void>(
        context: context,
        backgroundColor: p.background,
        builder: (sheetCtx) => SafeArea(
          child: ListenableBuilder(
            listenable: errorLog,
            builder: (context, _) => Column(
              mainAxisSize: MainAxisSize.min,
              children: [
                Padding(
                  padding: const EdgeInsets.fromLTRB(16, 12, 8, 4),
                  child: Row(
                    children: [
                      Expanded(
                        child: Text(
                          tr('Диагностика', 'Diagnostics'),
                          style: TextStyle(
                            fontSize: 16,
                            fontWeight: FontWeight.w600,
                            color: p.ink,
                          ),
                        ),
                      ),
                      TextButton(
                        onPressed: errorLog.count == 0
                            ? null
                            : () async {
                                await Clipboard.setData(
                                  ClipboardData(text: _formatErrorLog()),
                                );
                                if (sheetCtx.mounted) {
                                  ScaffoldMessenger.of(sheetCtx).showSnackBar(
                                    SnackBar(
                                      content: Text(
                                        tr('Скопировано', 'Copied'),
                                      ),
                                    ),
                                  );
                                }
                              },
                        child: Text(tr('Копировать', 'Copy')),
                      ),
                      TextButton(
                        onPressed: errorLog.count == 0 ? null : errorLog.clear,
                        child: Text(tr('Очистить', 'Clear')),
                      ),
                    ],
                  ),
                ),
                if (errorLog.count == 0)
                  Padding(
                    padding: const EdgeInsets.all(24),
                    child: Text(
                      tr('Ошибок нет', 'No errors'),
                      style: TextStyle(color: p.muted),
                    ),
                  )
                else
                  Flexible(
                    child: ListView(
                      shrinkWrap: true,
                      padding: const EdgeInsets.fromLTRB(16, 0, 16, 16),
                      children: [
                        for (final r in errorLog.records)
                          Padding(
                            padding: const EdgeInsets.symmetric(vertical: 6),
                            child: Column(
                              crossAxisAlignment: CrossAxisAlignment.start,
                              children: [
                                Text(
                                  '${_fmtTime(r.time)} · ${r.context}',
                                  style: TextStyle(
                                    fontFamily: 'monospace',
                                    fontSize: 12,
                                    color: p.ink,
                                  ),
                                ),
                                Text(
                                  '${r.error}',
                                  style: TextStyle(
                                    fontFamily: 'monospace',
                                    fontSize: 12,
                                    color: p.accent,
                                  ),
                                ),
                                if (r.stack != null)
                                  Text(
                                    _stackTail(r.stack!, 3),
                                    style: TextStyle(
                                      fontFamily: 'monospace',
                                      fontSize: 11,
                                      color: p.muted,
                                    ),
                                  ),
                              ],
                            ),
                          ),
                      ],
                    ),
                  ),
              ],
            ),
          ),
        ),
      ),
    );
  }

  /// «ЧЧ:мм:сс» для записи журнала.
  String _fmtTime(DateTime t) =>
      '${t.hour.toString().padLeft(2, '0')}:'
      '${t.minute.toString().padLeft(2, '0')}:'
      '${t.second.toString().padLeft(2, '0')}';

  /// Последние [n] строк стека — чтобы карточка записи не раздувалась.
  String _stackTail(StackTrace stack, int n) {
    final lines = stack.toString().trimRight().split('\n');
    if (lines.length <= n) return lines.join('\n');
    return '… ${lines.sublist(lines.length - n).join('\n')}';
  }

  /// Весь журнал одним текстом — для «Копировать».
  String _formatErrorLog() {
    final buf = StringBuffer();
    for (final r in errorLog.records) {
      buf.writeln('${r.time.toIso8601String()} [${r.context}] ${r.error}');
      final st = r.stack;
      if (st != null) buf.writeln(st.toString().trimRight());
    }
    return buf.toString().trimRight();
  }
}

/// Установленные голосовые пакеты и их импорт (ADR 0017): тап по
/// годному пакету назначает его голосом своего языка, повторный —
/// снимает выбор. Негодные пакеты видны с причиной.
class _VoicesCard extends StatefulWidget {
  const _VoicesCard();

  @override
  State<_VoicesCard> createState() => _VoicesCardState();
}

class _VoicesCardState extends State<_VoicesCard> {
  List<String> _engines = const [];
  List<Map<String, String>> _voices = const [];
  // Экземпляр общий на время жизни приложения: flutter_tts 4.x не
  // имеет dispose(), а создание нового FlutterTts при каждом входе в
  // настройки оставляет живой нативный канал без хозяина.
  static final _tts = FlutterTts();

  @override
  void initState() {
    super.initState();
    _loadSystemVoices();
  }

  /// Движки (Android) и голоса текущего языка системного синтеза —
  /// пользователь может поставить качественный движок (RuVoice,
  /// голоса Google) и выбрать его здесь (ADR 0017).
  Future<void> _loadSystemVoices() async {
    if (kIsWeb) return;
    try {
      if (defaultTargetPlatform == TargetPlatform.android) {
        final e = await _tts.getEngines;
        if (e is List) _engines = e.map((x) => '$x').toList();
      }
      final v = await _tts.getVoices;
      if (v is List) {
        _voices = [
          for (final m in v)
            if (m is Map && '${m['locale']}'.toLowerCase().startsWith('ru'))
              {'name': '${m['name']}', 'locale': '${m['locale']}'},
        ];
      }
    } catch (_) {
      // Нет TTS-стека — списки остаются пустыми, карточка молчит.
    }
    if (mounted) setState(() {});
  }

  @override
  Widget build(BuildContext context) {
    final p = context.palette;
    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        ListTile(
          dense: true,
          title: Text(tr('Автоударения (русский)', 'Auto accents (Russian)')),
          subtitle: Text(
            tr(
              'Нейромодель ставит ударения в тексте синтеза',
              'Neural model places stress marks in synthesis text',
            ),
            style: TextStyle(fontSize: 12, color: p.muted),
          ),
          trailing: Switch(
            value: settings.voiceAccent,
            onChanged: (v) => settings.update(() => settings.voiceAccent = v),
          ),
        ),
        if (_engines.isNotEmpty || _voices.isNotEmpty) ...[
          Padding(
            padding: const EdgeInsets.fromLTRB(16, 10, 16, 0),
            child: Text(
              tr('Системный движок', 'System engine'),
              style: TextStyle(fontSize: 14, color: p.ink),
            ),
          ),
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 16, vertical: 6),
            child: Text(
              tr(
                'Для естественного русского голоса установите системный движок высокого качества (например, RuVoice на основе Silero или голоса Google) и выберите его здесь',
                'For a natural Russian voice install a high-quality system engine (e.g. RuVoice based on Silero or Google voices) and pick it here',
              ),
              style: TextStyle(fontSize: 12, color: p.muted),
            ),
          ),
          if (_engines.isNotEmpty)
            Padding(
              padding: const EdgeInsets.symmetric(horizontal: 16),
              child: DropdownButton<String>(
                isExpanded: true,
                value: _engines.contains(settings.systemEngine)
                    ? settings.systemEngine
                    : '',
                items: [
                  DropdownMenuItem(
                    value: '',
                    child: Text(tr('По умолчанию', 'Default')),
                  ),
                  for (final e in _engines)
                    DropdownMenuItem(value: e, child: Text(e)),
                ],
                onChanged: (v) async {
                  settings.update(() => settings.systemEngine = v ?? '');
                  // Движок сменился — голоса спрашиваем у него.
                  if (v != null && v.isNotEmpty) {
                    try {
                      await _tts.setEngine(v);
                    } catch (_) {}
                  }
                  await _loadSystemVoices();
                },
              ),
            ),
          if (_voices.isNotEmpty)
            Padding(
              padding: const EdgeInsets.fromLTRB(16, 4, 16, 8),
              child: DropdownButton<String>(
                isExpanded: true,
                value:
                    _voices.any(
                      (v) =>
                          '${v['name']}|${v['locale']}' == settings.systemVoice,
                    )
                    ? settings.systemVoice
                    : '',
                items: [
                  DropdownMenuItem(
                    value: '',
                    child: Text(tr('Голос по умолчанию', 'Default voice')),
                  ),
                  for (final v in _voices)
                    DropdownMenuItem(
                      value: '${v['name']}|${v['locale']}',
                      child: Text(
                        '${v['name']} (${v['locale']})',
                        overflow: TextOverflow.ellipsis,
                      ),
                    ),
                ],
                onChanged: (v) =>
                    settings.update(() => settings.systemVoice = v ?? ''),
              ),
            ),
        ],
      ],
    );
  }
}
