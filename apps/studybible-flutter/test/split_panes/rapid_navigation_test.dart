import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';

import 'helpers.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = dataAvailable();
  registerLayoutReset();

  testWidgets('rapid navigation: the latest jump wins in the peer', (
    tester,
  ) async {
    await bootLinkedKjv(tester, const Size(1400, 1000));
    for (var i = 0; i < 3; i++) {
      await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
      await tester.pump();
    }
    await settleSync(tester);
    expect(find.text('Глава 25'), findsOneWidget);
    expect(find.text('Глава 26'), findsOneWidget);
  }, skip: !hasSb);
}
