import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/data.dart';
import 'package:studybible/native_bridge_io.dart';
import 'package:studybible/screens/reading_screen.dart';
import 'package:studybible/state.dart';
import 'package:studybible/theme.dart';
import 'package:studybible/workspace/workspace_model.dart';

import 'helpers.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = dataAvailable();
  registerLayoutReset();

  testWidgets('восстановление: две панели из сохранённого снимка', (
    tester,
  ) async {
    tester.view.devicePixelRatio = 1.0;
    tester.view.physicalSize = const Size(1400, 1000);
    addTearDown(tester.view.resetDevicePixelRatio);
    addTearDown(tester.view.resetPhysicalSize);
    final saved = WorkspaceConfig(
      layout: const WorkspaceLayoutSpec.splitHorizontal(ratio: 0.6),
      activePane: 0,
      panes: [
        PaneConfig(
          id: 'reader',
          type: PaneType.reader,
          source: 'russyn',
          linkGroup: 'main',
          book: 'GEN',
          chapter: 1,
        ),
        PaneConfig(
          id: 'pane-1',
          type: PaneType.reader,
          source: 'russyn',
          book: 'GEN',
          chapter: 2,
        ),
      ],
    );
    await tester.runAsync(() async {
      await settings.load();
      await rescanModules();
      settings.update(() => settings.workspaceJson = encodeWorkspace(saved));
      // Дождаться записи в temp-базу: settings.load() читалки берёт
      // снимок оттуда же, откуда его видит следующий запуск. Снимок
      // лежит в блобе экранированной строкой.
      var written = false;
      for (var i = 0; i < 100 && !written; i++) {
        await Future<void>.delayed(const Duration(milliseconds: 20));
        written =
            (await bridgeSettingsLoad())?.contains('"workspace":"{') ?? false;
      }
      expect(written, isTrue, reason: 'workspace не записался в UserData');
      await tester.pumpWidget(
        MaterialApp(
          theme: buildThemeData(AppTheme.light),
          home: const ReadingScreen(
            bookCode: 'GEN',
            chapter: 1,
            moduleId: 'russyn',
          ),
        ),
      );
      await Future.delayed(const Duration(milliseconds: 1500));
    });
    // Главы восстановленных панелей грузятся реальным IO против
    // фейковых кадров: под параллельной нагрузкой прогона фиксированное
    // число кадров флакует — опрашиваем условие с бюджетом.
    for (var i = 0; i < 60; i++) {
      await tester.pump(const Duration(milliseconds: 100));
      await tester.runAsync(
        () => Future.delayed(const Duration(milliseconds: 120)),
      );
      if (tester.widgetList(find.text('Глава 1')).isNotEmpty &&
          tester.widgetList(find.text('Глава 2')).isNotEmpty) {
        break;
      }
    }

    // Две панели на сохранённых позициях: GEN 1 и GEN 2 — хотя
    // читалку открыли с аргументами GEN 1.
    expect(bodies(), findsNWidgets(2));
    expect(find.text('Глава 1'), findsOneWidget);
    expect(find.text('Глава 2'), findsOneWidget);
  }, skip: !hasSb);
}
