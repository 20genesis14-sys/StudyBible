import 'dart:convert';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/native_bridge_io.dart';
import 'package:studybible/screens/settings_screen.dart';
import 'package:studybible/state.dart';
import 'package:studybible/theme.dart';

void main() {
  test('legacy settings use 400 MB; stored budgets are clamped', () async {
    for (final entry in <(num?, int)>[
      (null, 400),
      (-1, 100),
      (777, 777),
      (9999, 2000),
    ]) {
      await bridgeSettingsSave(
        jsonEncode({if (entry.$1 != null) 'moduleCacheMb': entry.$1}),
      );
      final s = Settings();
      await s.load();
      expect(s.moduleCacheMb, entry.$2);
      s.dispose();
    }
  });

  test('manual budget persists across Settings instances', () async {
    await bridgeSettingsSave('{}');
    final s = Settings();
    await s.load();
    await s.setModuleCacheMb(777);
    var saved = false;
    for (var i = 0; i < 100 && !saved; i++) {
      await Future<void>.delayed(const Duration(milliseconds: 20));
      saved = jsonDecode((await bridgeSettingsLoad())!)['moduleCacheMb'] == 777;
    }
    expect(saved, isTrue);
    final restored = Settings();
    await restored.load();
    expect(restored.moduleCacheMb, 777);
    s.dispose();
    restored.dispose();
  });

  testWidgets('cache editor rejects invalid sizes, saves and cancels', (
    tester,
  ) async {
    settings.update(() {
      settings.lang = 'en';
      settings.moduleCacheMb = 400;
    });
    await tester.pumpWidget(
      MaterialApp(
        theme: buildThemeData(AppTheme.light),
        home: Builder(
          builder: (context) => TextButton(
            onPressed: () => editModuleCacheBudget(context),
            child: Text('${settings.moduleCacheMb} MB'),
          ),
        ),
      ),
    );
    final tile = find.byType(TextButton);
    await tester.tap(tile);
    await tester.pumpAndSettle();
    final input = find.byKey(const ValueKey('module-cache-input'));
    for (final value in ['', '99', '2001']) {
      await tester.enterText(input, value);
      await tester.tap(find.text('Save'));
      await tester.pumpAndSettle();
      expect(find.text('Enter 100 to 2000'), findsOneWidget);
      expect(settings.moduleCacheMb, 400);
    }
    await tester.enterText(input, '777');
    await tester.tap(find.text('Save'));
    await tester.pumpAndSettle();
    expect(settings.moduleCacheMb, 777);
    await tester.pump();
    await tester.tap(tile);
    await tester.pumpAndSettle();
    await tester.enterText(input, '100');
    await tester.tap(find.text('Cancel'));
    await tester.pumpAndSettle();
    expect(settings.moduleCacheMb, 777);
    await tester.pumpWidget(const SizedBox.shrink());
    settings.update(() {
      settings.lang = 'ru';
      settings.moduleCacheMb = 400;
    });
  });
}
