/// Reader for the thin original-language index `step-orig-idx`
/// (ADR 0032, ADR 0035) over any SQLite connection. Mirrors
/// `rust/src/api/orig_idx.rs::occurrences_from_idx`: postings are
/// delta-varint token ordinals, `idx_off` maps ordinals to source verses
/// (eng versification), pagination applies to deduplicated source verses.
library;

import 'dart:typed_data';

import 'package:sqlite3/common.dart';

import 'vrs_parser.dart' show VerseKey;

/// Fields with posting lists in the index.
const origIdxFields = {'strong', 'morph', 'lemma', 'sns', 'eid'};

typedef OrigHit = ({String book, int chapter, int verse, String snippet});

/// Converts an eng-versification key into the target translation's keys.
typedef OrigVerseConverter = List<VerseKey> Function(VerseKey);

/// Unsigned LEB128 starting at [pos]; returns (value, next position).
/// Throws [FormatException] on truncation or values beyond 2^49, which keeps
/// results exact where Dart ints are JavaScript doubles.
(int, int) readOrigVarint(Uint8List data, int pos) {
  var value = 0;
  var scale = 1;
  for (var shift = 0; ; shift += 7) {
    if (shift > 42) throw const FormatException('varint too long');
    if (pos >= data.length) throw const FormatException('truncated varint');
    final b = data[pos++];
    value += (b & 0x7F) * scale;
    if (b & 0x80 == 0) return (value, pos);
    scale *= 128;
  }
}

/// Decodes a delta-varint posting list into ascending token ordinals.
List<int> decodeOrigPostings(Uint8List blob) {
  final out = <int>[];
  var prev = 0;
  var pos = 0;
  while (pos < blob.length) {
    final (delta, next) = readOrigVarint(blob, pos);
    pos = next;
    prev += delta;
    out.add(prev);
  }
  return out;
}

class OrigIdxReader {
  OrigIdxReader(this.db);

  final CommonDatabase db;

  List<({int bid, int ch, int vs, int first, int n})>? _offs;
  Map<int, String>? _codes;

  /// The connection has the tables this reader queries.
  bool get isValid {
    final rows = db.select(
      "SELECT name FROM sqlite_master WHERE type='table' AND name IN "
      "('idx_dict','idx_post','idx_off','books')",
    );
    return rows.length == 4;
  }

  List<({int bid, int ch, int vs, int first, int n})> get _offsets => _offs ??=
      [
        for (final r in db.select(
          'SELECT book_id, chapter, verse, first, n FROM idx_off ORDER BY first',
        ))
          (
            bid: (r['book_id'] as num).toInt(),
            ch: (r['chapter'] as num).toInt(),
            vs: (r['verse'] as num).toInt(),
            first: (r['first'] as num).toInt(),
            n: (r['n'] as num).toInt(),
          ),
      ];

  Map<int, String> get _bookCodes => _codes ??= {
    for (final r in db.select('SELECT book_id, code FROM books'))
      (r['book_id'] as num).toInt(): '${r['code']}',
  };

  ({int bid, int ch, int vs})? _verseOfToken(int t) {
    final offs = _offsets;
    var lo = 0;
    var hi = offs.length;
    while (lo < hi) {
      final mid = (lo + hi) >> 1;
      if (offs[mid].first <= t) {
        lo = mid + 1;
      } else {
        hi = mid;
      }
    }
    if (lo == 0) return null;
    final o = offs[lo - 1];
    return t < o.first + o.n ? (bid: o.bid, ch: o.ch, vs: o.vs) : null;
  }

  /// Occurrence verses for an exact dictionary [value] of [field].
  /// [target] supplies snippets (its `verses` table); [convert] maps eng
  /// coordinates to the target versification (identity when null). The
  /// first mapped verse with text wins; without one the eng coordinate is
  /// returned with an empty snippet, as on native.
  List<OrigHit> occurrences(
    String field,
    String value, {
    int offset = 0,
    int limit = 50,
    CommonDatabase? target,
    OrigVerseConverter? convert,
  }) {
    if (!origIdxFields.contains(field)) {
      throw ArgumentError.value(field, 'field', 'not indexed');
    }
    final vid = db.select(
      'SELECT vid FROM idx_dict WHERE field=? AND text=?',
      [field, value],
    );
    if (vid.isEmpty) return const [];
    final post = db.select(
      'SELECT blob FROM idx_post WHERE field=? AND vid=?',
      [field, vid.first['vid']],
    );
    if (post.isEmpty) return const [];
    final verses = <({int bid, int ch, int vs})>[];
    for (final t in decodeOrigPostings(post.first['blob'] as Uint8List)) {
      final v = _verseOfToken(t);
      // Superscriptions (verse 0) open no navigation target.
      if (v == null || v.vs == 0) continue;
      if (verses.isEmpty || verses.last != v) verses.add(v);
    }
    final window = verses.skip(offset < 0 ? 0 : offset).take(limit < 0 ? 0 : limit);

    final targetBooks = target == null
        ? const <String, int>{}
        : {
            for (final r in target.select('SELECT book_id, code FROM books'))
              '${r['code']}': (r['book_id'] as num).toInt(),
          };
    final out = <OrigHit>[];
    for (final v in window) {
      final code = _bookCodes[v.bid] ?? '';
      var hit = (book: code, chapter: v.ch, verse: v.vs, snippet: '');
      if (target != null && code.isNotEmpty) {
        final key = VerseKey(code, v.ch, v.vs);
        for (final k in convert == null ? [key] : convert(key)) {
          final bid = targetBooks[k.book];
          if (bid == null) continue;
          final rows = target.select(
            'SELECT text FROM verses WHERE book_id=? AND chapter=? AND verse=?',
            [bid, k.chapter, k.verse],
          );
          final text = rows.isEmpty ? null : rows.first['text'];
          if (text is String) {
            hit = (book: k.book, chapter: k.chapter, verse: k.verse, snippet: text);
            break;
          }
        }
      }
      out.add(hit);
    }
    return out;
  }
}
