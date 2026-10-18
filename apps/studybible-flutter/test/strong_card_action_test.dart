/// Действие «Все вхождения» в карточке Стронга (C11, DECISIONS
/// 18.10.2026 «От слова к стихам через dStrong»).
///
/// Кнопка живёт в шапке шторки, вне FutureBuilder: видна на первом
/// кадре, не дожидаясь статьи словаря; тап закрывает шторку и отдаёт
/// нормализованный ПЕРВЫЙ код (строка может нести несколько номеров).
/// Без колбэка кнопки нет (вызов из экрана поиска).
///
/// Словарь в тестовой среде грузится по-настоящему (assets/data) —
/// pump вместо pumpAndSettle: будущее может не успеть разрешиться,
/// шапке с действием это не мешает.
library;

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';

import 'package:studybible/reader/reader_dialogs.dart';
import 'package:studybible/theme.dart';

void main() {
  testWidgets('кнопка «Все вхождения» видна сразу, тап — код и закрытие', (
    tester,
  ) async {
    String? received;
    await tester.pumpWidget(
      MaterialApp(
        theme: buildThemeData(AppTheme.light),
        home: Scaffold(
          body: Builder(
            builder: (context) => Center(
              child: TextButton(
                onPressed: () => showStrongCard(
                  context,
                  // Несколько номеров, нижний регистр и добивка нулями:
                  // колбэк получает нормализованный ПЕРВЫЙ код.
                  'h430 g00266',
                  'Бог',
                  onFindVerses: (s) => received = s,
                ),
                child: const Text('OPEN'),
              ),
            ),
          ),
        ),
      ),
    );
    await tester.tap(find.text('OPEN'));
    await tester.pump();
    // Кнопка в шапке — уже на первом кадре, до разрешения будущего
    // словаря (анимация появления ещё не закончена).
    expect(find.text('Все вхождения'), findsOneWidget);
    await tester.pump(const Duration(milliseconds: 400)); // конец анимации
    expect(find.text('Все вхождения'), findsOneWidget);

    await tester.tap(find.text('Все вхождения'));
    await tester.pump(); // начало закрытия шторки
    await tester.pump(const Duration(milliseconds: 400)); // конец анимации
    expect(received, 'H430');
    // Шторка закрылась (колбэк после pop, заголовка больше нет).
    expect(find.text('h430 g00266'), findsNothing);
    expect(find.text('Все вхождения'), findsNothing);
  });

  testWidgets('без колбэка кнопки нет (вызов из поиска)', (tester) async {
    await tester.pumpWidget(
      MaterialApp(
        theme: buildThemeData(AppTheme.light),
        home: Scaffold(
          body: Builder(
            builder: (context) => Center(
              child: TextButton(
                // Экран поиска колбэк не передаёт: список стихов уже
                // на экране, действие не нужно.
                onPressed: () => showStrongCard(context, 'H430', 'Бог'),
                child: const Text('OPEN'),
              ),
            ),
          ),
        ),
      ),
    );
    await tester.tap(find.text('OPEN'));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 400));
    expect(find.text('Все вхождения'), findsNothing);
    // Шторка открылась: заголовок с кодом на месте.
    expect(find.text('H430'), findsOneWidget);
  });
}
