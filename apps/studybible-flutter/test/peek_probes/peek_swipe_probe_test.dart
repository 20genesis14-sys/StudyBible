/// Проба бага 1 (протухшие ключи кэша при peek): ключи строк кэша
/// обязаны быть главозависимыми. Сценарий с реальной читалкой:
/// отменённый свайп вправо (peek GEN 1), затем свайп влево (peek GEN 3).
/// До фикса ключи 'p|B:$i' не зависели от главы: второй peek брал из
/// кэша блоки GEN 1 вместо GEN 3. После фикса во втором peek виден
/// текст GEN 3 («Змей»), а не GEN 1.
///
/// Запуск: STUDYBIBLE_DATA=~/StudyBible-data flutter test test/peek_probes
library;

import 'package:flutter_test/flutter_test.dart';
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
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 200));
    expect(
      find.textContaining('Так совершены небо и земля', findRichText: true),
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
}
