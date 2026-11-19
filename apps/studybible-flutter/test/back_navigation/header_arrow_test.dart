import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/screens/chapter_grid_screen.dart';
import 'package:studybible/screens/reading_screen.dart';

import 'helpers.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = dataAvailable();

  testWidgets('стрелка шапки ведёт на сетку глав текущей книги', (
    tester,
  ) async {
    await bootWithReader(tester);
    expect(find.byType(ReadingScreen), findsOneWidget);

    // Тап стрелки шапки — pop на ту же сетку (openedFromGrid и та
    // же книга). Не pushReplacement и не «по стеку».
    await tester.tap(find.byIcon(Icons.arrow_back));
    // _popRoute действует на следующем кадре; анимация pop — в
    // реальном времени, так что ждём её тоже в runAsync.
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
