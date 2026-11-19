/// step-orig-idx reader used by web "All occurrences" (ADR 0035):
/// malformed and unknown input on a synthetic index.
library;

import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:sqlite3/sqlite3.dart';
import 'package:studybible/orig_idx_reader.dart';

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
  db.execute('INSERT INTO idx_post VALUES (?,?,?)', [
    'strong',
    1,
    _varints([0, 1, 3, 1, 1, 1]),
  ]);
  db.execute('INSERT INTO idx_post VALUES (?,?,?)', [
    'lemma',
    1,
    _varints([5]),
  ]);
  db.execute('INSERT INTO idx_post VALUES (?,?,?)', [
    'strong',
    2,
    Uint8List.fromList([0x85]),
  ]);
  return db;
}

void main() {
  test('unknown values, unindexed fields and malformed postings', () {
    final r = OrigIdxReader(_fixture());
    expect(r.occurrences('strong', 'H9999'), isEmpty);
    expect(() => r.occurrences('gloss', 'x'), throwsArgumentError);
    expect(() => r.occurrences('strong', 'H0002'), throwsFormatException);
    expect(OrigIdxReader(sqlite3.openInMemory()).isValid, isFalse);
  });
}
