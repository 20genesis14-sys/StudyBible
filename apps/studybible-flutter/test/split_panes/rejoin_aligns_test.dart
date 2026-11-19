import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';

import 'helpers.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = dataAvailable();
  registerLayoutReset();

  testWidgets('rejoin aligns the joining pane; the reference stays', (
    tester,
  ) async {
    await bootLinkedKjv(tester, const Size(1400, 1000));
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await settleSync(tester);
    // Unlink, then move only the left (russyn) pane: PSA 23 -> 25.
    await tester.tap(find.byIcon(Icons.link).first);
    await tester.pump();
    await settle(tester, 200);
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await settleSync(tester);
    expect(find.text('Глава 25'), findsOneWidget);
    expect(find.text('Глава 24'), findsOneWidget);
    // The right pane joins: it moves to KJV PSA 26, the left stays.
    await tester.tap(find.byIcon(Icons.link_off).last);
    await tester.pump();
    await settleSync(tester);
    expect(find.byIcon(Icons.link), findsNWidgets(2));
    expect(find.text('Глава 25'), findsOneWidget);
    expect(find.text('Глава 26'), findsOneWidget);
  }, skip: !hasSb);
}
