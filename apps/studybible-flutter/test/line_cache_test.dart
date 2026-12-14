import 'package:flutter/gestures.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';

import 'package:studybible/reader/line_cache.dart';

/// Распознаватель с меткой утилизации — проверяет жизненный цикл
/// владельца (ADR 0030).
class TrackingRecognizer extends TapGestureRecognizer {
  bool disposed = false;

  @override
  void dispose() {
    disposed = true;
    super.dispose();
  }
}

Widget _probe() => const SizedBox(width: 1, height: 1);

void main() {
  testWidgets('evict: dispose распознавателей — после кадра', (tester) async {
    final cache = ChapterLineCache();
    final rec = TrackingRecognizer();
    cache.tryPut('L:1', _probe(), [rec]);
    cache.evict('L:1');
    expect(cache.get('L:1'), isNull);
    // До конца кадра распознаватель жив (виджет мог быть в прошлом
    // кадре), после пост-кадрового колбэка — утилизирован.
    expect(rec.disposed, isFalse);
    // Пост-кадровый колбэк сам кадр не заказывает — заказываем явно.
    tester.binding.scheduleFrame();
    await tester.pump();
    expect(rec.disposed, isTrue);
    cache.dispose();
  });

  testWidgets('сверх потолка строка не кэшируется, первая не dispose\'ится', (
    tester,
  ) async {
    final cache = ChapterLineCache();
    final first = TrackingRecognizer();
    expect(cache.tryPut('L:first', _probe(), [first]), isTrue);
    for (var i = 0; i < ChapterLineCache.kLineLruCap - 1; i++) {
      expect(cache.tryPut('L:$i', _probe(), [TrackingRecognizer()]), isTrue);
    }
    expect(cache.length, ChapterLineCache.kLineLruCap);

    // Новая строка сверх потолка не принимается: выселение живой строки
    // текущего кадра дало бы use-after-dispose её recognizer'ов.
    final overflow = TrackingRecognizer();
    expect(cache.tryPut('L:overflow', _probe(), [overflow]), isFalse);
    expect(cache.length, ChapterLineCache.kLineLruCap);
    expect(cache.get('L:first'), isNotNull);
    expect(cache.get('L:overflow'), isNull);
    tester.binding.scheduleFrame();
    await tester.pump();
    expect(first.disposed, isFalse);
    expect(overflow.disposed, isFalse);
    cache.dispose();
  });
}
