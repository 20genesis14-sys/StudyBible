/// Потребление плоской раскладки (`exp_layout_chapter_flat`) напрямую,
/// без материализации объекта на бокс.
///
/// Замер показал: сериализация FRB — не главная стоимость моста; главная —
/// создание ~900 объектов `ExpWordBox` и ~2700 срезов строк на Dart-стороне,
/// одинаковое в обоих форматах. Поэтому плоский буфер читается колонками:
/// - скаляры (x/y/w/h/tier/stackId/…) — прямые чтения типизированных массивов;
/// - строки — ленивые срезы одного блоба с кэшем на бокс (text нужен painter'у
///   каждый кадр, strong/lemma/morph — только при выделении/карточке);
/// - `tokenIds` — ленивый sublist-view общего массива.
///
/// Объект [FlatWordBox] — двухполевой (layout + индекс), создаётся один раз
/// на бокс при первом обращении (ленивый список), поэтому в окне FFI остаются
/// только копии массивов и декодирование блоба.
library;

import 'dart:collection';
import 'dart:typed_data';

import '../src/rust/api/experimental.dart' as exp;

/// Бокс-вид над колонками плоской раскладки. API повторяет сгенерированный
/// `ExpWordBox` поле в поле — потребители не различают формат передачи.
class FlatWordBox {
  FlatWordBox._(this._l, this._i);

  final FlatChapterLayout _l;
  final int _i;

  String? _text;
  String? _strong;
  String? _lemma;
  String? _morph;
  Uint32List? _tokenIds;

  double get x => _l._geo[_i * 6];
  double get y => _l._geo[_i * 6 + 1];
  double get width => _l._geo[_i * 6 + 2];
  double get height => _l._geo[_i * 6 + 3];

  /// Ширина собственного текста бокса (не колонки).
  double get wordWidth => _l._geo[_i * 6 + 4];
  double get size => _l._geo[_i * 6 + 5];

  int get stackId => _l._meta[_i * 7];

  /// 0 — перевод, 1 — подстрочник, 2 — номер стиха.
  int get tier => _l._meta[_i * 7 + 1];
  int get fontId => _l._meta[_i * 7 + 2];
  int get chapter => _l._meta[_i * 7 + 3];
  int get verse => _l._meta[_i * 7 + 4];
  bool get rtl => _l._meta[_i * 7 + 5] != 0;

  /// Число токенов бокса по колонке meta — контрольная сумма для
  /// `tokenIds.length`, расхождение означает сбой оффсетов.
  int get tokenCount => _l._meta[_i * 7 + 6];

  String get text => _text ??= _l._slice(_i * 8);
  String get strong => _strong ??= _l._slice(_i * 8 + 2);
  String get lemma => _lemma ??= _l._slice(_i * 8 + 4);
  String get morph => _morph ??= _l._slice(_i * 8 + 6);

  Uint32List get tokenIds {
    final cached = _tokenIds;
    if (cached != null) return cached;
    final start = _l._tokenOffsets[_i * 2];
    final len = _l._tokenOffsets[_i * 2 + 1];
    return _tokenIds = Uint32List.sublistView(_l._tokenIds, start, start + len);
  }
}

/// Ленивый список боксов: объект-вид материализуется при первом обращении
/// к индексу и кэшируется, повторные обращения бесплатны.
class _LazyBoxList extends ListBase<FlatWordBox> {
  _LazyBoxList(this._l, this.length) : _cache = List.filled(length, null);

  final FlatChapterLayout _l;
  final List<FlatWordBox?> _cache;

  @override
  final int length;

  @override
  FlatWordBox operator [](int index) =>
      _cache[index] ??= FlatWordBox._(_l, index);

  @override
  void operator []=(int index, FlatWordBox value) =>
      throw UnsupportedError('immutable layout');

  @override
  set length(int newLength) => throw UnsupportedError('immutable layout');
}

/// Плоская раскладка главы: колонки вместо списка структур.
class FlatChapterLayout {
  FlatChapterLayout._(this._src)
      : _geo = _src.geo,
        _meta = _src.meta,
        _strOffsets = _src.strOffsets,
        _blob = _src.textBlob,
        _tokenIds = _src.tokenIds,
        _tokenOffsets = _src.tokenOffsets {
    boxes = _LazyBoxList(this, _src.boxCount);
  }

  final exp.ExpFlatChapterLayout _src;
  final Float32List _geo;
  final Uint32List _meta;
  final Uint32List _strOffsets;
  final String _blob;
  final Uint32List _tokenIds;
  final Uint32List _tokenOffsets;

  late final List<FlatWordBox> boxes;

  /// Диагностика ленивости: сколько непустых срезов строк реально
  /// материализовано из этого layout (и сколько кодовых единиц UTF-16).
  /// После открытия главы ожидается порядка видимых боксов (~10% главы),
  /// а не 4×число боксов — рост до полного объёма означает, что ленивость
  /// где-то обнулили (как textBytes в замере 2026-12-16).
  int slicedStrings = 0;
  int slicedUnits = 0;

  /// Суммарная длина строк всех боксов в кодовых единицах UTF-16 —
  /// размер строковой части полезной нагрузки БЕЗ нарезки: блоб и есть
  /// склейка всех строк, его длина известна бесплатно.
  int get stringUnitsTotal => _blob.length;

  double get width => _src.width;
  double get height => _src.height;
  int get shapedWords => _src.shapedWords;
  BigInt get cacheHits => _src.cacheHits;
  BigInt get cacheMisses => _src.cacheMisses;
  BigInt get rustLayoutUs => _src.rustLayoutUs;

  /// Срез блоба по паре оффсетов (UTF-16), пустой диапазон — без аллокации.
  String _slice(int pair) {
    final start = _strOffsets[pair];
    final end = _strOffsets[pair + 1];
    if (start == end) return '';
    slicedStrings++;
      slicedUnits += end - start;
    return _blob.substring(start, end);
  }
}

/// Раскладка главы через плоский буфер. Аргументы идентичны
/// `exp.expLayoutChapter`; результат читается тем же полевым API.
Future<FlatChapterLayout?> layoutChapterFlat({
  required int chapter,
  required double width,
  required int translationFont,
  required int hebrewFont,
  required int greekFont,
  required double translationSize,
  required double interlinearSize,
}) async {
  final flat = await exp.expLayoutChapterFlat(
    chapter: chapter,
    width: width,
    translationFont: translationFont,
    hebrewFont: hebrewFont,
    greekFont: greekFont,
    translationSize: translationSize,
    interlinearSize: interlinearSize,
  );
  if (flat == null) return null;
  return FlatChapterLayout._(flat);
}
