import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';

import 'helpers.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = dataAvailable();
  registerLayoutReset();

  testWidgets('linked panes follow versification mapping (rsc -> eng)', (
    tester,
  ) async {
    await bootLinkedKjv(tester, const Size(1400, 1000));
    expect(bodies(), findsNWidgets(2));
    // Russian Synodal PSA 23 = KJV PSA 24 (rsc 23:1 -> eng 24:1).
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await settleSync(tester);
    expect(find.text('Глава 23'), findsOneWidget);
    expect(find.text('Глава 24'), findsOneWidget);
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowLeft);
    await settleSync(tester);
    expect(find.text('Глава 22'), findsOneWidget);
    expect(find.text('Глава 23'), findsOneWidget);
  }, skip: !hasSb);
}
