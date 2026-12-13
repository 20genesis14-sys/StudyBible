/// End-to-end прогон тематического моста bridgeSemanticSearch по
/// боевому semantic-vec (пилот F1, ADR 0044). Отдельный от widget-тестов
/// изолят: в FakeAsync-зоне testWidgets реальные вызовы моста не
/// выполняются, а мемоизованный init, начатый там, не завершается.
///
/// Запуск:
///   STUDYBIBLE_DATA=~/StudyBible-data flutter test test/topic_search_e2e_test.dart
///
/// Без каталога данных или индекса тесты пропускаются.
library;

import 'dart:io';

import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/native_bridge_io.dart';

bool _hasIndex() {
  final dir = Platform.environment['STUDYBIBLE_DATA'];
  if (dir == null) return false;
  return File(
    '$dir${Platform.pathSeparator}modules${Platform.pathSeparator}semantic-vec.sbz',
  ).existsSync();
}

/// Путь боевого перевода для прогона моста. Скан всех модулей каталога
/// (rescanModules) на большом STUDYBIBLE_DATA идёт десятки секунд и
/// нестабилен под таймаутом теста — для моста достаточно прямого пути.
String? _modulePath() {
  final dir = Platform.environment['STUDYBIBLE_DATA'];
  if (dir == null) return null;
  final sep = Platform.pathSeparator;
  for (final name in ['engbsb.sbz', 'engbsb.sb', 'russyn.sbz', 'russyn.sb']) {
    final f = File('$dir${sep}modules$sep$name');
    if (f.existsSync()) return f.path;
  }
  return null;
}

String? get _skipE2E {
  if (!_hasIndex()) return 'нет STUDYBIBLE_DATA/modules/semantic-vec.sbz';
  if (_modulePath() == null) {
    return 'нет боевого перевода в STUDYBIBLE_DATA/modules';
  }
  return null;
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  test('bridgeSemanticSearch end-to-end: RU-запрос «гнев» даёт стихи', () async {
    final hits = await bridgeSemanticSearch(_modulePath()!, 'гнев', limit: 10);
    expect(hits, isNotEmpty);
    // Сниппет — текст стиха в открытом переводе, ссылка — канон.
    expect(hits.first.book, matches(RegExp(r'^[A-Z0-9]{2,4}$')));
    expect(hits.first.chapter, greaterThan(0));
    expect(hits.first.verse, greaterThan(0));
  }, skip: _skipE2E ?? false);

  test('bridgeSemanticSearch end-to-end: EN-запрос про мудреца на камне', () async {
    final hits = await bridgeSemanticSearch(
      _modulePath()!,
      'wise man built his house on the rock',
      limit: 5,
    );
    expect(hits, isNotEmpty);
    // Мф 7:24 — классический эталон качества движка.
    expect(
      hits.any((h) => h.book == 'MAT' && h.chapter == 7 && h.verse == 24),
      isTrue,
      reason:
          'ожидался Мф 7:24 в топ-5: '
          '${hits.map((h) => '${h.book} ${h.chapter}:${h.verse}').join(', ')}',
    );
  }, skip: _skipE2E ?? false);
}
