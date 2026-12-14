/// Тематический поиск (пилот F1, ADR 0044): переключатель режима
/// «Текст / По теме» в экране поиска, ветки наличия/отсутствия индекса,
/// гонка повторных запросов и зеркало порядка find_aux_module.
/// End-to-end прогон моста — отдельный изолят topic_search_e2e_test.dart.
library;

import 'dart:async';
import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/native_bridge.dart' show SearchHit;
import 'package:studybible/screens/search_screen.dart';
import 'package:studybible/screens/topic_search_screen.dart';
import 'package:studybible/theme.dart';
import 'package:studybible/topic_index_io.dart';

Widget _wrap(Widget child) =>
    MaterialApp(theme: buildThemeData(AppTheme.light), home: child);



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
    // Ветка «индекса нет» — через внедрённую проверку, не зависит
    // от файловой системы тестовой машины.
    await tester.pumpWidget(
      _wrap(Scaffold(body: TopicSearchScreen(checkIndex: (_) => false))),
    );
    await tester.pumpAndSettle();
    expect(find.text('Тематический индекс не установлен'), findsOneWidget);
    // Поле выключено — поиск заблокирован.
    final field = tester.widget<TextField>(find.byKey(const Key('topic-query')));
    expect(field.enabled, isFalse);
  });

  testWidgets('индекс установлен — карточки нет, поле активно', (
    tester,
  ) async {
    await tester.pumpWidget(
      _wrap(Scaffold(body: TopicSearchScreen(checkIndex: (_) => true))),
    );
    await tester.pumpAndSettle();
    expect(find.text('Тематический индекс не установлен'), findsNothing);
    final field = tester.widget<TextField>(find.byKey(const Key('topic-query')));
    expect(field.enabled, isTrue);
  });

  testWidgets('гонка запросов A→B с завершением B→A: выдача только B', (
    tester,
  ) async {
    // Запросы управляются комплитерами: B завершается первым, A —
    // устаревшим. Старый ответ не должен перезаписать новую выдачу
    // (монотонный счётчик seq в экране).
    final completers = <String, Completer<List<SearchHit>>>{};
    Future<List<SearchHit>> fakeSearch(
      String path,
      String query, {
      int limit = 20,
    }) {
      final c = Completer<List<SearchHit>>();
      completers[query] = c;
      return c.future;
    }

    const hitA = SearchHit(book: 'GEN', chapter: 1, verse: 1, snippet: 'aaaa');
    const hitB = SearchHit(book: 'EXO', chapter: 2, verse: 2, snippet: 'bbbb');

    await tester.pumpWidget(
      _wrap(
        Scaffold(
          body: TopicSearchScreen(
            checkIndex: (_) => true,
            searchFn: fakeSearch,
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();

    Future<void> submit(String q) async {
      await tester.enterText(find.byKey(const Key('topic-query')), q);
      await tester.testTextInput.receiveAction(TextInputAction.search);
      await tester.pump();
    }

    await submit('A');
    await submit('B');
    expect(completers.keys, containsAll(['A', 'B']));

    // B завершается первым — его выдача показана.
    completers['B']!.complete([hitB]);
    await tester.pumpAndSettle();
    expect(find.text('bbbb'), findsOneWidget);

    // Устаревший A приходит позже — выдача B не перезаписывается.
    completers['A']!.complete([hitA]);
    await tester.pumpAndSettle();
    expect(find.text('aaaa'), findsNothing);
    expect(find.text('bbbb'), findsOneWidget);
  });

  testWidgets('исключение поиска — error-состояние, кнопка жива', (
    tester,
  ) async {
    // Инжектируемая функция бросает — экран обязан показать
    // «Поиск не удался» вместо вечного прогресса, и кнопка «Найти»
    // должна снова принимать тапы.
    Future<List<SearchHit>> failingSearch(
      String path,
      String query, {
      int limit = 20,
    }) =>
        Future.error(StateError('bridge boom'));

    await tester.pumpWidget(
      _wrap(
        Scaffold(
          body: TopicSearchScreen(
            checkIndex: (_) => true,
            searchFn: failingSearch,
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();

    await tester.enterText(find.byKey(const Key('topic-query')), 'гнев');
    await tester.testTextInput.receiveAction(TextInputAction.search);
    await tester.pumpAndSettle();

    expect(find.text('Поиск не удался — попробуйте ещё раз.'), findsOneWidget);
    expect(
      find.textContaining('Ничего не найдено'),
      findsNothing,
    );
    // Кнопка не мертва: повторный запрос снова запускает поиск.
    final button = tester.widget<FilledButton>(
      find.widgetWithText(FilledButton, 'Найти'),
    );
    expect(button.onPressed, isNotNull);
  });

  testWidgets('пустой успешный ответ — «Ничего не найдено», не ошибка', (
    tester,
  ) async {
    // Различие сбоев и пустого результата: пустой список без
    // исключения — честный empty-state, не error.
    Future<List<SearchHit>> emptySearch(
      String path,
      String query, {
      int limit = 20,
    }) async =>
        const [];

    await tester.pumpWidget(
      _wrap(
        Scaffold(
          body: TopicSearchScreen(
            checkIndex: (_) => true,
            searchFn: emptySearch,
          ),
        ),
      ),
    );
    await tester.pumpAndSettle();

    await tester.enterText(find.byKey(const Key('topic-query')), 'мир');
    await tester.testTextInput.receiveAction(TextInputAction.search);
    await tester.pumpAndSettle();

    expect(find.textContaining('Ничего не найдено'), findsOneWidget);
    expect(
      find.text('Поиск не удался — попробуйте ещё раз.'),
      findsNothing,
    );
  });

  // End-to-end прогоны моста живут в topic_search_e2e_test.dart:
  // widget-тесты гоняются в FakeAsync-зоне, где реальные вызовы
  // flutter_rust_bridge не выполняются; мемоизованный init моста,
  // начатый в фейковой зоне (touchSearch в _run), никогда не
  // завершается — поэтому нативный e2e нельзя мешать с widget-тестами
  // в одном изоляте (см. back_navigation/helpers.dart).

  group('semanticVecInstalled — зеркало find_aux_module', () {
    late Directory tmp;

    setUp(() {
      tmp = Directory.systemTemp.createTempSync('topic-idx-test-');
    });
    tearDown(() {
      tmp.deleteSync(recursive: true);
    });

    String fakeModule(List<String> rel) {
      // Путь открытого перевода глубоко в дереве — поиск идёт вверх.
      final dir = Directory([tmp.path, ...rel].join(Platform.pathSeparator))
        ..createSync(recursive: true);
      final f = File('${dir.path}${Platform.pathSeparator}eng.sb')
        ..writeAsBytesSync(const [0]);
      return f.path;
    }

    test('находит индекс в <parent>/modules/semantic-vec.sbz', () {
      final sep = Platform.pathSeparator;
      final mod = fakeModule(['data', 'modules']);
      File('${tmp.path}${sep}data${sep}modules${sep}semantic-vec.sbz')
          .writeAsBytesSync(const [0]);
      expect(semanticVecInstalled(mod), isTrue);
    });

    test('находит индекс в <parent>/work/strongs/semantic/', () {
      final sep = Platform.pathSeparator;
      final mod = fakeModule(['data', 'modules']);
      File(
        '${tmp.path}${sep}data${sep}work${sep}strongs${sep}semantic${sep}semantic-vec.sb',
      ).createSync(recursive: true);
      expect(semanticVecInstalled(mod), isTrue);
    });

    test('находит соседний semantic-vec.sb рядом с переводом', () {
      final sep = Platform.pathSeparator;
      final mod = fakeModule(['mods']);
      File(
        '${tmp.path}${sep}mods${sep}semantic-vec.sb',
      ).writeAsBytesSync(const [0]);
      expect(semanticVecInstalled(mod), isTrue);
    });

    test('пустое дерево — индекса нет', () {
      final mod = fakeModule(['data', 'modules']);
      expect(semanticVecInstalled(mod), isFalse);
    });

    test('относительный путь eng.sb — проверяется текущий каталог', () {
      // Зеркало Rust: Path::new("eng.sb").parent() == Some(""),
      // то есть индекс ищется и в cwd (modules/semantic-vec.sb).
      final sep = Platform.pathSeparator;
      final prev = Directory.current;
      Directory.current = tmp.path;
      try {
        expect(semanticVecInstalled('eng.sb'), isFalse);
        File('modules${sep}semantic-vec.sb').createSync(recursive: true);
        expect(semanticVecInstalled('eng.sb'), isTrue);
      } finally {
        Directory.current = prev;
      }
    });

    test('подъём до POSIX-корня завершается без зацикливания', () {
      // /nonexistent…/eng.sb: родители …/ → / → null; обход не
      // пропускает корень и не зависает на нём.
      expect(
        semanticVecInstalled('/nonexistent-dir-xyz/deep/eng.sb'),
        isFalse,
      );
    });

    test('подъём через несколько уровней к индексу у корня дерева', () {
      final sep = Platform.pathSeparator;
      final mod = fakeModule(['a', 'b', 'c', 'd']);
      File('${tmp.path}${sep}semantic-vec.sbz').writeAsBytesSync(const [0]);
      expect(semanticVecInstalled(mod), isTrue);
    });

    test(r'на POSIX обратный слэш — не разделитель (a\eng.sb)', () {
      // Rust на Linux: Path::new(r'a\eng.sb').parent() == Some('') —
      // индекс ищется в cwd, а не в каталоге 'a'.
      final sep = Platform.pathSeparator;
      final prev = Directory.current;
      Directory.current = tmp.path;
      try {
        File('a${sep}modules${sep}semantic-vec.sb')
            .createSync(recursive: true);
        expect(semanticVecInstalled(r'a\eng.sb'), isFalse);
        File('modules${sep}semantic-vec.sb').createSync(recursive: true);
        expect(semanticVecInstalled(r'a\eng.sb'), isTrue);
      } finally {
        Directory.current = prev;
      }
    }, skip: Platform.isWindows
        ? 'на Windows обратный слэш — разделитель'
        : false);

    test('повторные разделители схлопываются (a//b/// → a)', () {
      final sep = Platform.pathSeparator;
      final a = '${tmp.path}${sep}a';
      Directory('$a${sep}b').createSync(recursive: true);
      // Индекс — только соседний файл уровня 'a': находится лишь
      // если родитель 'a//b///' нормализуется в 'a'.
      File('$a${sep}semantic-vec.sb').writeAsBytesSync(const [0]);
      expect(semanticVecInstalled('$a$sep${sep}b$sep$sep$sep'), isTrue);
    });

    test('хвостовой компонент . отбрасывается (a/b/. → a)', () {
      final sep = Platform.pathSeparator;
      final a = '${tmp.path}${sep}a';
      Directory('$a${sep}b').createSync(recursive: true);
      File('$a${sep}semantic-vec.sb').writeAsBytesSync(const [0]);
      expect(semanticVecInstalled('$a${sep}b$sep.'), isTrue);
    });

    test('join не дублирует разделитель корня (/ + modules)', () {
      // Модуль прямо в корне: '/x/eng.sb' → родители '/x' → '/'.
      // Уровень '/' склеивается как '/modules/…', а не '//modules/…'
      // (на Linux эквивалентно, контракт — точное зеркало Path::join);
      // поведенчески проверяем, что обход корректно завершается.
      expect(semanticVecInstalled('/nonexistent-xyz-q/eng.sb'), isFalse);
    });

    group('parentOfForTest — прямое зеркало Path::parent()', () {
      test('базовые случаи', () {
        expect(parentOfForTest('/a/b'), '/a');
        expect(parentOfForTest('/a'), '/');
        expect(parentOfForTest('/'), isNull);
        expect(parentOfForTest('a/b'), 'a');
        expect(parentOfForTest('eng.sb'), '');
        expect(parentOfForTest(''), isNull);
      });

      test('/. — только корень, родителя нет', () {
        expect(parentOfForTest('/.'), isNull);
      });

      test('a/./b — средний . игнорируется, родитель a', () {
        expect(parentOfForTest('a/./b'), 'a');
        expect(parentOfForTest('a/b/.'), 'a');
        expect(parentOfForTest('a//b///'), 'a');
      });

      test(r'на POSIX обратный слэш — обычный символ', () {
        expect(parentOfForTest(r'a\eng.sb'), '');
      }, skip: Platform.isWindows
          ? 'на Windows обратный слэш — разделитель'
          : false);
    });

    group('joinPathForTest — зеркало Path::join', () {
      test('без дублирования разделителя', () {
        expect(joinPathForTest('/', 'modules/x'), '/modules/x');
        expect(joinPathForTest('a/', 'modules/x'), 'a/modules/x');
        expect(joinPathForTest('a', 'modules/x'), 'a/modules/x');
        expect(joinPathForTest('', 'modules/x'), 'modules/x');
      });

      test(r'на POSIX a\ — не разделитель, слэш добавляется', () {
        expect(joinPathForTest(r'a\', 'modules/x'), r'a\/modules/x');
      }, skip: Platform.isWindows
          ? 'на Windows обратный слэш — разделитель'
          : false);
    });
  });
}
