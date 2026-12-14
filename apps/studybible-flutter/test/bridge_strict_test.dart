/// Контракт strict-вариантов моста (ревью UI-багфиксов): сбой должен
/// БРОСАТЬСЯ, а не превращаться в пустой список — иначе экраны
/// показывают ложное «ничего не найдено» вместо error-состояния.
///
/// Словарные тесты переносимы (несуществующий файл падает везде).
/// Семантика спроектирована самодостаточной: несуществующий или не
/// открывающийся индекс в Rust — легальное «индекса нет» (`Ok(vec![])`),
/// поэтому бросок форсируется иначе: боевой перевод под видом индекса
/// открывается успешно, но семантических таблиц в нём нет — ошибка
/// всплывает из запроса. Это требует боевых данных:
///   STUDYBIBLE_DATA=~/StudyBible-data flutter test test/bridge_strict_test.dart
library;

import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/native_bridge_io.dart';

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  // Заведомо несуществующий путь: открытие модуля падает в Rust.
  final bogus =
      '${Directory.systemTemp.path}${Platform.pathSeparator}no-such-module-xyz.sbz';

  test('bridgeDictEntriesStrict бросает на несуществующем файле', () async {
    await expectLater(
      bridgeDictEntriesStrict(bogus),
      throwsA(anything),
    );
  });

  test('bridgeDictEntries (обычный) глотает сбой в пустой список', () async {
    // Контраст контрактов: фоллбэчный вариант — пусто, strict — бросок.
    expect(await bridgeDictEntries(bogus), isEmpty);
  });

  group('semantic strict (нужны боевые данные)', () {
    String? layout() {
      final data = Platform.environment['STUDYBIBLE_DATA'];
      if (data == null) return null;
      final sep = Platform.pathSeparator;
      final src = File('$data${sep}modules${sep}engasv.sbz');
      if (!src.existsSync()) return null;
      final dir = Directory.systemTemp.createTempSync('bridge-strict-sem-');
      addTearDown(() => dir.deleteSync(recursive: true));
      Directory('${dir.path}${sep}modules').createSync();
      // Валидный модуль-перевод под видом semantic-vec: открывается
      // успешно (значит, НЕ ветка «индекса нет»), но таблиц term_norm/
      // vec_verse в нём нет — запрос падает в Rust.
      for (final name in ['eng.sbz', 'semantic-vec.sbz']) {
        src.copySync('${dir.path}${sep}modules$sep$name');
      }
      return '${dir.path}${sep}modules${sep}eng.sbz';
    }

    test(
      'bridgeSemanticSearchStrict бросает на индексе без схемы семантики',
      () async {
        await expectLater(
          bridgeSemanticSearchStrict(layout()!, 'гнев'),
          throwsA(anything),
        );
      },
      skip: Platform.environment['STUDYBIBLE_DATA'] == null
          ? 'нет STUDYBIBLE_DATA'
          : false,
    );

    test(
      'bridgeSemanticSearch (обычный) тот же сбой глотает в пустое',
      () async {
        expect(await bridgeSemanticSearch(layout()!, 'гнев'), isEmpty);
      },
      skip: Platform.environment['STUDYBIBLE_DATA'] == null
          ? 'нет STUDYBIBLE_DATA'
          : false,
    );
  });
}
