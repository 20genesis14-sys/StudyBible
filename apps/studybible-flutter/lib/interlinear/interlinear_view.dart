/// Виджет и CustomPainter экспериментального интерлинеара на `studybible-text`
/// (ADR 0021 / OQ 36): рисует боксы из Rust, поддерживает короткий тап (Стронг)
/// и long-press + drag выделение по токенам с автоскроллом у краёв.
library;

import 'dart:async';
import 'dart:collection';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../src/rust/api/experimental.dart' as exp;
import '../theme.dart';
import 'interlinear_controller.dart';

class InterlinearView extends StatefulWidget {
  const InterlinearView({
    super.key,
    required this.layout,
    required this.controller,
    required this.scrollController,
    required this.scrollOffset,
    required this.hebrewFontId,
    required this.onWordTap,
    this.onDragStart,
    this.onDragEnd,
    this.horizontalPadding = 12.0,
  });

  final exp.ExpChapterLayout layout;
  final InterlinearController controller;
  final ScrollController scrollController;
  final ValueNotifier<double> scrollOffset;
  final int hebrewFontId;
  final void Function(exp.ExpWordBox box, exp.ExpWordBox? pairedOriginal)
      onWordTap;
  final VoidCallback? onDragStart;
  final VoidCallback? onDragEnd;
  final double horizontalPadding;

  @override
  State<InterlinearView> createState() => _InterlinearViewState();
}

/// LRU-кэш `ui.Paragraph` с жёстким лимитом записей и освобождением
/// нативных ресурсов через [ui.Paragraph.dispose] при вытеснении.
class ParagraphLruCache {
  ParagraphLruCache({this.maxEntries = defaultMaxEntries});

  static const int defaultMaxEntries = 200;

  final int maxEntries;
  final LinkedHashMap<String, ui.Paragraph> _entries =
      LinkedHashMap<String, ui.Paragraph>();

  int get length => _entries.length;

  ui.Paragraph? get(String key) {
    final p = _entries.remove(key);
    if (p != null) {
      _entries[key] = p;
    }
    return p;
  }

  void put(String key, ui.Paragraph paragraph) {
    final existing = _entries.remove(key);
    if (existing != null && !identical(existing, paragraph)) {
      existing.dispose();
    }
    while (_entries.length >= maxEntries) {
      final oldestKey = _entries.keys.first;
      _entries.remove(oldestKey)?.dispose();
    }
    _entries[key] = paragraph;
  }

  void clear() {
    for (final p in _entries.values) {
      p.dispose();
    }
    _entries.clear();
  }
}

class _InterlinearViewState extends State<InterlinearView> {
  /// LRU-кэш `ui.Paragraph` (лимит 200 записей): живёт на уровне State,
  /// не пересоздаётся на скролле и при выделении; при вытеснении и смене
  /// темы/цветов освобождает нативные `ui.Paragraph` через `dispose()`.
  final ParagraphLruCache _paragraphCache = ParagraphLruCache();
  int _paletteSig = 0;

  Timer? _autoScrollTimer;
  double _autoScrollDelta = 0.0;
  Offset? _lastGlobalPos;

  @override
  void dispose() {
    _stopAutoScroll();
    _clearParagraphCache();
    super.dispose();
  }

  void _clearParagraphCache() {
    _paragraphCache.clear();
  }

  void _ensurePalette(Palette p) {
    final sig = Object.hash(p.ink, p.accent, p.muted, widget.hebrewFontId);
    if (sig != _paletteSig) {
      _clearParagraphCache();
      _paletteSig = sig;
    }
  }

  Offset _toLayoutCoords(Offset localInViewport) {
    return Offset(
      localInViewport.dx - widget.horizontalPadding,
      localInViewport.dy + widget.scrollOffset.value,
    );
  }

  void _handleTapUp(TapUpDetails d) {
    final pt = _toLayoutCoords(d.localPosition);
    final idx = widget.controller.hitTest(pt.dx, pt.dy);
    if (idx == null) {
      if (widget.controller.hasSelection) {
        widget.controller.clearSelection();
      } else if (widget.controller.debugOverlay) {
        // ignore: invalid_use_of_protected_member, invalid_use_of_visible_for_testing_member
        widget.controller.notifyListeners();
      }
      return;
    }
    if (widget.controller.hasSelection) {
      // Тап по невыделенному слову при активном выделении сбрасывает выделение,
      // тап по выделенному — открывает карточку Стронга.
      if (!widget.controller.selectedIndices.contains(idx)) {
        widget.controller.clearSelection();
        return;
      }
    }
    final box = widget.layout.boxes[idx];
    final orig = widget.controller.pairedOriginalOf(idx);
    widget.onWordTap(box, orig);
  }

