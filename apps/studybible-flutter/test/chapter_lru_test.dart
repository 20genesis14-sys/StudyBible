import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';

import 'package:studybible/models.dart';

/// JSON главы [n] — минимальный: один абзац, один стих.
Map<String, dynamic> chapterJson(int n) => {
  'n': n,
  'blocks': [
    {
      'k': 'p',
      'm': 'p',
      's': [
        {'v': 1},
        {'t': 'Глава $n', 's': '', 'a': ''},
      ],
    },
  ],
};

/// Ленивый модуль с фейковым JSON-лоадером (B9: LRU глав).
ModuleDoc lazyModule({
  required Future<String?> Function(String code, int n) loader,
}) => ModuleDoc(
  id: 'lazy',
  title: 'Ленивый',
  language: 'ru',
  books: [BookDoc(code: 'GEN', title: 'Бытие', chapters: 1000)],
  chapters: {},
  verseCounts: const {},
  chapterLoader: loader,
);

void main() {
  group('LRU глав ленивого модуля (B9, DECISIONS 18.10.2026)', () {
    test('сверх потолка — свежая на месте, старейшая вытеснена', () async {
      final cap = ModuleDoc.kChapterLruCap;
      final m = lazyModule(loader: (c, n) async => jsonEncode(chapterJson(n)));
      for (var i = 1; i <= cap + 38; i++) {
        await m.ensureChapter('GEN', i);
      }
      expect(m.chapters.length, cap);
      expect(m.chapter('GEN', cap + 38), isNotNull);
      expect(m.chapter('GEN', 1), isNull);
    });

    test('verseTextCache ограничен access-order LRU', () {
      final m = lazyModule(loader: (c, n) async => null);
      for (var i = 0; i < ModuleDoc.kVerseTextLruCap; i++) {
        m.rememberVerseText('GEN:1:$i', 'текст $i');
      }
      // Прикосновение к второму ключу делает первый единственным
      // кандидатом на выселение при следующей вставке.
      expect(m.cachedVerseText('GEN:1:1'), 'текст 1');
      m.rememberVerseText('GEN:1:new', 'новый');
      expect(m.verseTextCache.length, ModuleDoc.kVerseTextLruCap);
      expect(m.cachedVerseText('GEN:1:0'), isNull);
      expect(m.cachedVerseText('GEN:1:1'), 'текст 1');
      expect(m.cachedVerseText('GEN:1:new'), 'новый');
    });
  });
}
