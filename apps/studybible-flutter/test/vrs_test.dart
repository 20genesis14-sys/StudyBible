/// Версификации: Dart-порт парсера `.vrs` на тех же файлах, что
/// встроены в Rust-ядро (`data/versification/` скопированы в
/// `assets/data/vrs/`) — результаты сверены с `Versification::convert`
/// ядра (crates/studybible-core/tests/versification_ext.rs +
/// канонические пары rsc↔eng).
library;

import 'package:flutter/services.dart' show rootBundle;
import 'package:flutter_test/flutter_test.dart';
import 'package:studybible/vrs_parser.dart';

Future<Versification> _load(String name) async => Versification.parse(
  name,
  await rootBundle.loadString('assets/data/vrs/$name.vrs'),
);

List<VerseKey> _conv(Versification from, Versification to, int c, int v) =>
    from.convert(to, VerseKey('PSA', c, v));

void main() {
  TestWidgetsFlutterBinding.ensureInitialized();

  test('rsc → eng: Пс 89 → Пс 90 (надписание и неравные диапазоны)', () async {
    final rsc = await _load('rsc');
    final eng = await _load('eng');
    expect(_conv(rsc, eng, 89, 0), [VerseKey('PSA', 90, 0)]);
    expect(_conv(rsc, eng, 89, 1), [VerseKey('PSA', 90, 0)]);
    expect(_conv(rsc, eng, 89, 2), [VerseKey('PSA', 90, 1)]);
    expect(_conv(rsc, eng, 89, 6), [
      VerseKey('PSA', 90, 5),
      VerseKey('PSA', 90, 6),
    ]);
  });

  test('eng → rsc: обратное сопоставление собирает пару стихов', () async {
    final rsc = await _load('rsc');
    final eng = await _load('eng');
    expect(_conv(eng, rsc, 90, 0), [
      VerseKey('PSA', 89, 0),
      VerseKey('PSA', 89, 1),
    ]);
    expect(_conv(eng, rsc, 90, 5), [VerseKey('PSA', 89, 6)]);
    expect(_conv(eng, rsc, 90, 6), [VerseKey('PSA', 89, 6)]);
  });

  test('vul → eng: Сусанна и Песнь трёх отроков (DAG↔SUS/S3Y)', () async {
    final vul = await _load('vul');
    final eng = await _load('eng');
    expect(vul.convert(eng, VerseKey('DAG', 13, 63)), [
      VerseKey('DAG', 13, 63),
    ]);
    // DAG 3:53 → org S3Y 1:31; у eng стихи S3Y отображены В org,
    // а не из него — соответствия нет (пусто, как и в Rust).
    expect(vul.convert(eng, VerseKey('DAG', 3, 53)), isEmpty);
  });
}
