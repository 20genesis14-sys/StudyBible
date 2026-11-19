/// Режим «две панели» (B10 этап 2, ROADMAP E1):
/// - широкий экран (≥700): кнопка «Две панели» разворачивает вторую
///   панель чтения и возвращает одну;
/// - взаимная синхронизация: переход активной панели ведёт связанную
///   за ней (та же книга/глава, тот же модуль);
/// - отвязанная панель (кнопка связи в шапке колонки) за навигацией
///   не ходит;
/// - тап в панели переводит фокус: клавиши ←/→ листают её;
/// - пресет «Сравнение» (лист «Раскладка») открывает две связанные
///   панели;
/// - смена раскладки пишет Settings.workspaceJson (отложенная запись);
/// - восстановление: снимок из workspaceJson открывает две панели
///   на сохранённых позициях;
/// - узкий экран (600): кнопок раскладки в шапке нет, панель одна.
///
/// Запуск: STUDYBIBLE_DATA=~/StudyBible-data flutter test
/// test/split_panes_test.dart — читалке нужен настоящий russyn.sb,
/// без каталога данных тесты пропускаются.
///
/// Реальные вызовы моста (модуль, конверсия) идут через
/// `tester.runAsync` — в зоне FakeAsync они не выполняются.
library;

import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/data.dart';
import 'package:studybible/native_bridge_io.dart';
import 'package:studybible/reader/page_swipe.dart';
import 'package:studybible/screens/reading_screen.dart';
import 'package:studybible/state.dart';
import 'package:studybible/theme.dart';
import 'package:studybible/workspace/workspace_model.dart';
import 'package:studybible/workspace/reader_workspace.dart';

bool _hasSb() {
  final dir = Platform.environment['STUDYBIBLE_DATA'];
  if (dir == null) return false;
  return ['sb', 'sbz'].any(
    (ext) => File(
      '$dir${Platform.pathSeparator}modules${Platform.pathSeparator}russyn.$ext',
    ).existsSync(),
  );
}

/// Настройки + скан модулей + читалка GEN 1 в окне [size]
/// (логические пиксели). Возвращается после реальной загрузки главы.
Future<void> _bootReader(WidgetTester tester, Size size) async {
  tester.view.devicePixelRatio = 1.0;
  tester.view.physicalSize = size;
  addTearDown(tester.view.resetDevicePixelRatio);
  addTearDown(tester.view.resetPhysicalSize);
  addTearDown(() async {
    await tester.pumpWidget(const SizedBox.shrink());
    await tester.pump();
  });
  await tester.runAsync(() async {
    await settings.load();
    await rescanModules();
    settings.update(() => settings.workspaceJson = null);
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
    // Глава грузится через мост — ждём реального времени.
    await Future.delayed(const Duration(milliseconds: 1500));
  });
  // Маршрут поднят в реальном времени — догоняем кадрами fake-time.
  for (var i = 0; i < 15; i++) {
    await tester.pump(const Duration(milliseconds: 100));
  }
}

