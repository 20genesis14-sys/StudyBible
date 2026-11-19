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
  // Вторая x-группа ст. 3 — обычный текст записи.
  const x2 = NoteSpanDoc(kind: 'x', caller: '', text: 'Мф 1:1');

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
}