  void _handleLongPressStart(LongPressStartDetails d) {
    final pt = _toLayoutCoords(d.localPosition);
    final started = widget.controller.startSelectionAt(pt.dx, pt.dy);
    if (started) {
      HapticFeedback.selectionClick();
      _lastGlobalPos = d.globalPosition;
      widget.onDragStart?.call();
    }
  }

  void _handleLongPressMove(LongPressMoveUpdateDetails d) {
    if (!widget.controller.isDragging) return;
    _lastGlobalPos = d.globalPosition;
    final pt = _toLayoutCoords(d.localPosition);
    widget.controller.updateSelectionAt(pt.dx, pt.dy);
    _updateAutoScroll(d.localPosition.dy);
  }

  void _handleLongPressEnd(LongPressEndDetails _) {
    _stopAutoScroll();
    if (widget.controller.isDragging) {
      widget.controller.endSelection();
      widget.onDragEnd?.call();
    }
  }

  void _updateAutoScroll(double localY) {
    final box = context.findRenderObject() as RenderBox?;
    if (box == null) return;
    final h = box.size.height;
    const edge = 56.0;
    if (localY < edge) {
      _autoScrollDelta = -((edge - localY) / edge * 14.0).clamp(3.0, 14.0);
      _startAutoScroll();
    } else if (localY > h - edge) {
      _autoScrollDelta = ((localY - (h - edge)) / edge * 14.0).clamp(3.0, 14.0);
      _startAutoScroll();
    } else {
      _stopAutoScroll();
    }
  }

  void _startAutoScroll() {
    if (_autoScrollTimer != null) return;
    _autoScrollTimer = Timer.periodic(const Duration(milliseconds: 16), (_) {
      if (!widget.scrollController.hasClients ||
          !widget.controller.isDragging) {
        _stopAutoScroll();
        return;
      }
      final pos = widget.scrollController.position;
      final next = (pos.pixels + _autoScrollDelta)
          .clamp(pos.minScrollExtent, pos.maxScrollExtent);
      if ((next - pos.pixels).abs() < 0.5) return;
      widget.scrollController.jumpTo(next);
      final gp = _lastGlobalPos;
      final rb = context.findRenderObject() as RenderBox?;
      if (gp != null && rb != null) {
        final lp = rb.globalToLocal(gp);
        final pt = _toLayoutCoords(lp);
        widget.controller.updateSelectionAt(pt.dx, pt.dy);
      }
    });
  }

  void _stopAutoScroll() {
    _autoScrollTimer?.cancel();
    _autoScrollTimer = null;
    _autoScrollDelta = 0.0;
  }

  @override
  Widget build(BuildContext context) {
    final palette = context.palette;
    _ensurePalette(palette);
    return LayoutBuilder(
      builder: (ctx, constraints) {
        final repaint = Listenable.merge([
          widget.scrollOffset,
          widget.controller,
        ]);
        return GestureDetector(
          behavior: HitTestBehavior.translucent,
          onTapUp: _handleTapUp,
          onLongPressStart: _handleLongPressStart,
          onLongPressMoveUpdate: _handleLongPressMove,
          onLongPressEnd: _handleLongPressEnd,
          child: SingleChildScrollView(
            controller: widget.scrollController,
            physics: const BouncingScrollPhysics(
              parent: AlwaysScrollableScrollPhysics(),
            ),
            child: Padding(
              padding: EdgeInsets.symmetric(
                horizontal: widget.horizontalPadding,
              ),
              child: SizedBox(
                width: double.infinity,
                height: widget.layout.height + 96,
                child: CustomPaint(
                  painter: InterlinearPainter(
                    layout: widget.layout,
                    controller: widget.controller,
                    scrollListenable: widget.scrollOffset,
                    repaint: repaint,
                    viewportHeight: constraints.maxHeight,
                    hebrewFontId: widget.hebrewFontId,
                    palette: palette,
                    paragraphCache: _paragraphCache,
                  ),
                ),
              ),
            ),
          ),
        );
      },
    );
  }
}

