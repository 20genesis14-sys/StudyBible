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
    // глав строятся, ушедшие за cacheExtent размонтируются. Замер
    // per-line ведётся на свежих построениях скролла вперёд: это та
    // же работа, что перестройка строки при возврате за cacheExtent
      // (возврат дешевле — попадание в рецепт), так что бюджет на
      // свежую постройку покрывает и перестройку.
      final body = find.byType(ReadingScreen);
      final nsFwd = debugLineBuildNs;
      final buildsFwd = debugLineBuildCount;
    for (var i = 0; i < 12; i++) {
        await tester.drag(body, const Offset(0, -600));
      await tester.runAsync(
          () => Future.delayed(const Duration(milliseconds: 300)),
        );
        await settle(tester, 4);
    }
    expect(tester.takeException(), isNull);
      final fwdBuilds = debugLineBuildCount - buildsFwd;
      final fwdUs = fwdBuilds > 0
          ? (debugLineBuildNs - nsFwd) / 1000 / fwdBuilds
          : 0.0;
      debugPrint(
      'scrolldown: построений строк $fwdBuilds, среднее '
      '${fwdUs.toStringAsFixed(0)} мкс/строка',
    );
    // Жёсткого бюджета здесь нет: среднее по ленте книги смешивает
      // строки-стихи с цельными абзацами глав (в «книге» одна строка —
      // весь абзац), разброс на порядки. Регрессионные ворота — A/B
      // бенчмарк ревьюера, здесь число только репортится.

      // Скролл назад: попадания в рецепты не перестраивают строки
      // вовсе; перестраиваются только размонтированные за cacheExtent.
    // Замер стоимости страницы возврата (wall time).
    final sw = Stopwatch()..start();
      final nsBefore = debugLineBuildNs;
      final buildsBefore = debugLineBuildCount;
      for (var i = 0; i < 12; i++) {
        await tester.drag(body, const Offset(0, 600));
        await tester.runAsync(
        () => Future.delayed(const Duration(milliseconds: 200)),
      );
      await settle(tester, 3);
    }
    sw.stop();
    final builds = debugLineBuildCount - buildsBefore;
    final backUs = builds > 0
        ? (debugLineBuildNs - nsBefore) / 1000 / builds
        : 0.0;
    debugPrint(
      'scrollback: ${sw.elapsedMilliseconds} мс на 12 страниц '
      '(${(sw.elapsedMilliseconds / 12).toStringAsFixed(1)} мс/страница); '
      'перестроений строк $builds из прокрученных — остальные '
      'попадания в рецепт без перестройки; '
      '${backUs.toStringAsFixed(0)} мкс/перестройка',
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

    // Тап по стиху (выделение → динамические строки мимо кэша):
    // настоящий down/up по тексту первого видимого стиха. Затем
    // пара отменённых свайпов поверх interleaved.
    final verseTexts = tester
        .widgetList<RichText>(find.byType(RichText))
        .where(
          (r) =>
              r.text.toPlainText().trim().length > 20 &&
              tester.getCenter(find.byWidget(r)).dy > 150 &&
              tester.getCenter(find.byWidget(r)).dy < 800,
        )
        .toList();
    expect(verseTexts, isNotEmpty, reason: 'стихи interleaved на экране');
    final tapPoint = tester.getCenter(find.byWidget(verseTexts.first));
    final tapGesture = await tester.startGesture(tapPoint);
    await tester.pump(const Duration(milliseconds: 60));
    await tapGesture.up();
    await tester.runAsync(
      () => Future.delayed(const Duration(milliseconds: 400)),
    );
    await settle(tester, 6);
    expect(tester.takeException(), isNull);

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