/// Reader at [book] [chapter] (russyn) with a saved two-pane workspace
/// whose second pane is linked KJV (eng versification) at GEN 1.
Future<void> _bootLinkedKjv(
  WidgetTester tester,
  Size size, {
  String book = 'PSA',
  int chapter = 22,
  int? verse,
  int activePane = 0,
  double topInset = 0,
  LayoutMode layoutMode = LayoutMode.paragraphs,
}) async {
  tester.view.devicePixelRatio = 1.0;
  tester.view.physicalSize = size;
  tester.view.padding = FakeViewPadding(top: topInset);
  addTearDown(tester.view.resetPadding);
  addTearDown(tester.view.resetDevicePixelRatio);
  addTearDown(tester.view.resetPhysicalSize);
  addTearDown(() async {
    await tester.pumpWidget(const SizedBox.shrink());
    await tester.pump();
  });
  final saved = WorkspaceConfig(
    layout: const WorkspaceLayoutSpec.splitHorizontal(),
    activePane: activePane,
    panes: [
      PaneConfig(
        id: 'reader',
        type: PaneType.reader,
        source: 'russyn',
        linkGroup: 'main',
      ),
      PaneConfig(
        id: 'pane-1',
        type: PaneType.reader,
        source: 'eng-kjv2006',
        linkGroup: 'main',
        book: 'GEN',
        chapter: 1,
      ),
    ],
  );
  await tester.runAsync(() async {
    await settings.load();
    await rescanModules();
    settings.update(() {
      settings.workspaceJson = encodeWorkspace(saved);
      settings.layoutMode = layoutMode;
      settings.readerMode = ReaderMode.reading;
    });
    for (var i = 0; i < 100; i++) {
      await Future<void>.delayed(const Duration(milliseconds: 20));
      if ((await bridgeSettingsLoad())?.contains('eng-kjv2006') ?? false) break;
    }
    await tester.pumpWidget(
      MaterialApp(
        theme: buildThemeData(AppTheme.light),
        home: ReadingScreen(
          bookCode: book,
          chapter: chapter,
          moduleId: 'russyn',
          verse: verse,
        ),
      ),
    );
    await Future.delayed(const Duration(milliseconds: 1500));
  });
  for (var i = 0; i < 15; i++) {
    await tester.pump(const Duration(milliseconds: 100));
  }
}

/// Cross-module sync chains several bridge calls (module load, verse
/// conversion, chapter load); fake time advances them only between
/// real-time waits, so give it several rounds.
Future<void> _settleSync(WidgetTester tester) async {
  for (var i = 0; i < 4; i++) {
    await _settle(tester, 700);
  }
}

/// Догнать асинхронные загрузки (мост) и кадры пересборки.
Future<void> _settle(WidgetTester tester, [int ms = 700]) async {
  await tester.runAsync(() => Future.delayed(Duration(milliseconds: ms)));
  for (var i = 0; i < 8; i++) {
    await tester.pump(const Duration(milliseconds: 100));
  }
}

/// Тела чтения: byType не годится — в приложении тип параметризован
/// (ReaderPageSwipe<(String, int, String?)>), сравнение runtimeType
/// строгое.
Finder _bodies() => find.byWidgetPredicate((w) => w is ReaderPageSwipe);

