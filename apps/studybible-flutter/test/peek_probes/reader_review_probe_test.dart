import 'package:flutter/gestures.dart';
import 'package:flutter/material.dart';
import 'package:flutter/rendering.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/screens/reading_screen.dart';
import '../back_navigation/helpers.dart';

void main() {
  testWidgets('review: pointer-up must reach retired recognizer after a line rebuild', (tester) async {
    await bootWithReader(tester);
    await tester.runAsync(() => Future.delayed(const Duration(seconds: 1)));
    for (var i = 0; i < 10; i++) {
      await tester.pump(const Duration(milliseconds: 100));
    }
    Finder? chosen;
    TapGestureRecognizer? rec;
    Offset? point;
    for (final element in find.byType(RichText).evaluate()) {
      final paragraph = element.renderObject;
      if (paragraph is! RenderParagraph) continue;
      var offset = 0;
      TapGestureRecognizer? found;
      var start = 0;
      void walk(InlineSpan span) {
        if (span is TextSpan) {
          final text = span.text ?? '';
          if (found == null && span.recognizer is TapGestureRecognizer && text.trim().isNotEmpty) {
            found = span.recognizer as TapGestureRecognizer;
            start = offset + text.indexOf(text.trim()[0]);
          }
          offset += text.length;
          for (final child in span.children ?? <InlineSpan>[]) {
            walk(child);
          }
        } else {
          offset++;
        }
      }
      walk(paragraph.text);
      if (found == null) continue;
      final boxes = paragraph.getBoxesForSelection(TextSelection(baseOffset: start, extentOffset: start + 1));
      if (boxes.isEmpty) continue;
      final p = paragraph.localToGlobal(boxes.first.toRect().center);
      if (p.dy < 100 || p.dy > 500) continue;
      final ancestor = find.ancestor(of: find.byElementPredicate((e) => identical(e, element)), matching: find.byType(ReaderLine));
      if (ancestor.evaluate().isEmpty) continue;
      chosen = ancestor.first;
      rec = found;
      point = p;
      break;
    }
    expect(rec, isNotNull);
    var taps = 0;
    rec!.onTap = () => taps++;
    final control = await tester.startGesture(point!);
    await control.up();
    expect(taps, 1, reason: 'control: recognizer is reachable');
    taps = 0;
    final gesture = await tester.startGesture(point);
    final before = debugLineRecsDisposed;
    // ignore: invalid_use_of_protected_member
    tester.state(chosen!).setState(() {});
    await tester.pump();
    expect(debugLineRecsDisposed, before, reason: 'old recognizers are retained while pointer is down');
    // Реюз: пересборка строки НЕ пересоздаёт recognizer (тот же тип,
    // та же позиция спанов) — объект измерения арены жив, колбэки
    // переписаны свежим замыканием. Шпиона поэтому ставим на живой
    // recognizer ПОСЛЕ пересборки: поверхностный смысл пробы — событие
      // Up обязано завершить тап, а не сравнение поколений.
    TapGestureRecognizer? live;
    for (final element in find.byType(RichText).evaluate()) {
      final paragraph = element.renderObject;
      if (paragraph is! RenderParagraph) continue;
      void walk2(InlineSpan span) {
        if (span is TextSpan) {
          if (live == null && identical(span.recognizer, rec)) {
            live = span.recognizer as TapGestureRecognizer;
          }
          for (final child in span.children ?? <InlineSpan>[]) {
            walk2(child);
          }
        }
      }
      walk2(paragraph.text);
      if (live != null) break;
    }
    expect(live, isNotNull,
        reason: 'пересборка обязана реюзить recognizer прежнего поколения');
    live!.onTap = () => taps++;
    await gesture.up();
    await tester.pump();
    debugPrint('REVIEW: taps after rebuild=$taps; disposed on up=${debugLineRecsDisposed - before}');
    expect(tester.takeException(), isNull);
    expect(taps, 1, reason: 'pointer-up must complete the tap after rebuilding the line');
  });
}
