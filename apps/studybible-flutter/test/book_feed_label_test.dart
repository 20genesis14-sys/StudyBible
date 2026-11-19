import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/state.dart';

import 'split_panes/helpers.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = dataAvailable();
  registerLayoutReset();

  testWidgets('Book feed label follows the visible chapter', (tester) async {
    // Boot at Psalm 22 in feed mode: the boot seek lands on chapter 22
    // and the label shows the chapter under the reading line. The
    // linked KJV pane follows to the mapped Psalm 23.
    await bootLinkedKjv(
      tester,
      const Size(1400, 1000),
      layoutMode: LayoutMode.book,
    );
    await settleSync(tester);
    Finder label(int i) => find.descendant(
      of: find.byKey(ValueKey('pane-label-$i')),
      matching: find.textContaining(RegExp(r'^Пс \d+$')),
    );
    expect(label(0), findsOneWidget);
    expect(tester.widget<Text>(label(0)).data, 'Пс 22');
    // Scroll the russyn feed forward past Psalm 22; the label used to
    // stick to the navigation chapter (BUGS 2026-11-19).
    for (var i = 0; i < 14; i++) {
      await tester.drag(paneList(0), const Offset(0, -800));
      await settle(tester);
      if (tester.widget<Text>(label(0)).data != 'Пс 22') break;
    }
    expect(tester.widget<Text>(label(0)).data, isNot('Пс 22'));
  }, skip: !hasSb);
}