Finder _paneList(int index) => find
    .descendant(of: _bodies().at(index), matching: find.byType(ListView))
    .first;

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = _hasSb();

  // Раскладка не должна перетекать между тестами: temp-база настроек
  // общая, снимок рабочего места пишется отложенно (800 мс).
  tearDown(() async {
    settings.update(() {
      settings.layoutMode = LayoutMode.paragraphs;
      settings.readerMode = ReaderMode.reading;
    });
    if (settings.workspaceJson == null) return;
    settings.update(() => settings.workspaceJson = null);
    for (var i = 0; i < 100; i++) {
      await Future<void>.delayed(const Duration(milliseconds: 20));
      final raw = await bridgeSettingsLoad();
      // Снимок лежит в блобе настроек экранированной строкой:
      // "workspace":"{\"version\":1,...".
      if (raw == null || !raw.contains('"workspace":"{')) break;
    }
  });

  for (final width in [390.0]) {
    testWidgets('audit: incoming link wins over saved right focus at $width', (
      tester,
    ) async {
      await _bootLinkedKjv(
        tester,
        Size(width, 900),
        book: 'JHN',
        chapter: 3,
        verse: 16,
        activePane: 1,
      );
      await _settleSync(tester);
      final dynamic screen = tester.state(find.byType(ReadingScreen));
      expect(screen.activePane, 0);
      if (width < 700) {
        await tester.tap(find.textContaining('King James'));
        await _settleSync(tester);
        final text = tester
            .widgetList<RichText>(
              find.descendant(
                of: _paneList(0),
                matching: find.byType(RichText),
              ),
            )
            .map((w) => w.text.toPlainText())
            .join(' ');
        expect(text, contains('world'));
        expect(text, isNot(contains('greater light')));
      }
    }, skip: !hasSb);
  }

  testWidgets('Comparison rejects a remembered commentary as translation', (
    tester,
  ) async {
    await _bootReader(tester, const Size(1400, 1000));
    expect(installedModules.containsKey('comm-henry'), isTrue);
    workspace.go(
      const Location.verse(
        moduleId: 'russyn',
        book: 'GEN',
        chapter: 1,
        pane: {'cmp': 'comm-henry'},
      ),
    );
    await _settle(tester);
    await tester.tap(find.byIcon(Icons.dashboard_customize));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 300));
    await tester.tap(find.text('Сравнение'));
    await tester.pump();
    await _settle(tester);
    expect(_bodies(), findsNWidgets(2));
    final saved = decodeWorkspace(settings.workspaceJson!);
    final second = saved!.panes[1].source;
    expect(second, isNot('comm-henry'));
    final doc = await tester.runAsync(() => loadModule(second));
    expect(doc!.kind, anyOf('', 'bible'));
  }, skip: !hasSb);

  testWidgets('linked panes follow versification mapping (rsc -> eng)', (
    tester,
  ) async {
    await _bootLinkedKjv(tester, const Size(1400, 1000));
    expect(_bodies(), findsNWidgets(2));
    // Russian Synodal PSA 23 = KJV PSA 24 (rsc 23:1 -> eng 24:1).
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settleSync(tester);
    expect(find.text('Глава 23'), findsOneWidget);
    expect(find.text('Глава 24'), findsOneWidget);
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowLeft);
    await _settleSync(tester);
    expect(find.text('Глава 22'), findsOneWidget);
    expect(find.text('Глава 23'), findsOneWidget);
  }, skip: !hasSb);

  testWidgets('rapid navigation: the latest jump wins in the peer', (
    tester,
  ) async {
    await _bootLinkedKjv(tester, const Size(1400, 1000));
    for (var i = 0; i < 3; i++) {
      await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
      await tester.pump();
    }
    await _settleSync(tester);
    expect(find.text('Глава 25'), findsOneWidget);
    expect(find.text('Глава 26'), findsOneWidget);
  }, skip: !hasSb);

  testWidgets('rejoin aligns the joining pane; the reference stays', (
    tester,
  ) async {
    await _bootLinkedKjv(tester, const Size(1400, 1000));
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settleSync(tester);
    // Unlink, then move only the left (russyn) pane: PSA 23 -> 25.
    await tester.tap(find.byIcon(Icons.link).first);
    await tester.pump();
    await _settle(tester, 200);
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settleSync(tester);
    expect(find.text('Глава 25'), findsOneWidget);
    expect(find.text('Глава 24'), findsOneWidget);
    // The right pane joins: it moves to KJV PSA 26, the left stays.
    await tester.tap(find.byIcon(Icons.link_off).last);
    await tester.pump();
    await _settleSync(tester);
    expect(find.byIcon(Icons.link), findsNWidgets(2));
    expect(find.text('Глава 25'), findsOneWidget);
    expect(find.text('Глава 26'), findsOneWidget);
  }, skip: !hasSb);

  testWidgets('compact: one visible pane with a selector, both kept', (
    tester,
  ) async {
    await _bootLinkedKjv(tester, const Size(600, 1000));
    expect(_bodies(), findsOneWidget);
    expect(find.byType(SegmentedButton<int>), findsOneWidget);
    expect(find.text('Глава 22'), findsOneWidget);
    // Show the KJV pane: it is linked, so it opens at the mapped PSA 23.
    await tester.tap(find.textContaining('King James'));
    await tester.pump();
    await _settleSync(tester);
    expect(_bodies(), findsOneWidget);
    expect(find.text('Глава 23'), findsOneWidget);
    expect(find.text('Глава 22'), findsNothing);
  }, skip: !hasSb);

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
    for (var i = 0; i < 15; i++) {
      await tester.pump(const Duration(milliseconds: 100));
    }

    // Две панели на сохранённых позициях: GEN 1 и GEN 2 — хотя
    // читалку открыли с аргументами GEN 1.
    expect(_bodies(), findsNWidgets(2));
    expect(find.text('Глава 1'), findsOneWidget);
    expect(find.text('Глава 2'), findsOneWidget);
  }, skip: !hasSb);
}