class InterlinearPainter extends CustomPainter {
  InterlinearPainter({
    required this.layout,
    required this.controller,
    required this.scrollListenable,
    required Listenable repaint,
    required this.viewportHeight,
    required this.hebrewFontId,
    required this.palette,
    required this.paragraphCache,
  }) : super(repaint: repaint);

  final exp.ExpChapterLayout layout;
  final InterlinearController controller;
  final ValueNotifier<double> scrollListenable;
  final double viewportHeight;
  final int hebrewFontId;
  final Palette palette;
  final ParagraphLruCache paragraphCache;

  ui.Paragraph paragraphFor(exp.ExpWordBox b) {
    // Кегль квантуется до 0.001pt (×1000 → int), чтобы коллизия ключа
    // была невозможна в принципе — toStringAsFixed(1) склеивал бы размеры,
    // различающиеся в сотых долях.
    final key = '${b.text}|${b.fontId}|${(b.size * 1000).round()}|${b.tier}';
    final cached = paragraphCache.get(key);
    if (cached != null) return cached;
    final fam = b.fontId == hebrewFontId ? 'ExpHebrew' : 'ExpGentium';
    final color = switch (b.tier) {
      0 => palette.ink,
      1 => palette.accent,
      _ => palette.muted,
    };
    final builder = ui.ParagraphBuilder(
      ui.ParagraphStyle(
        fontFamily: fam,
        fontSize: b.size,
        // Принудительно left: RTL-параграф при width=infinity иначе улетает вправо.
        textAlign: ui.TextAlign.left,
        textDirection: b.rtl ? ui.TextDirection.rtl : ui.TextDirection.ltr,
      ),
    )
      ..pushStyle(
        ui.TextStyle(
          fontFamily: fam,
          fontSize: b.size,
          color: color,
          fontWeight: b.tier == 2 ? FontWeight.bold : FontWeight.normal,
        ),
      )
      ..addText(b.text);
    final p = builder.build()
      ..layout(const ui.ParagraphConstraints(width: double.infinity));
    paragraphCache.put(key, p);
    return p;
  }

  @override
  void paint(Canvas canvas, Size size) {
    final scrollY = scrollListenable.value;
    final top = scrollY - 80;
    final bottom = scrollY + viewportHeight + 80;
    final selected = controller.selectedIndices;
    final debug = controller.debugOverlay;

    final selPaintTrans = Paint()
      ..color = palette.accent.withValues(alpha: 0.22);
    final selPaintOrig = Paint()
      ..color = palette.accent.withValues(alpha: 0.32);
    final debugBoxPaint = debug
        ? (Paint()
          ..style = PaintingStyle.stroke
          ..strokeWidth = 0.6
          ..color = palette.muted.withValues(alpha: 0.45))
        : null;

    final boxes = layout.boxes;
    for (var i = 0; i < boxes.length; i++) {
      final b = boxes[i];
      if (b.y + b.height + 12 < top || b.y > bottom) continue;

      if (selected.contains(i)) {
        final rect = RRect.fromRectAndRadius(
          Rect.fromLTWH(b.x - 2, b.y - 1, b.width + 4, b.height + 2),
          const Radius.circular(4),
        );
        canvas.drawRRect(rect, b.tier == 1 ? selPaintOrig : selPaintTrans);
      }
      if (debugBoxPaint != null && b.tier != 2) {
        canvas.drawRect(
          Rect.fromLTWH(b.x, b.y, b.width, b.height),
          debugBoxPaint,
        );
      }

      final p = paragraphFor(b);
      canvas.drawParagraph(p, Offset(b.x, b.y));
    }

    if (debug && controller.lastTouch != null) {
      final pt = controller.lastTouch!;
      final hitIdx = controller.lastHitBoxIdx;
      if (hitIdx != null && hitIdx >= 0 && hitIdx < boxes.length) {
        final hb = boxes[hitIdx];
        canvas.drawRect(
          Rect.fromLTWH(hb.x, hb.y, hb.width, hb.height),
          Paint()
            ..style = PaintingStyle.stroke
            ..strokeWidth = 1.6
            ..color = Colors.green,
        );
      }
      canvas.drawCircle(
        pt,
        5,
        Paint()..color = (hitIdx != null ? Colors.green : Colors.red),
      );
    }
  }

  @override
  bool shouldRepaint(InterlinearPainter old) =>
      old.layout != layout ||
      old.viewportHeight != viewportHeight ||
      old.palette != palette;
}
