/// Контроллер токенного выделения, hit-test и телеметрии кадров
/// для экспериментального интерлинеара на `studybible-text` (ADR 0021 / OQ 36).
library;

import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:flutter/foundation.dart';
import 'package:flutter/scheduler.dart';

import '../src/rust/api/experimental.dart' as exp;

/// Элемент строки пространственного индекса hit-test.
class _HitBoxEntry {
  const _HitBoxEntry({
    required this.boxIdx,
    required this.x,
    required this.right,
    required this.y,
    required this.bottom,
    required this.centerX,
  });

  final int boxIdx;
  final double x;
  final double right;
  final double y;
  final double bottom;
  final double centerX;
}

/// Строка пространственного индекса: общий ключ по `y`, границы `[minY, maxBottom]`
/// и боксы, отсортированные по `centerX` для бинарного поиска.
class _HitRow {
  const _HitRow({
    required this.yKey,
    required this.minY,
    required this.maxBottom,
    required this.entries,
  });

  final int yKey;
  final double minY;
  final double maxBottom;
  final List<_HitBoxEntry> entries;
}

/// Область выделения в двухъярусном интерлинеаре:
/// - [tierOnly] — только тот ярус (перевод ИЛИ оригинал), с которого начат жест
///   (частичное выделение внутри строки/колонки — OQ 36);
/// - [column] — оба яруса в выделенном диапазоне парных колонок.
enum SelectionScope { tierOnly, column }

class InterlinearController extends ChangeNotifier {
  /// Уведомляет UI-панели (`_selectionBar`, тумблеры) только при смене
  /// дискретных состояний (начало/конец выделения, смена режима, сброс),
  /// но НЕ на каждый кадр драга — иначе Material-виджеты съедают build-бюджет.
  final ValueNotifier<int> uiVersion = ValueNotifier(0);

  exp.ExpChapterLayout? _layout;
  SelectionScope _scope = SelectionScope.tierOnly;

  // --- пространственный индекс hit-test и быстрый диапазон stackId ---
  List<_HitRow> _rows = const [];
  Int32List _stackFirstBox = Int32List(0);
  Int32List _stackLastBox = Int32List(0);

  int? _anchorBoxIdx;
  int? _focusBoxIdx;
  bool _dragging = false;
  Set<int> _selectedIndices = const {};

  // --- диагностика hit-test ---
  ui.Offset? lastTouch;
  int? lastHitBoxIdx;
  int hitCount = 0;
  int exactHitCount = 0;
  int slopHitCount = 0;
  int missCount = 0;
  int fallbackCalls = 0;
  int fallbackHitCount = 0;
  int lastHitUs = 0;
  int maxHitUs = 0;
  int _totalHitUs = 0;
  int _hitCalls = 0;
  bool _debugOverlay = false;

  /// Диагностический режим принудительного линейного прохода в hitTest —
  /// пропускает пространственный индекс и сразу идёт в полный скан.
  /// Используется только в A/B-замерах производительности (арх-прогон),
  /// чтобы стороны сравнения шли из одного билда и одной траектории.
  bool forceLinearHitTest = false;

  exp.ExpChapterLayout? get layout => _layout;
  SelectionScope get scope => _scope;
  bool get isDragging => _dragging;
  bool get hasSelection => _selectedIndices.isNotEmpty;
  Set<int> get selectedIndices => _selectedIndices;
  int? get anchorBoxIdx => _anchorBoxIdx;
  int? get focusBoxIdx => _focusBoxIdx;
  bool get debugOverlay => _debugOverlay;
  int get indexedRowCount => _rows.length;

  double get avgHitUs => _hitCalls == 0 ? 0 : _totalHitUs / _hitCalls;

  void _bumpUi() => uiVersion.value++;

  @override
  void dispose() {
    uiVersion.dispose();
    super.dispose();
  }

  void setLayout(exp.ExpChapterLayout? next) {
    _layout = next;
    _buildSpatialIndex(next);
    _anchorBoxIdx = null;
    _focusBoxIdx = null;
    _dragging = false;
    _selectedIndices = const {};
    lastTouch = null;
    lastHitBoxIdx = null;
    _bumpUi();
    notifyListeners();
  }

