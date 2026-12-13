/// Тематический поиск (пилот F1, ADR 0044): переключатель режима
/// «Текст / По теме» в экране поиска и end-to-end проход моста
/// bridgeSemanticSearch при наличии STUDYBIBLE_DATA с semantic-vec.
///
/// Запуск end-to-end части:
///   STUDYBIBLE_DATA=~/StudyBible-data flutter test test/topic_search_test.dart
library;

import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/data.dart';
import 'package:studybible/native_bridge_io.dart';
import 'package:studybible/screens/search_screen.dart';
import 'package:studybible/screens/topic_search_screen.dart';
import 'package:studybible/theme.dart';

Widget _wrap(Widget child) =>
    MaterialApp(theme: buildThemeData(AppTheme.light), home: child);

bool _hasIndex() {
  final dir = Platform.environment['STUDYBIBLE_DATA'];
  if (dir == null) return false;
  return File(
    '$dir${Platform.pathSeparator}modules${Platform.pathSeparator}semantic-vec.sbz',
  ).existsSync();
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  testWidgets('переключатель режима показывает тематический экран', (
    tester,
  ) async {
    await tester.pumpWidget(_wrap(const SearchScreen()));
    await tester.pumpAndSettle();
    // Старт — текстовый режим: поле FTS-поиска, тематического нет.
    expect(find.byKey(const Key('search-mode')), findsOneWidget);
    expect(find.byKey(const Key('topic-query')), findsNothing);
    // Тап по «По теме» — тематическое тело с собственным полем.
    await tester.tap(find.text('По теме'));
    await tester.pumpAndSettle();
    expect(find.byKey(const Key('topic-query')), findsOneWidget);
    expect(find.byType(TopicSearchScreen), findsOneWidget);
    // Назад в текстовый режим — FTS-поле возвращается.
    await tester.tap(find.text('Текст'));
    await tester.pumpAndSettle();
    expect(find.byKey(const Key('topic-query')), findsNothing);
  });

  testWidgets('индекс не установлен — карточка-пояснение вместо ввода', (
    tester,
  ) async {
    // Без STUDYBIBLE_DATA каталог пуст (или ~/.StudyBible-data без
    // индекса); карточка рисуется только когда файла нет — тест
    // проверяет обе ветки: либо карточка, либо поле активно.
    await tester.pumpWidget(
      _wrap(const Scaffold(body: TopicSearchScreen())),
    );
    await tester.pumpAndSettle();
    final installed = _hasIndex();
    if (installed) {
      expect(find.text('Тематический индекс не установлен'), findsNothing);
    } else {
      expect(find.text('Тематический индекс не установлен'), findsOneWidget);
    }
  });

  test('bridgeSemanticSearch end-to-end: RU-запрос «гнев» даёт стихи', () async {
    await rescanModules();
    final path = modulePathOf(mainModuleId())!;
    final hits = await bridgeSemanticSearch(path, 'гнев', limit: 10);
    expect(hits, isNotEmpty);
    // Сниппет — текст стиха в открытом переводе, ссылка — канон.
    expect(hits.first.book, matches(RegExp(r'^[A-Z0-9]{2,4}$')));
    expect(hits.first.chapter, greaterThan(0));
    expect(hits.first.verse, greaterThan(0));
  }, skip: _hasIndex() ? false : 'нет STUDYBIBLE_DATA/modules/semantic-vec.sbz');

  test('bridgeSemanticSearch end-to-end: EN-запрос про мудреца на камне', () async {
    final path = modulePathOf(mainModuleId())!;
    final hits = await bridgeSemanticSearch(
      path,
      'wise man built his house on the rock',
      limit: 5,
    );
    expect(hits, isNotEmpty);
    // Мф 7:24 — классический эталон качества движка.
    expect(
      hits.any((h) => h.book == 'MAT' && h.chapter == 7 && h.verse == 24),
      isTrue,
      reason: 'ожидался Мф 7:24 в топ-5: ${hits.map((h) => '${h.book} ${h.chapter}:${h.verse}').join(', ')}',
    );
  }, skip: _hasIndex() ? false : 'нет STUDYBIBLE_DATA/modules/semantic-vec.sbz');
}
