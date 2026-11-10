/// step-orig-idx reader used by web "All occurrences" (ADR 0035):
/// synthetic edge cases, plus parity with the native Rust path on real
/// data when STUDYBIBLE_DATA has the index and russyn.
library;

import 'dart:io';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:sqlite3/sqlite3.dart';
import 'package:studybible/native_bridge_io.dart';
import 'package:studybible/orig_idx_reader.dart';
import 'package:studybible/vrs_parser.dart';

Uint8List _varints(List<int> deltas) {
  final out = <int>[];
  for (var v in deltas) {
    while (v >= 0x80) {
      out.add((v & 0x7F) | 0x80);
      v >>= 7;
    }
    out.add(v);
  }
  return Uint8List.fromList(out);
}

Database _fixture() {
  final db = sqlite3.openInMemory();
  db.execute('''
    CREATE TABLE idx_dict(field TEXT, vid INTEGER, text TEXT);
    CREATE TABLE idx_post(field TEXT, vid INTEGER, blob BLOB);
    CREATE TABLE idx_off(book_id INTEGER, chapter INTEGER, verse INTEGER, first INTEGER, n INTEGER);
    CREATE TABLE books(book_id INTEGER, code TEXT);
    INSERT INTO books VALUES (1,'GEN'),(19,'PSA');
    INSERT INTO idx_off VALUES (1,1,1,0,3),(19,3,0,3,2),(19,3,1,5,2);
    INSERT INTO idx_dict VALUES ('strong',1,'H0001'),('lemma',1,'x'),('strong',2,'H0002');
  ''');
  // Tokens 0,1 (GEN 1:1), 4 (PSA 3:0), 5,6 (PSA 3:1), 7 (outside idx_off).
  db.execute('INSERT INTO idx_post VALUES (?,?,?)', ['strong', 1, _varints([0, 1, 3, 1, 1, 1])]);
  db.execute('INSERT INTO idx_post VALUES (?,?,?)', ['lemma', 1, _varints([5])]);
  db.execute('INSERT INTO idx_post VALUES (?,?,?)', ['strong', 2, Uint8List.fromList([0x85])]);
  return db;
}

Database _target() {
  final db = sqlite3.openInMemory();
  db.execute('''
    CREATE TABLE books(book_id INTEGER, code TEXT);
    CREATE TABLE verses(book_id INTEGER, chapter INTEGER, verse INTEGER, text TEXT);
    INSERT INTO books VALUES (7,'GEN'),(8,'PSA');
    INSERT INTO verses VALUES (7,1,1,'In the beginning'),(8,3,2,'Lord, how are they increased');
  ''');
  return db;
}

void main() {
  test('varints decode exactly, reject truncation', () {
    expect(readOrigVarint(_varints([300]), 0), (300, 2));
    expect(readOrigVarint(_varints([679504]), 0).$1, 679504);
    expect(decodeOrigPostings(_varints([2, 3, 0])), [2, 5, 5]);
    expect(() => readOrigVarint(Uint8List.fromList([0x80]), 0), throwsFormatException);
  });

  test('dedupes verses, skips superscriptions and unmapped tokens', () {
    final r = OrigIdxReader(_fixture());
    expect(r.isValid, isTrue);
    final hits = r.occurrences('strong', 'H0001');
    expect([for (final h in hits) '${h.book} ${h.chapter}:${h.verse}'], ['GEN 1:1', 'PSA 3:1']);
    expect(hits.every((h) => h.snippet.isEmpty), isTrue);
  });

  test('paginates source verses and converts to the target', () {
    final r = OrigIdxReader(_fixture());
    final t = _target();
    List<VerseKey> cvt(VerseKey k) =>
        k.book == 'PSA' ? [VerseKey('PSA', 3, 9), VerseKey('PSA', 3, k.verse + 1)] : [k];
    final p2 = r.occurrences('strong', 'H0001', offset: 1, limit: 1, target: t, convert: cvt);
    expect(p2.single, (book: 'PSA', chapter: 3, verse: 2, snippet: 'Lord, how are they increased'));
    expect(r.occurrences('strong', 'H0001', offset: 2), isEmpty);
    expect(r.occurrences('strong', 'H0001', limit: 0), isEmpty);
    expect(r.occurrences('lemma', 'x', target: t).single.verse, 1);
    // No converted text: eng coordinate with an empty snippet, as native.
    final miss = r.occurrences('strong', 'H0001', target: t, convert: (k) => [VerseKey(k.book, 99, 1)]);
    expect(miss.first, (book: 'GEN', chapter: 1, verse: 1, snippet: ''));
  });

  test('unknown values, unindexed fields and malformed postings', () {
    final r = OrigIdxReader(_fixture());
    expect(r.occurrences('strong', 'H9999'), isEmpty);
    expect(() => r.occurrences('gloss', 'x'), throwsArgumentError);
    expect(() => r.occurrences('strong', 'H0002'), throwsFormatException);
    expect(OrigIdxReader(sqlite3.openInMemory()).isValid, isFalse);
  });

  final data = Platform.environment['STUDYBIBLE_DATA'];
  final idxFile = File('$data/work/strongs/orig/step-orig-idx.sb');
  final bible = '$data/modules/russyn.sb';
  final hasReal = data != null && idxFile.existsSync() && File(bible).existsSync();

  test('matches the native Rust path on the real index', () async {
    final idx = sqlite3.open(idxFile.path, mode: OpenMode.readOnly);
    final target = sqlite3.open(bible, mode: OpenMode.readOnly);
    final reader = OrigIdxReader(idx);
    final vrsName = target.select("SELECT value FROM meta WHERE key='versification'").first['value'] as String;
    Versification load(String n) => Versification.parse(n, File('assets/data/vrs/$n.vrs').readAsStringSync());
    final eng = load('eng');
    final dst = vrsName == 'eng' ? null : load(vrsName);
    String pick(String field, String order) => idx.select(
      'SELECT d.text AS t FROM idx_post p JOIN idx_dict d ON d.field=p.field AND d.vid=p.vid '
      'WHERE p.field=? ORDER BY length(p.blob) $order LIMIT 1', [field]).first['t'] as String;
    final cases = [
      ('strong', pick('strong', 'DESC')),
      ('strong', pick('strong', 'ASC')),
      ('strong', 'H0430'),
      ('lemma', pick('lemma', 'DESC')),
      ('eid', pick('eid', 'DESC')),
      ('morph', pick('morph', 'ASC')),
    ];
    for (final (field, value) in cases) {
      for (final (off, lim) in [(0, 50), (50, 50), (0, 1), (100000, 50)]) {
        final sw = Stopwatch()..start();
        final web = reader.occurrences(field, value, offset: off, limit: lim, target: target,
            convert: dst == null ? null : (k) => eng.convert(dst, k));
        sw.stop();
        final native = await bridgeOrigOccurrences(bible, field: field, value: value, offset: off, limit: lim);
        expect(
          [for (final h in web) '${h.book} ${h.chapter}:${h.verse}|${h.snippet}'],
          [for (final h in native) '${h.book} ${h.chapter}:${h.verse}|${h.snippet}'],
          reason: '$field=$value offset=$off limit=$lim',
        );
        if (off == 0 && lim == 50) {
          // ignore: avoid_print
          print('$field=$value: ${web.length} hits, ${sw.elapsedMilliseconds} ms');
        }
      }
    }
    idx.close();
    target.close();
  }, skip: hasReal ? false : 'no STUDYBIBLE_DATA index/russyn', timeout: const Timeout(Duration(minutes: 3)));
}