  void _buildSpatialIndex(exp.ExpChapterLayout? layout) {
    if (layout == null || layout.boxes.isEmpty) {
      _rows = const [];
      _stackFirstBox = Int32List(0);
      _stackLastBox = Int32List(0);
      return;
    }

    final boxes = layout.boxes;
    final byY = <int, List<_HitBoxEntry>>{};
    var maxStackId = -1;

    for (var i = 0; i < boxes.length; i++) {
      final b = boxes[i];
      if (b.tier == 2) continue;
      final yKey = (b.y * 10.0).round();
      final entry = _HitBoxEntry(
        boxIdx: i,
        x: b.x,
        right: b.x + b.width,
        y: b.y,
        bottom: b.y + b.height,
        centerX: b.x + b.width * 0.5,
      );
      (byY[yKey] ??= <_HitBoxEntry>[]).add(entry);
      if (b.stackId != 0xFFFFFFFF && b.stackId > maxStackId) {
        maxStackId = b.stackId;
      }
    }

    final yKeys = byY.keys.toList()..sort();
    final rows = <_HitRow>[];
    for (final yKey in yKeys) {
      final entries = byY[yKey]!;
      entries.sort((a, b) => a.centerX.compareTo(b.centerX));
      var minY = entries.first.y;
      var maxBottom = entries.first.bottom;
      for (var j = 1; j < entries.length; j++) {
        final e = entries[j];
        if (e.y < minY) minY = e.y;
        if (e.bottom > maxBottom) maxBottom = e.bottom;
      }
      rows.add(_HitRow(
        yKey: yKey,
        minY: minY,
        maxBottom: maxBottom,
        entries: entries,
      ));
    }
    // Инвариант раскладки: строки не перекрываются по вертикали
    // (maxBottom предыдущей строки <= minY следующей). Он гарантируется
    // layout.rs через line_gap=8px между ярусами; при его нарушении
    // быстрый путь hitTest (бинарный поиск строки + обход ±1 соседней)
    // расходится с линейным оракулом — см. ревью 2026-12-15.
    assert(() {
      for (var i = 1; i < rows.length; i++) {
        if (rows[i - 1].maxBottom > rows[i].minY) {
          throw StateError(
            'hitTest spatial index: rows overlap '
            '(${rows[i - 1].maxBottom} > ${rows[i].minY} at row $i)',
          );
        }
      }
      return true;
    }());
    _rows = rows;

    if (maxStackId >= 0 && maxStackId < 1000000) {
      final first = Int32List(maxStackId + 1)..fillRange(0, maxStackId + 1, -1);
      final last = Int32List(maxStackId + 1)..fillRange(0, maxStackId + 1, -1);
      for (var i = 0; i < boxes.length; i++) {
        final b = boxes[i];
        if (b.tier == 2) continue;
        final sid = b.stackId;
        if (sid >= 0 && sid <= maxStackId) {
          if (first[sid] == -1) first[sid] = i;
          last[sid] = i;
        }
      }
      _stackFirstBox = first;
      _stackLastBox = last;
    } else {
      _stackFirstBox = Int32List(0);
      _stackLastBox = Int32List(0);
    }
  }

  void setScope(SelectionScope next) {
    if (_scope == next) return;
    _scope = next;
    _recomputeSelection();
    _bumpUi();
    notifyListeners();
  }

  void setDebugOverlay(bool v) {
    if (_debugOverlay == v) return;
    _debugOverlay = v;
    _bumpUi();
    notifyListeners();
  }

  void resetHitStats() {
    hitCount = 0;
    exactHitCount = 0;
    slopHitCount = 0;
    missCount = 0;
    fallbackCalls = 0;
    fallbackHitCount = 0;
    lastHitUs = 0;
    maxHitUs = 0;
    _totalHitUs = 0;
    _hitCalls = 0;
    lastTouch = null;
    lastHitBoxIdx = null;
    notifyListeners();
  }

  int _findTargetRow(double y) {
    var lo = 0;
    var hi = _rows.length - 1;
    while (lo < hi) {
      final mid = (lo + hi) >> 1;
      if (_rows[mid].maxBottom < y) {
        lo = mid + 1;
      } else {
        hi = mid;
      }
    }
    return lo;
  }

  int _lowerBoundCenterX(List<_HitBoxEntry> entries, double x) {
    var lo = 0;
    var hi = entries.length;
    while (lo < hi) {
      final mid = (lo + hi) >> 1;
      if (entries[mid].centerX < x) {
        lo = mid + 1;
      } else {
        hi = mid;
      }
    }
    return lo;
  }

