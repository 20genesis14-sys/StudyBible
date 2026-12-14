/// Сценарные пробы строкового владения recognizer'ами (редизайн
/// ADR 0030): лента книги со скроллом и строчное сравнение со свайпом.
/// Критерий — ноль исключений в кадрах (debug-assert `_recSink` ловит
/// построение спанов вне строки) и баланс «создано − освобождено = 0»
/// после ухода с экрана.
///
/// Запуск: STUDYBIBLE_DATA=~/StudyBible-data flutter test test/peek_probes
library;

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/data.dart';
import 'package:studybible/routes.dart';
import 'package:studybible/screens/chapter_grid_screen.dart';
import 'package:studybible/screens/reading_screen.dart';
import 'package:studybible/state.dart';
import 'package:studybible/theme.dart';

import '../back_navigation/helpers.dart';

/// bootWithReader с возможностью переопределить режим раскладки
/// до первого кадра читалки.
Future<void> bootWithReaderMode(
  WidgetTester tester, [
  LayoutMode? mode,
]) async {
  await tester.runAsync(() async {
    await settings.load();
    await rescanModules();
    if (mode != null) settings.layoutMode = mode;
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
    await Future.delayed(const Duration(seconds: 2));
  });
  for (var i = 0; i < 20; i++) {
    await tester.pump(const Duration(milliseconds: 100));
  }
}

Future<void> settle(WidgetTester tester, [int frames = 10]) async {
  for (var i = 0; i < frames; i++) {
    await tester.pump(const Duration(milliseconds: 100));
  }
}

Future<void> leaveReader(WidgetTester tester) async {
  // Системный «назад»: стек позиций в сценариях не пополнялся —
  // pop снимает маршрут читалки на сетку.
  await tester.binding.handlePopRoute();
  await tester.runAsync(() => Future.delayed(const Duration(milliseconds: 800)));
  await settle(tester, 12);
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = dataAvailable();

  testWidgets('лента книги: скролл по главам, баланс recognizer-ов ноль', (
    tester,
  ) async {
    resetLineRecStats();
    await bootWithReaderMode(tester, LayoutMode.book);
    expect(find.byType(ReadingScreen), findsOneWidget);
    await tester.runAsync(() => Future.delayed(const Duration(seconds: 1)));
    await settle(tester);
    expect(debugLineRecsCreated, greaterThan(0));
    expect(tester.takeException(), isNull);

    // Скролл вглубь книги: главы подгружаются лениво, строки новых
    // глав строятся, ушедшие за cacheExtent размонтируются.
    final body = find.byType(ReadingScreen);
    for (var i = 0; i < 12; i++) {
      await tester.drag(body, const Offset(0, -600));
      await tester.runAsync(
        () => Future.delayed(const Duration(milliseconds: 300)),
      );
      await settle(tester, 4);
    }
    expect(tester.takeException(), isNull);

    // Скролл назад: строки перестраиваются из рецептов заново.
    // Замер стоимости кадра возврата (wall time — реальная работа
    // построения, часы fake-time тут ни при чём).
    final sw = Stopwatch()..start();
    for (var i = 0; i < 12; i++) {
      await tester.drag(body, const Offset(0, 600));
      await settle(tester, 2);
    }
    sw.stop();
    debugPrint(
      'scrollback: ${sw.elapsedMilliseconds} мс на 12 страниц '
      '(${(sw.elapsedMilliseconds / 12).toStringAsFixed(1)} мс/страница)',
    );
    expect(tester.takeException(), isNull);

    await leaveReader(tester);
    expect(find.byType(ReadingScreen), findsNothing);
    expect(
      debugLineRecsCreated - debugLineRecsDisposed,
      0,
      reason: 'утечка: создано $debugLineRecsCreated, '
          'освобождено $debugLineRecsDisposed',
    );
  }, skip: !hasSb);

  testWidgets('строчное сравнение со свайпом: баланс recognizer-ов ноль', (
    tester,
  ) async {
    // Широкая поверхность: строчное сравнение кладёт строки двух
    // переводов рядом, на узком тестовом экране это даёт overflow
    // хрома — артефакт поверхности, не дефект.
    tester.view.physicalSize = const Size(1600, 1000);
    tester.view.devicePixelRatio = 1.0;
    addTearDown(tester.view.reset);
    resetLineRecStats();
    await bootWithReaderMode(tester);
    expect(find.byType(ReadingScreen), findsOneWidget);
    await tester.runAsync(() => Future.delayed(const Duration(seconds: 1)));
    await settle(tester);

    // Включаем строчное сравнение кнопкой хрома — nested-строки
    // interleaved (S: внутри I:) строятся в настоящем дереве.
    final toggle = find.byIcon(Icons.view_day_outlined);
    expect(toggle, findsWidgets);
    await tester.tap(toggle.first);
    await tester.runAsync(() => Future.delayed(const Duration(seconds: 2)));
    await settle(tester);
    expect(tester.takeException(), isNull);

    // Тап по стиху (выделение → динамические строки мимо кэша) и
    // пара отменённых свайпов поверх interleaved.
    final center = tester.getCenter(find.byType(ReadingScreen));
    for (var i = 0; i < 3; i++) {
      final dx = i.isEven ? -140.0 : 140.0;
      await tester.dragFrom(center, Offset(dx, 0));
      await tester.runAsync(
        () => Future.delayed(const Duration(milliseconds: 500)),
      );
      await settle(tester, 6);
    }
    expect(tester.takeException(), isNull);

    await leaveReader(tester);
    expect(find.byType(ReadingScreen), findsNothing);
    expect(
      debugLineRecsCreated - debugLineRecsDisposed,
      0,
      reason: 'утечка: создано $debugLineRecsCreated, '
          'освобождено $debugLineRecsDisposed',
    );
  }, skip: !hasSb);
}
