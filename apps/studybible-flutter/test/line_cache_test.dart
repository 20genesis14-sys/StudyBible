import 'package:flutter/widgets.dart';
import 'package:flutter_test/flutter_test.dart';

import 'package:studybible/reader/line_cache.dart';

Widget _probe() => const SizedBox(width: 1, height: 1);

void main() {
  test('evict/clear забывают рецепт — ресурсов у записи нет', () {
    final cache = ChapterLineCache();
    cache.put('L:1', _probe());
    cache.evict('L:1');
    expect(cache.get('L:1'), isNull);
    cache.put('L:2', _probe());
    cache.clear();
    expect(cache.length, 0);
  });

  test('попадание возвращает тот же рецепт и трогает LRU', () {
    final cache = ChapterLineCache();
    final recipe = _probe();
    cache.put('L:1', recipe);
    cache.put('L:2', _probe());
    expect(identical(cache.get('L:1'), recipe), isTrue);
    // L:1 теперь MRU: переполнение выселит L:2, а не L:1.
    final small = ChapterLineCache(2);
    small.put('a', _probe());
    small.put('b', _probe());
    small.get('a');
    small.put('c', _probe());
    expect(small.get('b'), isNull);
    expect(small.get('a'), isNotNull);
  });

  test('сверх потолка выселяется самая старая запись', () {
    final cache = ChapterLineCache();
    cache.put('L:first', _probe());
    for (var i = 0; i < ChapterLineCache.kLineLruCap - 1; i++) {
      cache.put('L:$i', _probe());
    }
    expect(cache.length, ChapterLineCache.kLineLruCap);
    cache.put('L:overflow', _probe());
    expect(cache.length, ChapterLineCache.kLineLruCap);
    expect(cache.get('L:overflow'), isNotNull);
    expect(cache.get('L:first'), isNull);
  });
}