  /// Поиск бокса (кроме номера стиха, tier == 2) под точкой `(x, y)`
  /// в координатах раскладки.
  ///
  /// Быстрый путь: пространственный индекс строк (ключ по `y`) → бинарный поиск
  /// целевой строки и проверка `±1` соседних строк; внутри строки — бинарный
  /// поиск по отсортированным `centerX`. При промахе — фолбэк на линейный
  /// проход по всем боксам, чтобы при быстром драге между строками выделение
  /// не терялось.
  int? hitTest(double x, double y, {double slop = 6.0, bool record = true}) {
    final l = _layout;
    if (l == null) return null;
    final sw = Stopwatch()..start();
    int? bestIdx;
    var bestD2 = double.infinity;
    var exact = false;
    var usedFallback = false;

    if (_rows.isNotEmpty && !forceLinearHitTest) {
      final targetRow = _findTargetRow(y);
      final rowCount = _rows.length;

      for (var off = 0; off < 3; off++) {
        final rIdx = off == 0
            ? targetRow
            : (off == 1 ? targetRow - 1 : targetRow + 1);
        if (rIdx < 0 || rIdx >= rowCount) continue;

        final row = _rows[rIdx];
        final rowDy = y < row.minY
            ? row.minY - y
            : (y > row.maxBottom ? y - row.maxBottom : 0.0);
        if (rowDy > slop) continue;

        final entries = row.entries;
        final pos = _lowerBoundCenterX(entries, x);

        for (var j = pos - 1; j >= 0; j--) {
          final e = entries[j];
          final dx = x < e.x ? e.x - x : (x > e.right ? x - e.right : 0.0);
          final dy = y < e.y ? e.y - y : (y > e.bottom ? y - e.bottom : 0.0);
          if (dx == 0.0 && dy == 0.0) {
            bestIdx = e.boxIdx;
            exact = true;
            break;
          }
          if (slop > 0.0 && dx <= slop && dy <= slop) {
            final d2 = dx * dx + dy * dy;
            if (d2 < bestD2) {
              bestD2 = d2;
              bestIdx = e.boxIdx;
            }
          }
          if (x - e.right > slop) break;
        }
        if (exact) break;

        for (var j = pos; j < entries.length; j++) {
          final e = entries[j];
          final dx = x < e.x ? e.x - x : (x > e.right ? x - e.right : 0.0);
          final dy = y < e.y ? e.y - y : (y > e.bottom ? y - e.bottom : 0.0);
          if (dx == 0.0 && dy == 0.0) {
            bestIdx = e.boxIdx;
            exact = true;
            break;
          }
          if (slop > 0.0 && dx <= slop && dy <= slop) {
            final d2 = dx * dx + dy * dy;
            if (d2 < bestD2) {
              bestD2 = d2;
              bestIdx = e.boxIdx;
            }
          }
          if (e.x - x > slop) break;
        }
        if (exact) break;
      }
    }

    // Фолбэк на линейный проход при промахе пространственного индекса.
    if (bestIdx == null) {
      usedFallback = true;
      final boxes = l.boxes;
      for (var i = 0; i < boxes.length; i++) {
        final b = boxes[i];
        if (b.tier == 2) continue;
        final dx = x < b.x
            ? b.x - x
            : (x > b.x + b.width ? x - (b.x + b.width) : 0.0);
        final dy = y < b.y
            ? b.y - y
            : (y > b.y + b.height ? y - (b.y + b.height) : 0.0);
        if (dx == 0.0 && dy == 0.0) {
          bestIdx = i;
          exact = true;
          break;
        }
        if (slop > 0.0 && dx <= slop && dy <= slop) {
          final d2 = dx * dx + dy * dy;
          if (d2 < bestD2) {
            bestD2 = d2;
            bestIdx = i;
          }
        }
      }
    }
    sw.stop();

    if (record) {
      final us = sw.elapsedMicroseconds;
      lastHitUs = us;
      if (us > maxHitUs) maxHitUs = us;
      _totalHitUs += us;
      _hitCalls++;
      if (usedFallback) {
        fallbackCalls++;
        if (bestIdx != null) fallbackHitCount++;
      }
      lastTouch = ui.Offset(x, y);
      lastHitBoxIdx = bestIdx;
      if (bestIdx != null) {
        hitCount++;
        if (exact) {
          exactHitCount++;
        } else {
          slopHitCount++;
        }
      } else {
        missCount++;
      }
    }
    return bestIdx;
  }

