import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/state.dart' show settings;
import 'package:studybible/voice/voice_pick.dart';

void main() {
  group('pickVoiceBackend', () {
    final savedEngine = settings.voiceEngine;
    tearDown(() => settings.voiceEngine = savedEngine);

    test(
      'neural вырезан из сборки — молчаливый фоллбэк на системный',
      () async {
        settings.voiceEngine = 'neural';
        // sherpa_onnx удалён (ADR 0017 «Статус 12.10.2026»): выбор
        // 'neural' откатывается на системный бэкенд без подсказки
        // про пакеты.
        final r = await pickVoiceBackend('he-IL');
        expect(r.backend, isNull);
        expect(r.error, isNotNull);
        expect(r.error, isNot(contains('голосового пакета')));
      },
    );

    test('auto без пакета — молчаливый фоллбэк на системный', () async {
      settings.voiceEngine = 'auto';
      final r = await pickVoiceBackend('he-IL');
      // Пакета нет → системный бэкенд; в тестовом раннере flutter_tts
      // без движка → его ошибка (не «нет пакета»).
      expect(r.backend, isNull);
      expect(r.error, isNotNull);
      expect(r.error, isNot(contains('голосового пакета')));
    });
  });
}
