import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

import 'helpers.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = dataAvailable();
  registerLayoutReset();

  testWidgets('compact: one visible pane with a selector, both kept', (
    tester,
  ) async {
    await bootLinkedKjv(tester, const Size(600, 1000));
    expect(bodies(), findsOneWidget);
    expect(find.byType(SegmentedButton<int>), findsOneWidget);
    expect(find.text('Глава 22'), findsOneWidget);
    // Show the KJV pane: it is linked, so it opens at the mapped PSA 23.
    await tester.tap(find.textContaining('King James'));
    await tester.pump();
    await settleSync(tester);
    expect(bodies(), findsOneWidget);
    expect(find.text('Глава 23'), findsOneWidget);
    expect(find.text('Глава 22'), findsNothing);
  }, skip: !hasSb);
}
