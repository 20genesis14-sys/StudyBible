import 'package:flutter/material.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/screens/reading_screen.dart';
import 'package:studybible/data.dart';
import 'package:studybible/state.dart';
import 'package:studybible/workspace/reader_workspace.dart';
import '../back_navigation/helpers.dart';

Future<void> frames(WidgetTester tester, int n) async {
  for (var i = 0; i < n; i++) {
    await tester.runAsync(() => Future.delayed(const Duration(milliseconds: 100)));
    await tester.pump(const Duration(milliseconds: 100));
  }
}

void main() {
  testWidgets('review real int_en: 2JN 1 peek must show 3JN 1', (tester) async {
    await bootWithReader(tester);
    await frames(tester, 5);
    final pane = tester.widget<ReaderLine>(find.byType(ReaderLine).first).pane;
    await tester.runAsync(() async {
      final module = await loadModule('int_en');
      await module.ensureChapter('2JN', 1);
      await module.ensureChapter('3JN', 1);
    });
    settings.update(() {
      settings.layoutMode = LayoutMode.versePerLine;
      settings.interlinearMode = InterlinearMode.contextual;
    });
    pane.applyLocation(Location.verse(moduleId: 'int_en', book: '2JN', chapter: 1, verse: 0, pane: {'interleaved': false}));
    await frames(tester, 10);
    expect(find.text('κυρίᾳ'), findsWidgets);
    final gesture = await tester.startGesture(tester.getCenter(find.byType(ReadingScreen)));
    await gesture.moveBy(const Offset(-160, 0));
    for (var i = 0; i < 10; i++) {
      await frames(tester, 1);
      await gesture.moveBy(Offset(i.isEven ? 2 : -2, 0));
    }
    debugPrint('REVIEW REAL PAIRS: 2JN lady=${find.text('κυρίᾳ').evaluate().length}, 3JN Gaius=${find.text('Γαίῳ').evaluate().length}');
    expect(find.text('Γαίῳ'), findsWidgets, reason: '3JN 1 must not reuse the P:1 recipe of 2JN 1');
    await gesture.up();
  });

  testWidgets('review real data: comparison against a module lacking the book must settle', (tester) async {
    tester.view.physicalSize = const Size(1600, 1000);
    tester.view.devicePixelRatio = 1.0;
    addTearDown(tester.view.reset);
    await bootWithReader(tester);
    await frames(tester, 5);
    final pane = tester.widget<ReaderLine>(find.byType(ReaderLine).first).pane;
    await tester.runAsync(() => loadModule('ugnt'));
    settings.update(() => settings.interleavedModules = 'ugnt');
    pane.applyLocation(Location.verse(moduleId: 'russyn', book: 'GEN', chapter: 1, verse: 0, pane: {'interleaved': true, 'cmps': 'ugnt'}));
    await frames(tester, 15);
    var rebuilds = 0;
    pane.addListener(() => rebuilds++);
    await frames(tester, 10);
    debugPrint('REVIEW REAL NULL LOAD: ugnt GEN 1 rebuilds over 10 idle frames=$rebuilds');
    expect(rebuilds, 0, reason: 'UGNT has no GEN; comparison must not keep reloading it');
  });

  testWidgets('review real data: pins follow navigation and disappear on dispose', (tester) async {
    await bootWithReader(tester);
    await frames(tester, 5);
    final pane = tester.widget<ReaderLine>(find.byType(ReaderLine).first).pane;
    final module = await tester.runAsync(() => loadModule('russyn'));
    pane.applyLocation(Location.verse(moduleId: 'russyn', book: 'GEN', chapter: 2, verse: 0, pane: {'interleaved': false}));
    await frames(tester, 10);
    for (var i = 0; i < 10; i++) {
      pane.rebuild();
      await tester.pump();
    }
    await tester.runAsync(() async {
      for (var i = 3; i <= 50; i++) {
        await module!.ensureChapter('GEN', i);
      }
      for (var i = 1; i <= 40; i++) {
        await module!.ensureChapter('EXO', i);
      }
    });
    expect(module!.chapter('GEN', 1), isNull, reason: 'previous chapter must be unpinned');
    expect(module.chapter('GEN', 2), isNotNull, reason: 'active chapter must stay pinned');
    await tester.pumpWidget(const SizedBox());
    await frames(tester, 2);
    await tester.runAsync(() async {
      for (var i = 1; i <= 27; i++) {
        await module.ensureChapter('LEV', i);
      }
      for (var i = 1; i <= 36; i++) {
        await module.ensureChapter('NUM', i);
      }
      for (var i = 1; i <= 34; i++) {
        await module.ensureChapter('DEU', i);
      }
    });
    expect(module.chapter('GEN', 2), isNull, reason: 'dispose must release every pin, including after repeated rebuilds');
    expect(tester.takeException(), isNull);
  });
}
