/// Режим «две панели» (B10 этап 2, ROADMAP E1):
/// - широкий экран (≥700): кнопка «Две панели» разворачивает вторую
///   панель чтения и возвращает одну;
/// - взаимная синхронизация: переход активной панели ведёт связанную
///   за ней (та же книга/глава, тот же модуль);
/// - отвязанная панель (кнопка связи в шапке колонки) за навигацией
///   не ходит;
/// - тап в панели переводит фокус: клавиши ←/→ листают её;
/// - пресет «Сравнение» (лист «Раскладка») открывает две связанные
///   панели;
/// - смена раскладки пишет Settings.workspaceJson (отложенная запись);
/// - восстановление: снимок из workspaceJson открывает две панели
///   на сохранённых позициях;
/// - узкий экран (600): кнопок раскладки в шапке нет, панель одна.
///
/// Запуск: STUDYBIBLE_DATA=~/StudyBible-data flutter test
/// test/split_panes_test.dart — читалке нужен настоящий russyn.sb,
/// без каталога данных тесты пропускаются.
///
/// Реальные вызовы моста (модуль, конверсия) идут через
/// `tester.runAsync` — в зоне FakeAsync они не выполняются.
library;

import 'dart:io';

import 'package:flutter/material.dart';
import 'package:flutter/rendering.dart';
import 'package:flutter/services.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/data.dart';
import 'package:studybible/native_bridge_io.dart';
import 'package:studybible/reader/page_swipe.dart';
import 'package:studybible/screens/reading_screen.dart';
import 'package:studybible/state.dart';
import 'package:studybible/theme.dart';
import 'package:studybible/workspace/workspace_model.dart';
import 'package:studybible/workspace/reader_workspace.dart';

bool _hasSb() {
  final dir = Platform.environment['STUDYBIBLE_DATA'];
  if (dir == null) return false;
  return ['sb', 'sbz'].any(
    (ext) => File(
      '$dir${Platform.pathSeparator}modules${Platform.pathSeparator}russyn.$ext',
    ).existsSync(),
  );
}

/// Настройки + скан модулей + читалка GEN 1 в окне [size]
/// (логические пиксели). Возвращается после реальной загрузки главы.
Future<void> _bootReader(WidgetTester tester, Size size) async {
  tester.view.devicePixelRatio = 1.0;
  tester.view.physicalSize = size;
  addTearDown(tester.view.resetDevicePixelRatio);
  addTearDown(tester.view.resetPhysicalSize);
  addTearDown(() async {
    await tester.pumpWidget(const SizedBox.shrink());
    await tester.pump();
  });
  await tester.runAsync(() async {
    await settings.load();
    await rescanModules();
    settings.update(() => settings.workspaceJson = null);
    await tester.pumpWidget(
      MaterialApp(
        theme: buildThemeData(AppTheme.light),
        home: const ReadingScreen(
          bookCode: 'GEN',
          chapter: 1,
          moduleId: 'russyn',
        ),
      ),
    );
    // Глава грузится через мост — ждём реального времени.
    await Future.delayed(const Duration(milliseconds: 1500));
  });
  // Маршрут поднят в реальном времени — догоняем кадрами fake-time.
  for (var i = 0; i < 15; i++) {
    await tester.pump(const Duration(milliseconds: 100));
  }
}

/// Reader at [book] [chapter] (russyn) with a saved two-pane workspace
/// whose second pane is linked KJV (eng versification) at GEN 1.
Future<void> _bootLinkedKjv(
  WidgetTester tester,
  Size size, {
  String book = 'PSA',
  int chapter = 22,
  int? verse,
  int activePane = 0,
  double topInset = 0,
  LayoutMode layoutMode = LayoutMode.paragraphs,
}) async {
  tester.view.devicePixelRatio = 1.0;
  tester.view.physicalSize = size;
  tester.view.padding = FakeViewPadding(top: topInset);
  addTearDown(tester.view.resetPadding);
  addTearDown(tester.view.resetDevicePixelRatio);
  addTearDown(tester.view.resetPhysicalSize);
  addTearDown(() async {
    await tester.pumpWidget(const SizedBox.shrink());
    await tester.pump();
  });
  final saved = WorkspaceConfig(
    layout: const WorkspaceLayoutSpec.splitHorizontal(),
    activePane: activePane,
    panes: [
      PaneConfig(
        id: 'reader',
        type: PaneType.reader,
        source: 'russyn',
        linkGroup: 'main',
      ),
      PaneConfig(
        id: 'pane-1',
        type: PaneType.reader,
        source: 'eng-kjv2006',
        linkGroup: 'main',
        book: 'GEN',
        chapter: 1,
      ),
    ],
  );
  await tester.runAsync(() async {
    await settings.load();
    await rescanModules();
    settings.update(() {
      settings.workspaceJson = encodeWorkspace(saved);
      settings.layoutMode = layoutMode;
      settings.readerMode = ReaderMode.reading;
    });
    for (var i = 0; i < 100; i++) {
      await Future<void>.delayed(const Duration(milliseconds: 20));
      if ((await bridgeSettingsLoad())?.contains('eng-kjv2006') ?? false) break;
    }
    await tester.pumpWidget(
      MaterialApp(
        theme: buildThemeData(AppTheme.light),
        home: ReadingScreen(
          bookCode: book,
          chapter: chapter,
          moduleId: 'russyn',
          verse: verse,
        ),
      ),
    );
    await Future.delayed(const Duration(milliseconds: 1500));
  });
  for (var i = 0; i < 15; i++) {
    await tester.pump(const Duration(milliseconds: 100));
  }
}

