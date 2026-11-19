import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/state.dart';

import 'split_panes/helpers.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = dataAvailable();
  registerLayoutReset();

  testWidgets('switching to Book feed and back keeps the reading position', (
    tester,
  ) async {
    // Reader at Psalm 22 (russyn); the layout change used to reset the
    // scroll view and open the feed at chapter 1 (BUGS 2026-11-19).
    await bootLinkedKjv(tester, const Size(1400, 1000));
    expect(find.text('Глава 22'), findsOneWidget);
    settings.update(() => settings.layoutMode = LayoutMode.book);
    await settleSync(tester);
    // Psalm 22:1 is back under the reading line, not chapter 1.
    expect(find.textContaining('Пастырь мой'), findsWidgets);
    // And back to paragraphs: still Psalm 22, not Psalm 1.
    settings.update(() => settings.layoutMode = LayoutMode.paragraphs);
    await settleSync(tester);
    expect(find.text('Глава 22'), findsOneWidget);
    expect(find.textContaining('Пастырь мой'), findsWidgets);
  }, skip: !hasSb);
}
