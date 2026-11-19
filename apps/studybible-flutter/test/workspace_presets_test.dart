import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/workspace/workspace_model.dart';

void main() {
  group('позиции панелей в модели', () {
    test('старый снимок без новых ключей даёт умолчания GEN/1/0 и 0', () {
      final w = WorkspaceConfig.fromJson({
        'version': 1,
        'layout': {'type': 'single'},
        'panes': [
          {
            'id': 'reader',
            'type': 'reader',
            'source': 'main',
            'link_group': 'main',
            'layers': [
              {'type': 'text'},
            ],
          },
        ],
      });

      expect(w.activePane, 0);
      final pane = w.panes.single;
      expect(pane.book, 'GEN');
      expect(pane.chapter, 1);
      expect(pane.verse, 0);
      // Обратно записываются новые ключи.
      expect(w.toJson()['activePane'], 0);
      expect(w.panes.single.toJson()['book'], 'GEN');
      expect(w.panes.single.toJson()['chapter'], 1);
      expect(w.panes.single.toJson()['verse'], 0);
    });
  });

  group('encodeWorkspace/decodeWorkspace', () {
    test('мусор и null дают null, а не исключение', () {
      expect(decodeWorkspace(null), isNull);
      expect(decodeWorkspace(''), isNull);
      expect(decodeWorkspace('not json {'), isNull);
      expect(decodeWorkspace('[1, 2, 3]'), isNull);
      expect(decodeWorkspace('"just a string"'), isNull);
    });
  });
}
