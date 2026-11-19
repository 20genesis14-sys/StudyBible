import 'package:flutter_test/flutter_test.dart';

import 'package:studybible/refs.dart';

void main() {
  group('findRefs: русские названия', () {
    test('полное имя и сокращения', () {
      for (final s in [
        'Быт 1:1',
        'Бытие 1:1',
        'Пс 22:1',
        'Псалом 22:1',
        'Прит 3:5',
        'Ин 3:16',
        'Иоан 3:16',
        'Откр 22:21',
        'Деян 2:38',
      ]) {
        final m = findRefs(s);
        expect(m, hasLength(1), reason: s);
      }
      expect(findRefs('Быт 1:1').single.ref.book, 'GEN');
      expect(findRefs('Ин 3:16').single.ref.book, 'JHN');
      expect(findRefs('Откр 22:21').single.ref.book, 'REV');
    });
  });

  group('findRefs: OSIS-аббревиатуры (слой параллельных, ADR 0023)', () {
    test('короткие OSIS-имена разбираются', () {
      final samples = {
        'Gen 1:1': 'GEN',
        'Ps 104:30': 'PSA',
        'Isa 40:28': 'ISA',
        'Matt 5:3': 'MAT',
        'John 3:16': 'JHN',
        'Rev 22:21': 'REV',
        '1Sam 22:1': '1SA',
        '1Kgs 17:1': '1KI',
        'Song 1:1': 'SNG',
        'Phlm 1:5': 'PHM',
        'Jude 1:6': 'JUD',
      };
      for (final e in samples.entries) {
        expect(findRefs(e.key).single.ref.book, e.value, reason: e.key);
      }
    });
  });

  group('localizeRefs: имена книг по локали', () {
    final ru = {'LEV': 'Лев', 'NUM': 'Чис', 'DEU': 'Втор', 'GEN': 'Быт'};

    test('результат снова разбирается findRefs', () {
      final t = localizeRefs('Lev 23:10; Num 15:18', (c) => ru[c] ?? c);
      expect(findRefs(t).map((m) => m.ref.book).toList(), ['LEV', 'NUM']);
    });
  });

  group('parseQueryRef: омнибокс поиска', () {
    test('распознаёт стих, главу без стиха и нижний регистр', () {
      final r1 = parseQueryRef('Ин 3:16')!;
      expect((r1.book, r1.chapter, r1.verse), ('JHN', 3, 16));

      final r2 = parseQueryRef('быт 1')!;
      expect((r2.book, r2.chapter, r2.verse), ('GEN', 1, 1));

      final r3 = parseQueryRef('1кор 13:4-7')!;
      expect((r3.book, r3.chapter, r3.verse, r3.verseEnd), ('1CO', 13, 4, 7));

      final r4 = parseQueryRef('john 3 16')!;
      expect((r4.book, r4.chapter, r4.verse), ('JHN', 3, 16));

      expect(parseQueryRef('просто текст запроса'), isNull);
    });
  });
}
