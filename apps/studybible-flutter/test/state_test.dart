import 'package:flutter_test/flutter_test.dart';

import 'package:studybible/state.dart';
import 'package:studybible/theme.dart';

void main() {
  group('Settings', () {
    test('load без данных/при ошибке моста — дефолты не падают', () async {
      final s = Settings();
      await s.load();
      expect(s.theme, AppTheme.light);
      expect(s.fontScale, 1.0);
      expect(s.lang, 'ru');
      expect(s.readerMode, ReaderMode.reading);
      expect(s.layerFootnotes, isTrue);
    });
  });

  group('ReadingHistory', () {
    test('touch: повтор главы обновляет запись, а не плодит', () async {
      final h = ReadingHistory();
      await h.touch('russyn', 'GEN', 1);
      await h.touch('russyn', 'GEN', 1, verse: 5);
      final gen1 = h.items.where(
        (e) => e.text == 'hist' && e.book == 'GEN' && e.chapter == 1,
      );
      expect(gen1, hasLength(1));
      expect(gen1.single.verse, 5);
    });
  });
}
