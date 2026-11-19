import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';

import 'package:studybible/models.dart';

Map<String, dynamic> chapterJson() => {
  'n': 1,
  'blocks': [
    {
      'k': 'd',
      'm': 'd',
      's': [
        {'t': 'Надписание до первого стиха', 's': '', 'a': ''},
      ],
    },
    {
      'k': 'p',
      'm': 'p',
      's': [
        {'v': 1},
        {'t': 'В начале сотворил Бог ', 's': '', 'a': 'strong="H7225"'},
        {'t': 'небо и землю.', 's': '', 'a': ''},
        {'n': 'f', 'c': 'a', 't': 'Сноска: Быт 1:1'},
        {'v': 2},
        {'t': 'Земля была безвидна.', 's': '', 'a': ''},
      ],
    },
    {
      'k': 'q',
      'm': 'q1',
      's': [
        {'v': 3},
        {'t': 'И сказал Бог: да будет свет.', 's': 'wj', 'a': ''},
      ],
    },
    {'k': 'b', 'm': 'b', 's': []},
    {'k': 'x', 'm': '?', 's': []},
  ],
};

Map<String, dynamic> moduleJson() => {
  'id': 'testmod',
  'title': 'Тестовый модуль',
  'language': 'ru',
  'books': [
    {'code': 'GEN', 'title': 'Бытие', 'chapters': 50},
    {'code': 'EXO', 'title': 'Исход', 'chapters': 40},
  ],
  'chapters': {'GEN:1': chapterJson()},
  'verse_counts': {'GEN:1': 3, 'GEN:2': 25},
};

void main() {
  group('verseText', () {
    late ChapterDoc ch;
    setUp(() {
      ch = ModuleDoc.fromJson(moduleJson()).chapter('GEN', 1)!;
    });

    test('один стих — только его текст, без сносок и номеров', () {
      expect(verseText(ch, 1), 'В начале сотворил Бог небо и землю.');
      expect(verseText(ch, 2), 'Земля была безвидна.');
    });
  });

  group('ensureChapter: ленивая загрузка', () {
    test(
      'один параллельный запрос на главу — лоадер зовётся один раз',
      () async {
        var calls = 0;
        final m0 = ModuleDoc.fromJson(moduleJson());
        final m = ModuleDoc(
          id: m0.id,
          title: m0.title,
          language: m0.language,
          books: m0.books,
          chapters: {},
          verseCounts: m0.verseCounts,
          chapterLoader: (c, n) async {
            calls++;
            await Future<void>.delayed(const Duration(milliseconds: 10));
            return jsonEncode(chapterJson());
          },
        );
        final r = await Future.wait([
          m.ensureChapter('GEN', 5),
          m.ensureChapter('GEN', 5),
        ]);
        expect(calls, 1);
        expect(r[0]!.number, 1);
        // повтор — из кэша
        await m.ensureChapter('GEN', 5);
        expect(calls, 1);
      },
    );
  });
}
