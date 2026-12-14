import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/screens/settings_screen.dart';
import 'package:studybible/state.dart';
import 'package:studybible/theme.dart';

void main() {
  // Регрессия: expandedInsets в DropdownMenu шрифта внутри горизонтального
  // scroll-контейнера _labeled давал InputDecorator бесконечную ширину —
  // в debug assertion убивал layout, экран настроек был полностью пуст.
  testWidgets('settings screen builds without layout errors', (tester) async {
    final errors = <Object>[];
    final prev = FlutterError.onError;
    FlutterError.onError = (d) => errors.add(d.exception);
    await tester.pumpWidget(
      MaterialApp(
        theme: buildThemeData(settings.effectiveTheme),
        home: const SettingsScreen(),
      ),
    );
    await tester.pump();
    await tester.pump(const Duration(seconds: 1));
    FlutterError.onError = prev;
    expect(errors, isEmpty);
    expect(find.textContaining('ОФОРМЛЕНИЕ'), findsWidgets);
  });
}
