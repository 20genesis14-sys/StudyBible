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
    cache.put('L:1', _probe(), [rec]);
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

  testWidgets('сверх LRU-потолка старейшая строка выселяется', (
    tester,
  ) async {
    final cache = ChapterLineCache();
    final first = TrackingRecognizer();
    cache.put('L:oldest', _probe(), [first]);
    // Читаем вторую запись позже первой: oldest остаётся единственной
    // жертвой при переполнении.
    cache.put('L:hot', _probe(), [TrackingRecognizer()]);
    expect(cache.get('L:hot'), isNotNull);
    for (var i = 0; i < ChapterLineCache.kLineLruCap - 1; i++) {
      cache.put('L:$i', _probe(), [TrackingRecognizer()]);
    }
    expect(cache.length, ChapterLineCache.kLineLruCap);
    expect(cache.get('L:oldest'), isNull);
    expect(first.disposed, isFalse);
    tester.binding.scheduleFrame();
    await tester.pump();
    expect(first.disposed, isTrue);
    expect(cache.get('L:hot'), isNotNull);
    cache.dispose();
  });
}
