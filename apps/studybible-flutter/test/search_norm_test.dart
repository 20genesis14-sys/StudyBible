/// Нормализация поискового запроса web-моста (lib/search_norm.dart,
/// вынесена из native_bridge_web.dart для тестов) — примеры зеркалят
/// `crates/studybible-core/tests/text.rs::normalize_search`.
library;

import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/search_norm.dart';

void main() {
  group('normSearchQuery (web-порт for_search)', () {
    test('регистр, ё и дореформенные буквы', () {
      expect(normSearchQuery('ИЕГОВА'), 'иегова');
      expect(normSearchQuery('Ёлка ЁЛКА'), 'елка елка');
      expect(
        normSearchQuery('вѣчный ісповѣдую ѳеодосіи'),
        'вечный исповедую феодосии',
      );
      // «й» не сливается с «и».
      expect(normSearchQuery('мой мои'), 'мой мои');
    });
  });

  // Операторы запроса — зеркало crates/studybible-store::search.
  group('parseSearchQuery', () {
    test('слова и операторы', () {
      expect(parseSearchQuery('свет земл*'), [
        (kind: 'word', value: 'свет'),
        (kind: 'prefix', value: 'земл'),
      ]);
      expect(parseSearchQuery('"да будет" све?'), [
        (kind: 'phrase', value: 'да будет'),
        (kind: 'glob', value: 'све?'),
      ]);
      // Внутренняя * — glob, не префикс.
      expect(parseSearchQuery('н*е'), [(kind: 'glob', value: 'н*е')]);
      // Незакрытая кавычка — фраза до конца.
      expect(parseSearchQuery('"да будет'), [
        (kind: 'phrase', value: 'да будет'),
      ]);
      // Пунктуация фразы токенизируется.
      expect(parseSearchQuery('"сказал Бог:"'), [
        (kind: 'phrase', value: 'сказал бог'),
      ]);
      expect(parseSearchQuery('   '), isEmpty);
    });
  });
}