/// Cross-module sync chains several bridge calls (module load, verse
/// conversion, chapter load); fake time advances them only between
/// real-time waits, so give it several rounds.
Future<void> _settleSync(WidgetTester tester) async {
  for (var i = 0; i < 4; i++) {
    await _settle(tester, 700);
  }
}

/// Догнать асинхронные загрузки (мост) и кадры пересборки.
Future<void> _settle(WidgetTester tester, [int ms = 700]) async {
  await tester.runAsync(() => Future.delayed(Duration(milliseconds: ms)));
  for (var i = 0; i < 8; i++) {
    await tester.pump(const Duration(milliseconds: 100));
  }
}

/// Тела чтения: byType не годится — в приложении тип параметризован
/// (ReaderPageSwipe<(String, int, String?)>), сравнение runtimeType
/// строгое.
Finder _bodies() => find.byWidgetPredicate((w) => w is ReaderPageSwipe);

Finder _paneList(int index) => find
    .descendant(of: _bodies().at(index), matching: find.byType(ListView))
    .first;

ScrollController _paneScroll(WidgetTester tester, int index) =>
    tester.widget<ListView>(_paneList(index)).controller!;

/// Read the displayed verse markers, independently of the sync controller.
int? _readingVerse(WidgetTester tester, int index) {
  final bounds = tester.getRect(_paneList(index));
  final probe = bounds.top + bounds.height * 0.15;
  int? above, below;
  var aboveY = -double.infinity;
  var belowY = double.infinity;
  void visit(InlineSpan span) {
    if (span is! TextSpan) return;
    final number = RegExp(r' (\d+)\s*$').firstMatch(span.text ?? '');
    for (final child in span.children ?? const <InlineSpan>[]) {
      if (number != null &&
          child is WidgetSpan &&
          child.child.key is GlobalKey) {
        final key = child.child.key! as GlobalKey;
        final box = key.currentContext?.findRenderObject();
        if (box is RenderBox && box.attached && box.hasSize) {
          final verse = int.parse(number.group(1)!);
          final y = box.localToGlobal(Offset.zero).dy;
          if (y <= probe && y >= aboveY) {
            aboveY = y;
            above = verse;
          } else if (y > probe && y < belowY) {
            belowY = y;
            below = verse;
          }
        }
      }
      visit(child);
    }
  }

  for (final text in tester.widgetList<RichText>(
    find.descendant(of: _paneList(index), matching: find.byType(RichText)),
  )) {
    visit(text.text);
  }
  return above ?? below;
}

double? _markerY(WidgetTester tester, int index, int verse) {
  double? result;
  void visit(InlineSpan span) {
    if (span is! TextSpan) return;
    final number = RegExp(r' (\d+)\s*$').firstMatch(span.text ?? '');
    for (final child in span.children ?? const <InlineSpan>[]) {
      if (number != null &&
          int.parse(number.group(1)!) == verse &&
          child is WidgetSpan &&
          child.child.key is GlobalKey) {
        final key = child.child.key! as GlobalKey;
        final box = key.currentContext?.findRenderObject();
        if (box is RenderBox && box.attached && box.hasSize) {
          result = box.localToGlobal(Offset.zero).dy;
        }
      }
      visit(child);
    }
  }

  for (final text in tester.widgetList<RichText>(
    find.descendant(of: _paneList(index), matching: find.byType(RichText)),
  )) {
    visit(text.text);
  }
  return result;
}

