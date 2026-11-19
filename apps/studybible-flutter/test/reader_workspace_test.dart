import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/workspace/reader_workspace.dart';

Location v(String m, String b, int ch, [int verse = 0]) =>
    Location.verse(moduleId: m, book: b, chapter: ch, verse: verse);

void main() {
  test('go/back/forward — курсор по стеку', () {
    final w = ReaderWorkspace();
    w.go(v('syn', 'GEN', 1));
    w.go(v('syn', 'GEN', 2));
    w.go(v('syn', 'GEN', 3));
    expect(w.canBack, isTrue);
    expect(w.canForward, isFalse);
    expect(w.back()!.chapter, 2);
    expect(w.back()!.chapter, 1);
    expect(w.back(), isNull); // стек исчерпан — дальше «домой»
    expect(w.canBack, isFalse);
    expect(w.forward()!.chapter, 2);
    expect(w.forward()!.chapter, 3);
    expect(w.forward(), isNull);
  });
}