  /// Найти бокс оригинала, парный к [boxIdx] (по общему `stackId`).
  exp.ExpWordBox? pairedOriginalOf(int boxIdx) {
    final l = _layout;
    if (l == null || boxIdx < 0 || boxIdx >= l.boxes.length) return null;
    final b = l.boxes[boxIdx];
    if (b.tier == 1) return b;
    final sid = b.stackId;
    if (sid == 0xFFFFFFFF) return null;
    // В раскладке оригинал идёт сразу за переводом (или в пределах ±2).
    final start = math.max(0, boxIdx - 2);
    final end = math.min(l.boxes.length - 1, boxIdx + 2);
    for (var i = start; i <= end; i++) {
      final cand = l.boxes[i];
      if (cand.tier == 1 && cand.stackId == sid) return cand;
    }
    for (final cand in l.boxes) {
      if (cand.tier == 1 && cand.stackId == sid) return cand;
    }
    return null;
  }

  bool startSelectionAt(double x, double y) {
    final idx = hitTest(x, y);
    if (idx == null) {
      if (_debugOverlay) notifyListeners();
      return false;
    }
    _anchorBoxIdx = idx;
    _focusBoxIdx = idx;
    _dragging = true;
    _recomputeSelection();
    _bumpUi();
    notifyListeners();
    return true;
  }

  void updateSelectionAt(double x, double y) {
    if (!_dragging || _anchorBoxIdx == null) return;
    final idx = hitTest(x, y, slop: 14.0);
    if (idx == null) {
      if (_debugOverlay) notifyListeners();
      return;
    }
    if (idx == _focusBoxIdx) {
      if (_debugOverlay) notifyListeners();
      return;
    }
    _focusBoxIdx = idx;
    _recomputeSelection();
    notifyListeners();
  }

  void endSelection() {
    if (!_dragging) return;
    _dragging = false;
    _bumpUi();
    notifyListeners();
  }

  void clearSelection() {
    if (!hasSelection && !_dragging) return;
    _anchorBoxIdx = null;
    _focusBoxIdx = null;
    _dragging = false;
    _selectedIndices = const {};
    _bumpUi();
    notifyListeners();
  }

  void _recomputeSelection() {
    final l = _layout;
    final a = _anchorBoxIdx;
    final f = _focusBoxIdx;
    if (l == null || a == null || f == null) {
      _selectedIndices = const {};
      return;
    }
    final anchor = l.boxes[a];
    final focus = l.boxes[f];
    final lo = math.min(anchor.stackId, focus.stackId);
    final hi = math.max(anchor.stackId, focus.stackId);
    final anchorTier = anchor.tier;

    var startIdx = 0;
    var endIdx = l.boxes.length - 1;
    if (lo < _stackFirstBox.length &&
        hi < _stackLastBox.length &&
        _stackFirstBox[lo] >= 0 &&
        _stackLastBox[hi] >= 0) {
      startIdx = _stackFirstBox[lo];
      endIdx = _stackLastBox[hi];
    }

    final out = <int>{};
    for (var i = startIdx; i <= endIdx; i++) {
      final b = l.boxes[i];
      if (b.tier == 2) continue;
      if (b.stackId < lo || b.stackId > hi) continue;
      if (_scope == SelectionScope.tierOnly && b.tier != anchorTier) continue;
      out.add(i);
    }
    _selectedIndices = out;
  }

  /// Первый бокс с номером Стронга в текущем выделении (для карточки Стронга).
  exp.ExpWordBox? primaryStrongBox() {
    final l = _layout;
    if (l == null || _selectedIndices.isEmpty) return null;
    final sorted = _selectedIndices.toList()..sort();
    for (final idx in sorted) {
      final b = l.boxes[idx];
      if (b.tier == 1 && b.strong.isNotEmpty) return b;
    }
    for (final idx in sorted) {
      final paired = pairedOriginalOf(idx);
      if (paired != null && paired.strong.isNotEmpty) return paired;
    }
    return null;
  }

  /// Текст текущего выделения для буфера обмена.
  String selectedText() {
    final l = _layout;
    if (l == null || _selectedIndices.isEmpty) return '';
    final sorted = _selectedIndices.toList()..sort();
    final trans = <String>[];
    final orig = <String>[];
    for (final idx in sorted) {
      final b = l.boxes[idx];
      if (b.tier == 0) {
        trans.add(b.text);
      } else if (b.tier == 1) {
        orig.add(b.text);
      }
    }
    if (trans.isNotEmpty && orig.isNotEmpty) {
      return '${trans.join(' ')}\n${orig.join(' ')}';
    }
    return trans.isNotEmpty ? trans.join(' ') : orig.join(' ');
  }

  /// Все ID токенов, попавших в текущее выделение.
  List<int> selectedTokenIds() {
    final l = _layout;
    if (l == null || _selectedIndices.isEmpty) return const [];
    final sorted = _selectedIndices.toList()..sort();
    final ids = <int>[];
    for (final idx in sorted) {
      ids.addAll(l.boxes[idx].tokenIds);
    }
    return ids;
  }
}

