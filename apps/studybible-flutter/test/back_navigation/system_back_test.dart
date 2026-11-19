import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/screens/chapter_grid_screen.dart';
import 'package:studybible/screens/reading_screen.dart';
import 'package:studybible/workspace/reader_workspace.dart';

import 'helpers.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = dataAvailable();

  testWidgets('системный «назад» — шаг по стеку, потом выход', (tester) async {
    await bootWithReader(tester);
    expect(find.byType(ReadingScreen), findsOneWidget);

    // Внутренний переход: вторая позиция в стеке workspace
    // (как тап по ссылке сноски — новая позиция, тот же маршрут).
    workspace.go(
      const Location.verse(moduleId: 'russyn', book: 'GEN', chapter: 2),
    );

    // Системный «назад» — шаг по стеку на первую позицию,
    // маршрут НЕ снимается. pageBack() не годится: он ищет
    // кнопку навбара, а не шлёт системный pop.
    await tester.binding.handlePopRoute();
    await tester.runAsync(
      () => Future.delayed(const Duration(milliseconds: 300)),
    );
    await tester.pump();
    expect(
      find.byType(ReadingScreen),
      findsOneWidget,
      reason: 'стек не пуст — «назад» шагает по позициям, не выход',
    );
    expect(workspace.current?.chapter, 1);

    // Стек исчерпан — следующий «назад» отпускает pop на сетку.
    await tester.binding.handlePopRoute();
    await tester.runAsync(
      () => Future.delayed(const Duration(milliseconds: 800)),
    );
    for (var i = 0; i < 10; i++) {
      await tester.pump(const Duration(milliseconds: 100));
    }
    expect(find.byType(ChapterGridScreen), findsOneWidget);
    expect(find.byType(ReadingScreen), findsNothing);
  }, skip: !hasSb);
}
