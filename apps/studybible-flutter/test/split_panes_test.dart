/// Режим «две панели» (B10 этап 2, ROADMAP E1):
/// - широкий экран (≥700): кнопка «Две панели» разворачивает вторую
///   панель чтения и возвращает одну;
/// - взаимная синхронизация: переход активной панели ведёт связанную
///   за ней (та же книга/глава, тот же модуль);
/// - отвязанная панель (долгое нажатие кнопки) за навигацией не
///   ходит;
/// - тап в панели переводит фокус: клавиши ←/→ листают её;
/// - узкий экран (600): кнопки нет, панель одна.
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
import 'package:studybible/reader/page_swipe.dart';
import 'package:studybible/screens/reading_screen.dart';
import 'package:studybible/state.dart';
import 'package:studybible/theme.dart';

bool _hasSb() {
  final dir = Platform.environment['STUDYBIBLE_DATA'];
  if (dir == null) return false;
  return File(
    '$dir${Platform.pathSeparator}modules${Platform.pathSeparator}russyn.sb',
  ).existsSync();
}

/// Настройки + скан модулей + читалка GEN 1 в окне [size]
/// (логические пиксели). Возвращается после реальной загрузки главы.
Future<void> _bootReader(WidgetTester tester, Size size) async {
  tester.view.devicePixelRatio = 1.0;
  tester.view.physicalSize = size;
  addTearDown(tester.view.resetDevicePixelRatio);
  addTearDown(tester.view.resetPhysicalSize);
  await tester.runAsync(() async {
    await settings.load();
    await rescanModules();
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

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = _hasSb();

  testWidgets('широкий экран: включение — две панели, выключение — одна', (
    tester,
  ) async {
    await _bootReader(tester, const Size(1400, 1000));
    expect(_bodies(), findsOneWidget);
    expect(find.text('Глава 1'), findsOneWidget);

    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester);
    // Вторая панель стартует с позиции первой.
    expect(_bodies(), findsNWidgets(2));
    expect(find.text('Глава 1'), findsNWidgets(2));

    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester, 300);
    expect(_bodies(), findsOneWidget);
    expect(find.text('Глава 1'), findsOneWidget);
  }, skip: !hasSb);

  testWidgets('взаимная синхронизация: GEN 3 в активной — вторая следует', (
    tester,
  ) async {
    await _bootReader(tester, const Size(1400, 1000));
    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester);

    // Стрелки листают активную (первую) панель: GEN 1 → 2 → 3;
    // связанная панель ходит за ней.
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settle(tester);
    expect(find.text('Глава 2'), findsNWidgets(2));

    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settle(tester);
    expect(find.text('Глава 3'), findsNWidgets(2));
  }, skip: !hasSb);

  testWidgets('отвязанная панель за навигацией не следует', (tester) async {
    await _bootReader(tester, const Size(1400, 1000));
    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester);
    // Долгое нажатие кнопки — отвязать вторую панель.
    await tester.longPress(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester, 200);

    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settle(tester);
    expect(find.text('Глава 2'), findsOneWidget);
    expect(find.text('Глава 1'), findsOneWidget);
  }, skip: !hasSb);

  testWidgets('тап по панели переводит фокус: клавиши листают её', (
    tester,
  ) async {
    await _bootReader(tester, const Size(1400, 1000));
    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester);
    await tester.longPress(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester, 200);

    // Тап по тексту второй панели (середина правой половины) — фокус
    // переходит на неё; стрелка листает теперь её, первая на месте.
    await tester.tapAt(const Offset(1050, 500));
    await tester.pump();
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settle(tester);
    expect(find.text('Глава 2'), findsOneWidget);
    expect(find.text('Глава 1'), findsOneWidget);
  }, skip: !hasSb);

  testWidgets('узкий экран: кнопки нет, панель одна', (tester) async {
    await _bootReader(tester, const Size(600, 1000));
    expect(find.byIcon(Icons.splitscreen), findsNothing);
    expect(_bodies(), findsOneWidget);
    expect(find.text('Глава 1'), findsOneWidget);
  }, skip: !hasSb);
}
