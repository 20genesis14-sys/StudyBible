/// Регрессия навигации «назад» (ROADMAP 1.1.2):
/// - стрелка шапки читалки — `_hierarchyBack()`: строго вверх
///   по иерархии (глава → сетка глав книги) через `_popRoute()`
///   мимо перехвата PopScope;
/// - системный «назад» — `_stackBack()` через PopScope: шаг по
///   стеку позиций workspace, а pop маршрута — только когда
///   стек исчерпан.
///
/// Shared helpers for `test/back_navigation/*_test.dart`: one scenario
/// per file, so `flutter test` runs them in parallel isolates.
///
/// Запуск: STUDYBIBLE_DATA=~/StudyBible-data flutter test
/// test/back_navigation — читалке нужен настоящий
/// russyn.sb, без каталога данных тесты пропускаются.
///
/// Реальные вызовы моста (модуль, настройки) идут через
/// `tester.runAsync` — в зоне FakeAsync они не выполняются.
library;

import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/data.dart';
import 'package:studybible/routes.dart';
import 'package:studybible/screens/chapter_grid_screen.dart';
import 'package:studybible/screens/reading_screen.dart';
import 'package:studybible/state.dart';
import 'package:studybible/theme.dart';

bool dataAvailable() {
  final dir = Platform.environment['STUDYBIBLE_DATA'];
  if (dir == null) return false;
  return ['sb', 'sbz'].any(
    (ext) => File(
      '$dir${Platform.pathSeparator}modules${Platform.pathSeparator}russyn.$ext',
    ).existsSync(),
  );
}

/// Настройки + скан модулей + дерево: сетка GEN → читалка GEN 1
/// (openedFromGrid). Возвращается после реальной загрузки главы.
Future<void> bootWithReader(WidgetTester tester) async {
  await tester.runAsync(() async {
    await settings.load();
    await rescanModules();
    await tester.pumpWidget(
      MaterialApp(
        theme: buildThemeData(AppTheme.light),
        home: const ChapterGridScreen(bookCode: 'GEN'),
      ),
    );
    await Future.delayed(const Duration(milliseconds: 300));
    Navigator.of(tester.element(find.byType(ChapterGridScreen))).push(
      fastRoute(
        const ReadingScreen(
          bookCode: 'GEN',
          chapter: 1,
          openedFromGrid: true,
          moduleId: 'russyn',
        ),
      ),
    );
    // Глава грузится через мост — ждём реального времени.
    await Future.delayed(const Duration(seconds: 2));
  });
  // Маршрут поднят в реальном времени — догоняем кадрами fake-time.
  for (var i = 0; i < 20; i++) {
    await tester.pump(const Duration(milliseconds: 100));
  }
}