/// Замер `FrameTimings` для скролла и драга выделения.
class InterlinearPerfReport {
  const InterlinearPerfReport({
    required this.tag,
    required this.frames,
    required this.wallSec,
    required this.fps,
    required this.buildAvgMs,
    required this.buildP95Ms,
    required this.rasterAvgMs,
    required this.rasterP95Ms,
    required this.over8Count,
    required this.over16Count,
  });

  final String tag;
  final int frames;
  final double wallSec;
  final double fps;
  final double buildAvgMs;
  final double buildP95Ms;
  final double rasterAvgMs;
  final double rasterP95Ms;
  final int over8Count;
  final int over16Count;

  String toCompactLine() {
    final p8 = frames == 0 ? 0.0 : 100.0 * over8Count / frames;
    final p16 = frames == 0 ? 0.0 : 100.0 * over16Count / frames;
    return '$tag: $frames frames/${wallSec.toStringAsFixed(2)}s '
        '~${fps.toStringAsFixed(1)}fps | '
        'build avg ${buildAvgMs.toStringAsFixed(2)} p95 ${buildP95Ms.toStringAsFixed(2)}ms | '
        'raster avg ${rasterAvgMs.toStringAsFixed(2)} p95 ${rasterP95Ms.toStringAsFixed(2)}ms | '
        '>8.3ms $over8Count (${p8.toStringAsFixed(1)}%) '
        '>16.7ms $over16Count (${p16.toStringAsFixed(1)}%)';
  }
}

class InterlinearPerfTracker {
  bool _active = false;
  String _tag = '';
  final List<Duration> _build = [];
  final List<Duration> _raster = [];
  final List<Duration> _span = [];
  int _vsyncStartUs = 0;
  int _vsyncEndUs = 0;
  bool _attached = false;

  bool get active => _active;

  void attach() {
    if (_attached) return;
    _attached = true;
    SchedulerBinding.instance.addTimingsCallback(_onTimings);
  }

  void detach() {
    if (!_attached) return;
    _attached = false;
    SchedulerBinding.instance.removeTimingsCallback(_onTimings);
  }

  void _onTimings(List<FrameTiming> timings) {
    if (!_active) return;
    for (final t in timings) {
      _build.add(t.buildDuration);
      _raster.add(t.rasterDuration);
      _span.add(t.totalSpan);
      final s = t.timestampInMicroseconds(ui.FramePhase.vsyncStart);
      final e = t.timestampInMicroseconds(ui.FramePhase.rasterFinish);
      if (_vsyncStartUs == 0 || s < _vsyncStartUs) _vsyncStartUs = s;
      if (e > _vsyncEndUs) _vsyncEndUs = e;
    }
  }

  void start(String tag) {
    attach();
    _tag = tag;
    _build.clear();
    _raster.clear();
    _span.clear();
    _vsyncStartUs = 0;
    _vsyncEndUs = 0;
    _active = true;
  }

  InterlinearPerfReport? stop() {
    if (!_active) return null;
    _active = false;
    final n = _raster.length;
    if (n == 0) {
      return InterlinearPerfReport(
        tag: _tag,
        frames: 0,
        wallSec: 0,
        fps: 0,
        buildAvgMs: 0,
        buildP95Ms: 0,
        rasterAvgMs: 0,
        rasterP95Ms: 0,
        over8Count: 0,
        over16Count: 0,
      );
    }
    double avg(List<Duration> list) =>
        list.fold<int>(0, (s, d) => s + d.inMicroseconds) / list.length / 1000;
    double p95(List<Duration> list) {
      final sorted = [...list]..sort((a, b) => a.compareTo(b));
      final idx = ((sorted.length - 1) * 0.95).round();
      return sorted[idx].inMicroseconds / 1000;
    }

    final wallUs = _vsyncEndUs - _vsyncStartUs;
    final wallSec = wallUs > 0 ? wallUs / 1e6 : 0.0;
    final fps = wallSec > 0 ? n / wallSec : 0.0;
    return InterlinearPerfReport(
      tag: _tag,
      frames: n,
      wallSec: wallSec,
      fps: fps,
      buildAvgMs: avg(_build),
      buildP95Ms: p95(_build),
      rasterAvgMs: avg(_raster),
      rasterP95Ms: p95(_raster),
      over8Count: _span.where((d) => d.inMicroseconds > 8300).length,
      over16Count: _span.where((d) => d.inMicroseconds > 16700).length,
    );
  }
}
