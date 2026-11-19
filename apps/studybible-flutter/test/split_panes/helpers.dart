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
/// Shared helpers for `test/split_panes/*_test.dart`: one scenario per
/// file, so `flutter test` runs them in parallel isolates.
///
/// Запуск: STUDYBIBLE_DATA=~/StudyBible-data flutter test
/// test/split_panes — читалке нужен настоящий russyn.sb,
/// без каталога данных тесты пропускаются.
///
/// Реальные вызовы моста (модуль, конверсия) идут через
/// `tester.runAsync` — в зоне FakeAsync они не выполняются.
library;

import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/data.dart';
import 'package:studybible/native_bridge_io.dart';
import 'package:studybible/reader/page_swipe.dart';
import 'package:studybible/screens/reading_screen.dart';
import 'package:studybible/state.dart';
import 'package:studybible/theme.dart';
import 'package:studybible/workspace/workspace_model.dart';

bool dataAvailable() {
  final dir = Platform.environment['STUDYBIBLE_DATA'];
  if (dir == null) return false;
  return ['sb', 'sbz'].any(
    (ext) => File(
      '$dir${Platform.pathSeparator}modules${Platform.pathSeparator}russyn.$ext',
    ).existsSync(),
  );
}

/// Раскладка не должна перетекать между тестами: temp-база настроек
/// общая, снимок рабочего места пишется отложенно (800 мс).
void registerLayoutReset() {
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
}

/// Настройки + скан модулей + читалка GEN 1 в окне [size]
/// (логические пиксели). Возвращается после реальной загрузки главы.
Future<void> bootReader(WidgetTester tester, Size size) async {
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
Future<void> bootLinkedKjv(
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
Future<void> settleSync(WidgetTester tester) async {
  for (var i = 0; i < 4; i++) {
    await settle(tester, 700);
  }
}

/// Догнать асинхронные загрузки (мост) и кадры пересборки.
Future<void> settle(WidgetTester tester, [int ms = 700]) async {
  await tester.runAsync(() => Future.delayed(Duration(milliseconds: ms)));
  for (var i = 0; i < 8; i++) {
    await tester.pump(const Duration(milliseconds: 100));
  }
}

/// Тела чтения: byType не годится — в приложении тип параметризован
/// (ReaderPageSwipe<(String, int, String?)>), сравнение runtimeType
/// строгое.
Finder bodies() => find.byWidgetPredicate((w) => w is ReaderPageSwipe);

Finder paneList(int index) => find
    .descendant(of: bodies().at(index), matching: find.byType(ListView))
    .first;