({int chapter, int verse})? _bookReadingPosition(
  WidgetTester tester,
  int index,
) {
  final bounds = tester.getRect(_paneList(index));
  final probe = bounds.top + bounds.height * 0.15;
  ({int chapter, int verse})? result;
  var bestY = -double.infinity;
  void visit(InlineSpan span) {
    if (span is! TextSpan) return;
    final number = RegExp(r' (\d+)\s*$').firstMatch(span.text ?? '');
    for (final child in span.children ?? const <InlineSpan>[]) {
      if (number != null &&
          child is WidgetSpan &&
          child.child.key is GlobalKey) {
        final key = child.child.key! as GlobalKey;
        final context = key.currentContext;
        final box = context?.findRenderObject();
        if (context != null && box is RenderBox && box.attached) {
          final y = box.localToGlobal(Offset.zero).dy;
          if (y <= probe && y > bestY) {
            int? chapter;
            context.visitAncestorElements((element) {
              final w = element.widget;
              if (w is Column && w.children.isNotEmpty) {
                var heading = w.children.first;
                if (heading is Padding && heading.child != null) {
                  heading = heading.child!;
                }
                if (heading is Text) {
                  final match = RegExp(r'^(?:Глава|Chapter) (\d+)$')
                      .firstMatch(heading.data ?? '');
                  if (match != null) {
                    chapter = int.parse(match.group(1)!);
                    return false;
                  }
                }
              }
              return true;
            });
            if (chapter != null) {
              bestY = y;
              result = (chapter: chapter!, verse: int.parse(number.group(1)!));
            }
          }
        }
      }
      visit(child);
    }
  }

  for (final text in tester.widgetList<RichText>(
    find.descendant(of: _paneList(index), matching: find.byType(RichText)),
  )) {
    visit(text.text);
  }
  return result;
}

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();
  final hasSb = _hasSb();

  // Раскладка не должна перетекать между тестами: temp-база настроек
  // общая, снимок рабочего места пишется отложенно (800 мс).
  tearDown(() async {
    settings.update(() {
      settings.layoutMode = LayoutMode.paragraphs;
      settings.readerMode = ReaderMode.reading;
    });
    if (settings.workspaceJson == null) return;
    settings.update(() => settings.workspaceJson = null);
    for (var i = 0; i < 100; i++) {
      await Future<void>.delayed(const Duration(milliseconds: 20));
      final raw = await bridgeSettingsLoad();
      // Снимок лежит в блобе настроек экранированной строкой:
      // "workspace":"{\"version\":1,...".
      if (raw == null || !raw.contains('"workspace":"{')) break;
    }
  });

  for (final width in [390.0, 1400.0]) {
    testWidgets('audit: incoming link wins over saved right focus at $width', (
      tester,
    ) async {
      await _bootLinkedKjv(
        tester,
        Size(width, 900),
        book: 'JHN',
        chapter: 3,
        verse: 16,
        activePane: 1,
      );
      await _settleSync(tester);
      final dynamic screen = tester.state(find.byType(ReadingScreen));
      expect(screen.activePane, 0);
      if (width < 700) {
        await tester.tap(find.textContaining('King James'));
        await _settleSync(tester);
        final text = tester
            .widgetList<RichText>(
              find.descendant(
                of: _paneList(0),
                matching: find.byType(RichText),
              ),
            )
            .map((w) => w.text.toPlainText())
            .join(' ');
        expect(text, contains('world'));
        expect(text, isNot(contains('greater light')));
      }
    }, skip: !hasSb);
  }

  testWidgets('audit: new verse request survives async chapter completion', (
    tester,
  ) async {
    await _bootLinkedKjv(
      tester,
      const Size(1400, 900),
      book: 'JHN',
      chapter: 3,
      verse: 16,
    );
    final dynamic screen = tester.state(find.byType(ReadingScreen));
    final List<ReaderPaneController> controllers = screen.panes;
    controllers.first.applyLocation(
      Location.verse(moduleId: 'russyn', book: 'GEN', chapter: 1, verse: 30),
    );
    await _settleSync(tester);
    final y = _markerY(tester, 0, 30);
    final bounds = tester.getRect(_paneList(0));
    expect(y, isNotNull);
    expect(y!, inInclusiveRange(bounds.top, bounds.bottom));
  }, skip: !hasSb);

  testWidgets('audit: exact verse stays inside an inset split viewport', (
    tester,
  ) async {
    await _bootLinkedKjv(
      tester,
      const Size(1000, 600),
      book: 'JHN',
      chapter: 3,
      verse: 16,
      topInset: 80,
    );
    final y = _markerY(tester, 0, 16);
    final bounds = tester.getRect(_paneList(0));
    expect(y, isNotNull);
    expect(y!, greaterThanOrEqualTo(bounds.top));
    expect(y, lessThan(bounds.bottom));
  }, skip: !hasSb);

  testWidgets('audit: book feed follows while the source drag is held', (
    tester,
  ) async {
    await _bootLinkedKjv(
      tester,
      const Size(1000, 600),
      book: 'GEN',
      chapter: 1,
      verse: 1,
      layoutMode: LayoutMode.book,
    );
    await _settleSync(tester);
    final source = _paneScroll(tester, 0);
    final peer = _paneScroll(tester, 1);
    final before = peer.offset;
    final drag = await tester.startGesture(tester.getCenter(_paneList(0)));
    await drag.moveBy(const Offset(0, -24));
    for (var i = 0; i < 25; i++) {
      await drag.moveBy(const Offset(0, -12));
      await tester.pump(const Duration(milliseconds: 16));
      await tester.runAsync(
        () => Future<void>.delayed(const Duration(milliseconds: 20)),
      );
      await tester.pump(const Duration(milliseconds: 16));
    }
    expect(source.offset, greaterThan(200));
    expect(peer.offset, greaterThan(before + 100));
    expect(_readingVerse(tester, 1), _readingVerse(tester, 0));
    await drag.up();
    await _settleSync(tester);
  }, skip: !hasSb);

  testWidgets('audit: book feed maps and saves the visible chapter', (
    tester,
  ) async {
    await _bootLinkedKjv(
      tester,
      const Size(1000, 600),
      book: 'GEN',
      chapter: 1,
      verse: 1,
      layoutMode: LayoutMode.book,
    );
    await _settleSync(tester);
    final source = _paneScroll(tester, 0);
    for (var i = 0; i < 20; i++) {
      source.jumpTo(
        (source.offset + 350).clamp(0.0, source.position.maxScrollExtent),
      );
      await tester.pump(const Duration(milliseconds: 100));
      await _settle(tester, 80);
      if ((_bookReadingPosition(tester, 0)?.chapter ?? 0) >= 2) break;
    }
    await _settleSync(tester);
    final sourcePosition = _bookReadingPosition(tester, 0);
    expect(sourcePosition, isNotNull);
    expect(sourcePosition!.chapter, greaterThanOrEqualTo(2));
    expect(_bookReadingPosition(tester, 1), sourcePosition);
    await tester.pump(const Duration(milliseconds: 900));
    final saved = decodeWorkspace(settings.workspaceJson!)!;
    expect(saved.panes[0].chapter, sourcePosition.chapter);
    expect(saved.panes[0].verse, sourcePosition.verse);
  }, skip: !hasSb);

  for (final width in [390.0, 1400.0]) {
    testWidgets('audit: each pane shows translation and passage at $width', (
      tester,
    ) async {
      tester.platformDispatcher.textScaleFactorTestValue = 1.4;
      addTearDown(tester.platformDispatcher.clearTextScaleFactorTestValue);
      await _bootLinkedKjv(
        tester,
        Size(width, 900),
        book: 'JHN',
        chapter: 3,
        verse: 16,
      );
      await _settleSync(tester);
      for (var i = 0; i < 2; i++) {
        final label = find.byKey(ValueKey('pane-label-$i'));
        expect(label, findsOneWidget);
        final passage = find.descendant(of: label, matching: find.text('Ин 3'));
        expect(passage, findsOneWidget);
        final paragraph = tester.renderObject<RenderParagraph>(
          find.descendant(of: passage, matching: find.byType(RichText)),
        );
        expect(paragraph.didExceedMaxLines, isFalse);
        expect(
          tester.getRect(passage).right,
          lessThanOrEqualTo(tester.getRect(_bodies().first).right + width),
        );
      }
      expect(
        find.descendant(
          of: find.byKey(const ValueKey('pane-label-1')),
          matching: find.textContaining('King James'),
        ),
        findsOneWidget,
      );
    }, skip: !hasSb);
  }

  testWidgets('audit: opening two panes keeps the reference verse visible', (
    tester,
  ) async {
    await _bootReader(tester, const Size(1000, 700));
    final dynamic screen = tester.state(find.byType(ReadingScreen));
    final List<ReaderPaneController> controllers = screen.panes;
    controllers.first.applyLocation(
      Location.verse(moduleId: 'russyn', book: 'GEN', chapter: 1, verse: 30),
    );
    await _settleSync(tester);
    final before = _readingVerse(tester, 0);
    expect(before, isNotNull);
    // Reveal the hidden top bar with a margin tap, then open the second pane.
    await tester.tapAt(const Offset(10, 400));
    for (var i = 0; i < 6; i++) {
      await tester.pump(const Duration(milliseconds: 100));
    }
    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settleSync(tester);
    await _settleSync(tester);
    // Reflow may move the line by a verse, never back into the chapter.
    final after = _readingVerse(tester, 0);
    expect(after, isNotNull);
    expect((after! - before!).abs(), lessThanOrEqualTo(1));
    final peer = _readingVerse(tester, 1);
    expect(peer, isNotNull);
    expect((peer! - after).abs(), lessThanOrEqualTo(1));
  }, skip: !hasSb);

  testWidgets('широкий экран: включение — две панели, выключение — одна', (
    tester,
  ) async {
    await _bootReader(tester, const Size(1400, 1000));
    expect(_bodies(), findsOneWidget);
    expect(find.text('Глава 1'), findsOneWidget);

    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester);
    // Вторая панель стартует с позиции первой.
    expect(_bodies(), findsNWidgets(2));
    expect(find.text('Глава 1'), findsNWidgets(2));

    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester, 300);
    expect(_bodies(), findsOneWidget);
    expect(find.text('Глава 1'), findsOneWidget);
  }, skip: !hasSb);

  testWidgets('взаимная синхронизация: GEN 3 в активной — вторая следует', (
    tester,
  ) async {
    await _bootReader(tester, const Size(1400, 1000));
    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester);

    // Стрелки листают активную (первую) панель: GEN 1 → 2 → 3;
    // связанная панель ходит за ней.
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settle(tester);
    expect(find.text('Глава 2'), findsNWidgets(2));

    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settle(tester);
    expect(find.text('Глава 3'), findsNWidgets(2));
  }, skip: !hasSb);

  testWidgets(
    'linked scrolling follows a held drag, including intra-verse motion',
    (tester) async {
      await _bootReader(tester, const Size(1000, 600));
      await tester.tap(find.byIcon(Icons.splitscreen));
      await tester.pump();
      await _settle(tester);
      final source = _paneScroll(tester, 0);
      final peer = _paneScroll(tester, 1);
      final drag = await tester.startGesture(tester.getCenter(_paneList(0)));
      await drag.moveBy(const Offset(0, -24));
      await tester.pump(const Duration(milliseconds: 16));
      for (var i = 0; i < 12; i++) {
        await drag.moveBy(const Offset(0, -8));
        await tester.pump(const Duration(milliseconds: 16));
      }
      // The finger is still down. A trailing debounce must not pass this.
      expect(source.offset, greaterThan(60));
      expect(peer.offset, greaterThan(40));
      expect((peer.offset - source.offset).abs(), lessThan(20));
      final before = peer.offset;
      for (var i = 0; i < 4; i++) {
        await drag.moveBy(const Offset(0, -2));
        await tester.pump(const Duration(milliseconds: 16));
      }
      expect(peer.offset, greaterThan(before + 2));
      await drag.up();
      await tester.pump();
      await _settle(tester);
    },
    skip: !hasSb,
  );

  testWidgets('a following pane can immediately become the scroll leader', (
    tester,
  ) async {
    await _bootReader(tester, const Size(1000, 600));
    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester);
    final first = _paneScroll(tester, 0);
    final second = _paneScroll(tester, 1);
    final drag = await tester.startGesture(tester.getCenter(_paneList(0)));
    await drag.moveBy(const Offset(0, -24));
    for (var i = 0; i < 10; i++) {
      await drag.moveBy(const Offset(0, -8));
      await tester.pump(const Duration(milliseconds: 16));
    }
    await drag.up();
    await tester.pump(const Duration(milliseconds: 16));
    final before = first.offset;
    final reverse = await tester.startGesture(tester.getCenter(_paneList(1)));
    await reverse.moveBy(const Offset(0, -24));
    for (var i = 0; i < 10; i++) {
      await reverse.moveBy(const Offset(0, -8));
      await tester.pump(const Duration(milliseconds: 16));
    }
    expect(second.offset, greaterThan(40));
    expect(first.offset, greaterThan(before + 30));
    expect((first.offset - second.offset).abs(), lessThan(20));
    await reverse.up();
    await tester.pump();
    await _settle(tester);
  }, skip: !hasSb);

  testWidgets(
    'unequal translations follow the visible verse during a held drag',
    (tester) async {
      await _bootLinkedKjv(
        tester,
        const Size(1000, 600),
        book: 'GEN',
        chapter: 1,
      );
      final source = _paneScroll(tester, 0);
      final peer = _paneScroll(tester, 1);
      final drag = await tester.startGesture(tester.getCenter(_paneList(0)));
      await drag.moveBy(const Offset(0, -24));
      for (var i = 0; i < 25; i++) {
        await drag.moveBy(const Offset(0, -12));
        await tester.pump(const Duration(milliseconds: 16));
        await tester.runAsync(
          () => Future<void>.delayed(const Duration(milliseconds: 20)),
        );
        await tester.pump(const Duration(milliseconds: 16));
      }
      expect(source.offset, greaterThan(200));
      expect(peer.offset, greaterThan(100));
      expect(_readingVerse(tester, 0), isNotNull);
      expect(_readingVerse(tester, 1), _readingVerse(tester, 0));
      await drag.up();
      await tester.pump();
      await _settle(tester);
    },
    skip: !hasSb,
  );

  testWidgets('unlink during a held drag stops peer motion immediately', (
    tester,
  ) async {
    await _bootReader(tester, const Size(1000, 600));
    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester);
    final peer = _paneScroll(tester, 1);
    final drag = await tester.startGesture(tester.getCenter(_paneList(0)));
    await drag.moveBy(const Offset(0, -24));
    for (var i = 0; i < 10; i++) {
      await drag.moveBy(const Offset(0, -8));
      await tester.pump(const Duration(milliseconds: 16));
    }
    await tester.tap(find.byIcon(Icons.link).last);
    await tester.pump();
    final stopped = peer.offset;
    for (var i = 0; i < 15; i++) {
      await drag.moveBy(const Offset(0, -8));
      await tester.pump(const Duration(milliseconds: 16));
    }
    expect(peer.offset, stopped);
    await drag.up();
    await _settle(tester);
    expect(peer.offset, stopped);
  }, skip: !hasSb);

  testWidgets('linked scrolling reaches the end of the final verse', (
    tester,
  ) async {
    await _bootReader(tester, const Size(1000, 600));
    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester);
    final source = _paneScroll(tester, 0);
    final peer = _paneScroll(tester, 1);
    source.jumpTo(source.position.maxScrollExtent);
    for (var i = 0; i < 80; i++) {
      await tester.pump(const Duration(milliseconds: 16));
    }
    expect(source.offset, closeTo(source.position.maxScrollExtent, 1));
    expect(peer.offset, closeTo(peer.position.maxScrollExtent, 1));
    await _settle(tester);
  }, skip: !hasSb);

  testWidgets('the peer follows while a fling is still moving', (tester) async {
    await _bootReader(tester, const Size(1000, 600));
    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester);
    final source = _paneScroll(tester, 0);
    final peer = _paneScroll(tester, 1);
    await tester.fling(_paneList(0), const Offset(0, -100), 800);
    await tester.pump(const Duration(milliseconds: 32));
    expect(source.position.isScrollingNotifier.value, isTrue);
    final before = peer.offset;
    await tester.pump(const Duration(milliseconds: 32));
    await tester.pump(const Duration(milliseconds: 32));
    expect(peer.offset, greaterThan(before + 10));
    expect((peer.offset - source.offset).abs(), lessThan(20));
    await _settle(tester);
  }, skip: !hasSb);

  testWidgets('closing the peer cancels outstanding scroll-follow work', (
    tester,
  ) async {
    await _bootLinkedKjv(
      tester,
      const Size(1000, 600),
      book: 'GEN',
      chapter: 1,
    );
    final toggle = tester
        .widget<IconButton>(find.widgetWithIcon(IconButton, Icons.splitscreen))
        .onPressed!;
    final drag = await tester.startGesture(tester.getCenter(_paneList(0)));
    await drag.moveBy(const Offset(0, -180));
    await tester.pump(const Duration(milliseconds: 16));
    // Invoke the existing close entry while native mapping may still await;
    // the floating chrome was hidden by the scroll.
    toggle();
    await tester.pump();
    await drag.up();
    await _settleSync(tester);
    expect(_bodies(), findsOneWidget);
    expect(tester.takeException(), isNull);
  }, skip: !hasSb);

  testWidgets('отвязанная панель за навигацией не следует', (tester) async {
    await _bootReader(tester, const Size(1400, 1000));
    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester);
    // Кнопка связи в шапке второй панели — отвязать (обе привязаны,
    // вторая по порядку — последняя).
    await tester.tap(find.byIcon(Icons.link).last);
    await tester.pump();
    await _settle(tester, 200);
    // Linking belongs to the pair: both headers show it as unlinked.
    expect(find.byIcon(Icons.link_off), findsNWidgets(2));

    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settle(tester);
    expect(find.text('Глава 2'), findsOneWidget);
    expect(find.text('Глава 1'), findsOneWidget);
  }, skip: !hasSb);

  testWidgets('тап по панели переводит фокус: клавиши листают её', (
    tester,
  ) async {
    await _bootReader(tester, const Size(1400, 1000));
    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    await _settle(tester);
    // Отвязать вторую панель кнопкой в её шапке.
    await tester.tap(find.byIcon(Icons.link).last);
    await tester.pump();
    await _settle(tester, 200);

    // Тап по тексту второй панели (середина правой половины) — фокус
    // переходит на неё; стрелка листает теперь её, первая на месте.
    await tester.tapAt(const Offset(1050, 500));
    await tester.pump();
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settle(tester);
    expect(find.text('Глава 2'), findsOneWidget);
    expect(find.text('Глава 1'), findsOneWidget);
  }, skip: !hasSb);

  testWidgets('пресет «Сравнение»: две панели, обе связаны', (tester) async {
    await _bootReader(tester, const Size(1400, 1000));
    // Кнопка «Раскладка» верхней панели → лист пресетов.
    await tester.tap(find.byIcon(Icons.dashboard_customize));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 300));
    await tester.tap(find.text('Сравнение'));
    await tester.pump();
    await _settle(tester);

    // Две панели, обе привязаны: в обеих шапках кнопка link.
    expect(_bodies(), findsNWidgets(2));
    expect(find.byIcon(Icons.link), findsNWidgets(2));

    // Связанные панели ходят за навигацией активной.
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settle(tester);
    expect(find.text('Глава 2'), findsNWidgets(2));
  }, skip: !hasSb);

  testWidgets('Comparison rejects a remembered commentary as translation', (
    tester,
  ) async {
    await _bootReader(tester, const Size(1400, 1000));
    expect(installedModules.containsKey('comm-henry'), isTrue);
    workspace.go(
      const Location.verse(
        moduleId: 'russyn',
        book: 'GEN',
        chapter: 1,
        pane: {'cmp': 'comm-henry'},
      ),
    );
    await _settle(tester);
    await tester.tap(find.byIcon(Icons.dashboard_customize));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 300));
    await tester.tap(find.text('Сравнение'));
    await tester.pump();
    await _settle(tester);
    expect(_bodies(), findsNWidgets(2));
    final saved = decodeWorkspace(settings.workspaceJson!);
    final second = saved!.panes[1].source;
    expect(second, isNot('comm-henry'));
    final doc = await tester.runAsync(() => loadModule(second));
    expect(doc!.kind, anyOf('', 'bible'));
  }, skip: !hasSb);

  testWidgets('узкий экран: кнопки раскладки нет, пункт есть в «Слоях»', (
    tester,
  ) async {
    await _bootReader(tester, const Size(600, 1000));
    expect(_bodies(), findsOneWidget);
    expect(find.byIcon(Icons.dashboard_customize), findsNothing);

    // Кнопка «Слои» нижней панели — лист с пунктом «Раскладка».
    await tester.tap(find.text('Слои'));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 300));
    expect(find.text('Раскладка'), findsOneWidget);

    // Пункт открывает лист пресетов; закрываем тапом мимо листа.
    await tester.tap(find.text('Раскладка'));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 300));
    expect(find.text('Сравнение'), findsOneWidget);
    await tester.tapAt(const Offset(300, 50));
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 300));
    expect(_bodies(), findsOneWidget);
    await _settle(tester);
  }, skip: !hasSb);

  testWidgets('смена раскладки пишет workspaceJson (отложенная запись)', (
    tester,
  ) async {
    await _bootReader(tester, const Size(1400, 1000));
    // Начисто: запись от старых прогонов не должна путать.
    settings.update(() => settings.workspaceJson = null);

    await tester.tap(find.byIcon(Icons.splitscreen));
    await tester.pump();
    // Дебаунс записи — 800 мс: дотягиваем fake-время до срабатывания.
    await tester.pump(const Duration(milliseconds: 900));

    expect(settings.workspaceJson, isNotNull);
    final ws = decodeWorkspace(settings.workspaceJson!);
    expect(ws, isNotNull);
    expect(ws!.panes.length, 2);
    expect(ws.layout.type, WorkspaceLayoutType.splitHorizontal);
    expect(ws.panes.every((p) => p.source == 'russyn'), isTrue);
    expect(ws.panes.first.linkGroup, 'main');
    await _settle(tester);
  }, skip: !hasSb);

  testWidgets('linked panes follow versification mapping (rsc -> eng)', (
    tester,
  ) async {
    await _bootLinkedKjv(tester, const Size(1400, 1000));
    expect(_bodies(), findsNWidgets(2));
    // Russian Synodal PSA 23 = KJV PSA 24 (rsc 23:1 -> eng 24:1).
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settleSync(tester);
    expect(find.text('Глава 23'), findsOneWidget);
    expect(find.text('Глава 24'), findsOneWidget);
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowLeft);
    await _settleSync(tester);
    expect(find.text('Глава 22'), findsOneWidget);
    expect(find.text('Глава 23'), findsOneWidget);
  }, skip: !hasSb);

  testWidgets('rapid navigation: the latest jump wins in the peer', (
    tester,
  ) async {
    await _bootLinkedKjv(tester, const Size(1400, 1000));
    for (var i = 0; i < 3; i++) {
      await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
      await tester.pump();
    }
    await _settleSync(tester);
    expect(find.text('Глава 25'), findsOneWidget);
    expect(find.text('Глава 26'), findsOneWidget);
  }, skip: !hasSb);

  testWidgets('rejoin aligns the joining pane; the reference stays', (
    tester,
  ) async {
    await _bootLinkedKjv(tester, const Size(1400, 1000));
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settleSync(tester);
    // Unlink, then move only the left (russyn) pane: PSA 23 -> 25.
    await tester.tap(find.byIcon(Icons.link).first);
    await tester.pump();
    await _settle(tester, 200);
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await tester.sendKeyEvent(LogicalKeyboardKey.arrowRight);
    await _settleSync(tester);
    expect(find.text('Глава 25'), findsOneWidget);
    expect(find.text('Глава 24'), findsOneWidget);
    // The right pane joins: it moves to KJV PSA 26, the left stays.
    await tester.tap(find.byIcon(Icons.link_off).last);
    await tester.pump();
    await _settleSync(tester);
    expect(find.byIcon(Icons.link), findsNWidgets(2));
    expect(find.text('Глава 25'), findsOneWidget);
    expect(find.text('Глава 26'), findsOneWidget);
  }, skip: !hasSb);

  testWidgets('link state of the pair is saved with the workspace', (
    tester,
  ) async {
    await _bootLinkedKjv(tester, const Size(1400, 1000));
    await tester.tap(find.byIcon(Icons.link).first);
    await tester.pump();
    await tester.pump(const Duration(milliseconds: 900));
    final ws = decodeWorkspace(settings.workspaceJson!);
    expect(ws!.panes.length, 2);
    expect(ws.panes.every((p) => p.linkGroup == null), isTrue);
    await _settle(tester);
  }, skip: !hasSb);

  testWidgets('compact: one visible pane with a selector, both kept', (
    tester,
  ) async {
    await _bootLinkedKjv(tester, const Size(600, 1000));
    expect(_bodies(), findsOneWidget);
    expect(find.byType(SegmentedButton<int>), findsOneWidget);
    expect(find.text('Глава 22'), findsOneWidget);
    // Show the KJV pane: it is linked, so it opens at the mapped PSA 23.
    await tester.tap(find.textContaining('King James'));
    await tester.pump();
    await _settleSync(tester);
    expect(_bodies(), findsOneWidget);
    expect(find.text('Глава 23'), findsOneWidget);
    expect(find.text('Глава 22'), findsNothing);
  }, skip: !hasSb);

  testWidgets('восстановление: две панели из сохранённого снимка', (
    tester,
  ) async {
    tester.view.devicePixelRatio = 1.0;
    tester.view.physicalSize = const Size(1400, 1000);
    addTearDown(tester.view.resetDevicePixelRatio);
    addTearDown(tester.view.resetPhysicalSize);
    final saved = WorkspaceConfig(
      layout: const WorkspaceLayoutSpec.splitHorizontal(ratio: 0.6),
      activePane: 0,
      panes: [
        PaneConfig(
          id: 'reader',
          type: PaneType.reader,
          source: 'russyn',
          linkGroup: 'main',
          book: 'GEN',
          chapter: 1,
        ),
        PaneConfig(
          id: 'pane-1',
          type: PaneType.reader,
          source: 'russyn',
          book: 'GEN',
          chapter: 2,
        ),
      ],
    );
    await tester.runAsync(() async {
      await settings.load();
      await rescanModules();
      settings.update(() => settings.workspaceJson = encodeWorkspace(saved));
      // Дождаться записи в temp-базу: settings.load() читалки берёт
      // снимок оттуда же, откуда его видит следующий запуск. Снимок
      // лежит в блобе экранированной строкой.
      var written = false;
      for (var i = 0; i < 100 && !written; i++) {
        await Future<void>.delayed(const Duration(milliseconds: 20));
        written =
            (await bridgeSettingsLoad())?.contains('"workspace":"{') ?? false;
      }
      expect(written, isTrue, reason: 'workspace не записался в UserData');
      await tester.pumpWidget(
        MaterialApp(
          theme: buildThemeData(AppTheme.light),
          home: const ReadingScreen(
            bookCode: 'GEN',
            chapter: 1,
            moduleId: 'russyn',
          ),
        ),
      );
      await Future.delayed(const Duration(milliseconds: 1500));
    });
    for (var i = 0; i < 15; i++) {
      await tester.pump(const Duration(milliseconds: 100));
    }

    // Две панели на сохранённых позициях: GEN 1 и GEN 2 — хотя
    // читалку открыли с аргументами GEN 1.
    expect(_bodies(), findsNWidgets(2));
    expect(find.text('Глава 1'), findsOneWidget);
    expect(find.text('Глава 2'), findsOneWidget);
  }, skip: !hasSb);
}
