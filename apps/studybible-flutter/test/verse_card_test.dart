/// Карточка параллельных мест одного стиха (showVerseCard/_VerseCard):
/// состав групп (только x-группы стиха), чипы слойных записей, общий
/// второй ярус («Ещё ссылки») на стих и заглушка без групп.
///
/// Данные фейковые — мост и каталог данных не нужны: тексты мест из
/// перевода не грузятся (FutureBuilder остаётся на спиннере), карточка
/// проверяет состав групп, чипы meta-слоя и второй ярус.
library;

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

import 'package:studybible/models.dart';
import 'package:studybible/reader/notes_sheet.dart';
import 'package:studybible/refs.dart';
import 'package:studybible/theme.dart';

void main() {
  // X-группа ст. 3 — слойная (чипы типов по xrefs_meta).
  const x1 = NoteSpanDoc(
    kind: 'x',
    caller: '',
    text: 'Быт 12:1; Ис 41:8',
    attrs: 'src="layer"',
  );
  // Вторая x-группа ст. 3 — обычный текст записи.
  const x2 = NoteSpanDoc(kind: 'x', caller: '', text: 'Мф 1:1');
  // Сноска ст. 3 — в карточку стиха не попадает.
  const foot3 = NoteSpanDoc(kind: 'f', caller: 'a', text: 'Сноска к стиху 3');
  // X-группа чужого стиха (5) — тоже не попадает.
  const x5 = NoteSpanDoc(kind: 'x', caller: '', text: 'Пс 1:1');

  /// Открыть карточку стиха с фейковыми данными и дождаться конца
  /// анимации появления. pump вместо pumpAndSettle: фоновые тексты
  /// мест (_noteTexts → loadModule фейкового модуля) не завершаются —
  /// спиннер крутится до конца теста.
  Future<void> openCard(
    WidgetTester tester, {
    required int verse,
    required List<({int verse, NoteSpanDoc note})> notes,
    Future<List<PanelRef>> Function()? panelLoader,
    Future<List<XrefMeta>> Function()? metaLoader,
    void Function(Ref)? onRef,
  }) async {
    await tester.pumpWidget(
      MaterialApp(
        theme: buildThemeData(AppTheme.light),
        home: Scaffold(
          body: Builder(
            builder: (context) => Center(
              child: TextButton(
                onPressed: () => showVerseCard(
                  context,
                  notes: notes,
                  verse: verse,
                  onRef: onRef ?? (_) {},
                  openModule: 'fake-module',
                  panelLoader: panelLoader,
                  metaLoader: metaLoader,
                ),
                child: const Text('OPEN'),
              ),
            ),
          ),
        ),
      ),
    );
    await tester.tap(find.text('OPEN'));
    await tester.pump(); // запуск шторки
    await tester.pump(const Duration(milliseconds: 400)); // конец анимации
  }

  testWidgets('обе x-группы ст. 3; сноска и чужая группа — мимо', (
    tester,
  ) async {
    await openCard(
      tester,
      verse: 3,
      notes: [
        (verse: 3, note: x1),
        (verse: 3, note: foot3),
        (verse: 5, note: x5),
        (verse: 3, note: x2),
      ],
      panelLoader: () async => [
        const PanelRef(3, 'Мк 3:31'),
        const PanelRef(5, 'Лк 2:1'),
      ],
      metaLoader: () async => [
        const XrefMeta(3, 'Быт 12:1', ['quote'], 90),
        const XrefMeta(3, 'Ис 41:8', ['para'], 80),
        const XrefMeta(5, 'Пс 1:1', ['quote'], 70),
      ],
    );
    // Группа 1 (слойная): чипы типов только по ст. 3 + цели.
    expect(find.text('цитата'), findsOneWidget);
    expect(find.text('параллель'), findsOneWidget);
    expect(find.textContaining('Быт 12:1'), findsWidgets);
    expect(find.textContaining('Ис 41:8'), findsWidgets);
    // Группа 2: обычный текст записи.
    expect(find.textContaining('Мф 1:1'), findsWidgets);
    // Сноска ст. 3 и x-группа ст. 5 (вместе с её meta) — не видны.
    expect(find.textContaining('Сноска к стиху'), findsNothing);
    expect(find.textContaining('Пс 1:1'), findsNothing);
    // Второй ярус — одна общая раскрывашка на стих, не на группу.
    expect(find.text('Ещё ссылки'), findsOneWidget);
  });

  testWidgets('«Ещё ссылки» — панельные ссылки только по стиху 3', (
    tester,
  ) async {
    await openCard(
      tester,
      verse: 3,
      notes: [(verse: 3, note: x1), (verse: 3, note: x2)],
      panelLoader: () async => [
        const PanelRef(3, 'Мк 3:31'),
        const PanelRef(5, 'Лк 2:1'),
      ],
    );
    await tester.tap(find.text('Ещё ссылки'));
    await tester.pump(); // запуск загрузки
    await tester.pump(const Duration(milliseconds: 50));
    // Панельная ссылка стиха 3 видна, стиха 5 — отфильтрована.
    expect(find.textContaining('Мк 3:31'), findsOneWidget);
    expect(find.textContaining('Лк 2:1'), findsNothing);
  });

  testWidgets('тап по ссылке — pop шторки, затем onRef', (tester) async {
    var navigated = 0;
    await openCard(
      tester,
      verse: 3,
      notes: [(verse: 3, note: x2)],
      onRef: (_) => navigated++,
    );
    await tester.tap(find.textContaining('Мф 1:1'));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 400)); // конец анимации
    expect(navigated, 1);
    // Шторка закрылась.
    expect(find.textContaining('Мф 1:1'), findsNothing);
  });

  testWidgets('без x-групп — заглушка, но общий второй ярус есть', (
    tester,
  ) async {
    await openCard(
      tester,
      verse: 3,
      notes: [(verse: 3, note: foot3), (verse: 5, note: x5)],
      panelLoader: () async => [const PanelRef(3, 'Мк 3:31')],
      metaLoader: () async => [
        const XrefMeta(5, 'Пс 1:1', ['quote'], 70),
      ],
    );
    expect(find.text('Параллельных мест у стиха нет'), findsOneWidget);
    expect(find.text('Ещё ссылки'), findsOneWidget);
    await tester.tap(find.text('Ещё ссылки'));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 50));
    // Слабые ссылки стиха есть и без сильных групп.
    expect(find.textContaining('Мк 3:31'), findsOneWidget);
  });
}
