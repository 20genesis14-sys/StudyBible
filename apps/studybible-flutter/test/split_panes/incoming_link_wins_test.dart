import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/screens/reading_screen.dart';

import 'helpers.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = dataAvailable();
  registerLayoutReset();

  for (final width in [390.0]) {
    testWidgets('audit: incoming link wins over saved right focus at $width', (
      tester,
    ) async {
      await bootLinkedKjv(
        tester,
        Size(width, 900),
        book: 'JHN',
        chapter: 3,
        verse: 16,
        activePane: 1,
      );
      await settleSync(tester);
      final dynamic screen = tester.state(find.byType(ReadingScreen));
      expect(screen.activePane, 0);
      if (width < 700) {
        await tester.tap(find.textContaining('King James'));
        await settleSync(tester);
        final text = tester
            .widgetList<RichText>(
              find.descendant(of: paneList(0), matching: find.byType(RichText)),
            )
            .map((w) => w.text.toPlainText())
            .join(' ');
        expect(text, contains('world'));
        expect(text, isNot(contains('greater light')));
      }
    }, skip: !hasSb);
  }
}
