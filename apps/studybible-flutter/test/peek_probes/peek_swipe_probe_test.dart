/// Пробы peek-свайпов и строкового владения recognizer'ами
/// (редизайн ADR 0030: владелец — State строки ReaderLine, кэш хранит
/// только рецепты). Сценарии с реальной читалкой: построение peek
/// главы, серия отменённых свайпов, баланс созданных/освобождённых
/// recognizer'ов после ухода с экрана.
///
/// Запуск: STUDYBIBLE_DATA=~/StudyBible-data flutter test test/peek_probes
library;

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/data.dart';
import 'package:studybible/screens/reading_screen.dart';

import '../back_navigation/helpers.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = dataAvailable();

  testWidgets('peek после смены направления свайпа показывает свою главу', (
    tester,
  ) async {
    await bootWithReader(tester);
    expect(find.byType(ReadingScreen), findsOneWidget);
    // Даём главе и мосту загрузиться до конца: peek-цель стартует
    // только при готовой текущей главе.
    await tester.runAsync(() => Future.delayed(const Duration(seconds: 2)));
    for (var i = 0; i < 10; i++) {
      await tester.pump(const Duration(milliseconds: 100));
    }
    final center = tester.getCenter(find.byType(ReadingScreen));

    // Из GEN 1 тянем влево: peek следующей главы (GEN 2) строится и
    // заполняет кэш p|-ключей. Жест удерживаем — peek живой в дереве.
    final g1 = await tester.startGesture(center);
    await g1.moveBy(const Offset(-160, 0));
    await tester.runAsync(() => Future.delayed(const Duration(seconds: 1)));
    // Ленивая лента peek монтирует строки по кадрам, а пересборка
    // peek-страницы идёт ТОЛЬКО по событиям пальца (setState в
    // onPointerMove): застывший жест не покажет догрузившуюся главу.
    // Реальный палец не замирает — шевелим жест, как в жизни, и
      // опрашиваем условие с бюджетом: глава грузится реальным IO
      // против фейковых кадров, под нагрузкой прогона время плавает.
      final gen2 = find.textContaining(
        'Так совершены небо и земля',
        findRichText: true,
      );
      // Бюджет по реальному времени, не по итерациям: под полной
      // нагрузкой сьюта (параллельные лейны на машине) IO главы и
      // колбэки моста конкурируют за CPU — 15 с не хватало, глава
      // догружалась позже. 40 секунд реального времени — честная
      // граница «не загрузилось никогда».
      final deadline = DateTime.now().add(const Duration(seconds: 40));
      for (var i = 0; DateTime.now().isBefore(deadline); i++) {
      await g1.moveBy(Offset(i.isEven ? 2 : -2, 0));
        await tester.pump(const Duration(milliseconds: 120));
      await tester.runAsync(
        () => Future.delayed(const Duration(milliseconds: 100)),
      );
      if (tester.widgetList(gen2).isNotEmpty) break;
    }
    if (tester.widgetList(gen2).isEmpty) {
      // Диагностика нестабильности под нагрузкой сьютa: глава
      // загружена, но не нарисована, или загрузка не завершилась?
      final loaded = await tester.runAsync(() async {
          final m = await loadModule('russyn');
        return m.chapter('GEN', 2) != null;
      });
      debugPrint('PEEK-DIAG: GEN 2 в модуле=$loaded, текст не найден');
    }
    expect(
      gen2,
      findsWidgets,
      reason: 'peek влево из GEN 1 обязан показывать GEN 2',
    );
    // Отмена: обратный сдвиг, малый итоговый — settle без смены главы.
    // Post-frame dispose поколения peek-recognizer'ов (баг 2) отрабатывает
    // здесь: double-dispose/use-after-dispose бросили бы исключение.
    await g1.moveBy(const Offset(140, 0));
    await g1.up();
    await tester.runAsync(() => Future.delayed(const Duration(seconds: 1)));
    for (var i = 0; i < 10; i++) {
      await tester.pump(const Duration(milliseconds: 100));
    }
    expect(tester.takeException(), isNull);
    expect(find.byType(ReadingScreen), findsOneWidget);
  }, skip: !hasSb);

  testWidgets('серия отменённых свайпов не оставляет исключений', (
    tester,
  ) async {
    await bootWithReader(tester);
    expect(find.byType(ReadingScreen), findsOneWidget);
    final center = tester.getCenter(find.byType(ReadingScreen));

    // Баг 2: каждая пересборка peek клала overflow-recognizer'ы в общий
    // набор панели без ротации. Прогоняем серию отменённых свайпов в
    // обе стороны: маршрутирование в _peekTapRecognizers и dispose при
    // settle обязаны отработать без double-dispose и use-after-dispose —
    // оба бросают исключения в кадре.
    await tester.runAsync(() => Future.delayed(const Duration(seconds: 1)));
    for (var i = 0; i < 10; i++) {
      await tester.pump(const Duration(milliseconds: 100));
    }
    for (var i = 0; i < 6; i++) {
      final dx = i.isEven ? -140.0 : 140.0;
      await tester.dragFrom(center, Offset(dx, 0));
      await tester.runAsync(
        () => Future.delayed(const Duration(milliseconds: 500)),
      );
      for (var j = 0; j < 8; j++) {
        await tester.pump(const Duration(milliseconds: 60));
      }
    }
    expect(tester.takeException(), isNull);
    expect(find.byType(ReadingScreen), findsOneWidget);
  }, skip: !hasSb);

  testWidgets('recognizer-ы строк освобождаются с экраном: баланс ноль', (
    tester,
  ) async {
    resetLineRecStats();
    await bootWithReader(tester);
    expect(find.byType(ReadingScreen), findsOneWidget);
    await tester.runAsync(() => Future.delayed(const Duration(seconds: 1)));
    for (var i = 0; i < 10; i++) {
      await tester.pump(const Duration(milliseconds: 100));
    }
    // Номера стихов — tap-recognizer'ы: в главе они точно есть.
    expect(
      debugLineRecsCreated,
      greaterThan(0),
      reason: 'строки главы обязаны собирать recognizer-ы в State',
    );
    expect(tester.takeException(), isNull);

    // Уход со страницы чтения: все строки размонтированы — каждый
    // созданный recognizer обязан быть освобождён своей строкой.
    await tester.tap(find.byIcon(Icons.arrow_back));
    await tester.runAsync(
      () => Future.delayed(const Duration(milliseconds: 800)),
    );
    for (var i = 0; i < 12; i++) {
      await tester.pump(const Duration(milliseconds: 100));
    }
    expect(find.byType(ReadingScreen), findsNothing);
    expect(
      debugLineRecsCreated - debugLineRecsDisposed,
      0,
      reason: 'утечка recognizer-ов: создано $debugLineRecsCreated, '
          'освобождено $debugLineRecsDisposed',
    );
  }, skip: !hasSb);
}
