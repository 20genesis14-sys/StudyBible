import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/native_bridge_io.dart';
import 'package:studybible/state.dart';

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
}
