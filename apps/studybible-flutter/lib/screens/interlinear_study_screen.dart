/// Экран изучения интерлинеара на движке `studybible-text` (ADR 0021 / OQ 36).
///
/// Проверка жизнеспособности архитектуры «Rust считает вёрстку, оболочка только
/// рисует»:
/// - ВЗ иврит (RTL: Руфь, Иона) и НЗ греческий (LTR: Титу, Ефесянам);
/// - токенное выделение пальцем (long-press + drag) в режимах «Ярус» / «Колонки»;
/// - карточка Стронга через штатный `showStrongCard`;
/// - телеметрия архитектуры: `rust_layout_us`, `ffi_overhead_ms`, перевёрстка
///   при смене главы/кегля, fps и raster p95 при скролле и драге.
library;

import 'dart:async';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';

import '../data.dart';
import '../interlinear/interlinear_controller.dart';
import '../interlinear/interlinear_view.dart';
import '../l10n.dart';
import '../reader/reader_dialogs.dart';
import '../src/rust/api/experimental.dart' as exp;
import '../src/rust/frb_generated.dart';
import '../theme.dart';

class _InterlinearBook {
  const _InterlinearBook({
    required this.code,
    required this.titleRu,
    required this.titleEn,
    required this.asset,
    required this.langTag,
  });

  final String code;
  final String titleRu;
  final String titleEn;
  final String asset;
  final String langTag;
}

const List<_InterlinearBook> _kBooks = [
  _InterlinearBook(
    code: 'RUT',
    titleRu: 'Руфь',
    titleEn: 'Ruth',
    asset: 'assets/interlinear/08-RUT.usfm',
    langTag: 'ВЗ · иврит',
  ),
  _InterlinearBook(
    code: 'JON',
    titleRu: 'Иона',
    titleEn: 'Jonah',
    asset: 'assets/interlinear/32-JON.usfm',
    langTag: 'ВЗ · иврит',
  ),
  _InterlinearBook(
    code: 'TIT',
    titleRu: 'Титу',
    titleEn: 'Titus',
    asset: 'assets/interlinear/57-TIT.usfm',
    langTag: 'НЗ · греч.',
  ),
  _InterlinearBook(
    code: 'EPH',
    titleRu: 'Ефесянам',
    titleEn: 'Ephesians',
    asset: 'assets/interlinear/50-EPH.usfm',
    langTag: 'НЗ · греч.',
  ),
];

enum _FontScalePreset {
  small('S', 14.0, 10.5),
  normal('M', 17.0, 13.0),
  large('L', 22.0, 16.5);

  const _FontScalePreset(this.label, this.transSize, this.interSize);
  final String label;
  final double transSize;
  final double interSize;
}

class InterlinearStudyScreen extends StatefulWidget {
  const InterlinearStudyScreen({super.key});

  @override
  State<InterlinearStudyScreen> createState() => _InterlinearStudyScreenState();
}

class _InterlinearStudyScreenState extends State<InterlinearStudyScreen> {
  static int? _cachedTransFontId;
  static int? _cachedHebrewFontId;

  final InterlinearController _controller = InterlinearController();
  final InterlinearPerfTracker _perf = InterlinearPerfTracker();
  final ScrollController _scroll = ScrollController();
  final ValueNotifier<double> _scrollOffset = ValueNotifier(0);

  _InterlinearBook _book = _kBooks.first;
  List<int> _chapters = const [1];
  int _chapter = 1;
  _FontScalePreset _fontPreset = _FontScalePreset.normal;

  bool _loading = true;
  bool _measuring = false;
  bool _showBenchPanel = true;
  String _status = 'Инициализация…';
  String _benchLog = '';
  double _lastWidth = 0;

  @override
  void initState() {
    super.initState();
    _scroll.addListener(() => _scrollOffset.value = _scroll.offset);
    _perf.attach();
    _bootstrap();
  }

  @override
  void dispose() {
    _perf.detach();
    _scroll.dispose();
    _scrollOffset.dispose();
    _controller.dispose();
    super.dispose();
  }

  Future<void> _ensureFonts() async {
    if (!RustLib.instance.initialized) {
      await RustLib.init();
    }
    if (_cachedTransFontId != null &&
        _cachedTransFontId! > 0 &&
        _cachedHebrewFontId != null &&
        _cachedHebrewFontId! > 0) {
      return;
    }

    Future<int> loadFont(String asset, String family) async {
      final bytes = await rootBundle.load(asset);
      final data = bytes.buffer.asUint8List();
      final loader = FontLoader(family)..addFont(Future.value(bytes));
      await loader.load();
      final id = await exp.expRegisterFont(bytes: data);
      if (id == 0) {
        throw StateError('Не удалось зарегистрировать шрифт $asset (font_id=0)');
      }
      return id;
    }

    _cachedTransFontId = await loadFont(
      'assets/fonts/GentiumBookPlus-Regular.ttf',
      'ExpGentium',
    );
    _cachedHebrewFontId = await loadFont(
      'assets/fonts/NotoSerifHebrew.ttf',
      'ExpHebrew',
    );
  }

  Future<void> _bootstrap() async {
    try {
      await _ensureFonts();
      await _loadBook(_book);
    } catch (e) {
      if (!mounted) return;
      setState(() {
        _loading = false;
        _status = 'Ошибка: $e';
      });
    }
  }

  Future<void> _loadBook(_InterlinearBook next, {int? targetChapter}) async {
    setState(() {
      _loading = true;
      _book = next;
      _status = 'Загрузка ${next.titleRu}…';
    });
    final sw = Stopwatch()..start();
    final usfm = await rootBundle.loadString(next.asset);
    final tokens = await exp.expLoadBook(usfm: usfm);
    final chs = await exp.expBookChapters();
    sw.stop();

    final chapterList = chs.map((e) => e).toList();
    final ch = (targetChapter != null && chapterList.contains(targetChapter))
        ? targetChapter
        : (chapterList.isNotEmpty ? chapterList.first : 1);

    // ignore: avoid_print
    print(
      'EXP-ARCH load book=${next.code} usfm_kb=${(usfm.length / 1024).toStringAsFixed(1)} '
      'tokens=$tokens chapters=${chapterList.length} load_ms=${sw.elapsedMilliseconds}',
    );

    if (!mounted) return;
    setState(() {
      _chapters = chapterList;
      _chapter = ch;
    });
    await _layoutCurrent(resetScroll: true);
  }

  Future<void> _layoutCurrent({bool resetScroll = false}) async {
    final tFont = _cachedTransFontId ?? 0;
    final hFont = _cachedHebrewFontId ?? 0;
    // Валидация: id 0 зарезервирован под «ошибку» в Rust.
    // Если какой-то шрифт не зарегистрирован (id=0), показываем ошибку вместо молчаливого падения.
    if (tFont == 0 || hFont == 0 || !mounted) {
      if (!mounted) return;
      setState(() {
        _loading = false;
        _status = 'Шрифты не зарегистрированы: вызовите _ensureFonts()';
      });
      return;
    }
    final width = (MediaQuery.of(context).size.width - 24).clamp(240.0, 1400.0);
    _lastWidth = width;

    final sw = Stopwatch()..start();
    final layout = await exp.expLayoutChapter(
      chapter: _chapter,
      width: width,
      translationFont: tFont,
      hebrewFont: hFont,
      greekFont: tFont,
      translationSize: _fontPreset.transSize,
      interlinearSize: _fontPreset.interSize,
    );
    sw.stop();

    if (!mounted) return;
    if (layout == null) {
      setState(() {
        _loading = false;
        _status = '${_book.titleRu} гл. $_chapter: нет данных';
      });
      return;
    }

    final totalMs = sw.elapsedMicroseconds / 1000.0;
    final rustMs = layout.rustLayoutUs.toDouble() / 1000.0;
    final ffiMs = (totalMs - rustMs).clamp(0.0, totalMs);
    var textBytes = 0;
    for (final b in layout.boxes) {
      textBytes += b.text.length + b.strong.length + b.lemma.length + b.morph.length;
    }
    // Грубая оценка сериализованного объёма: ~72 Б скаляров на бокс + строки.
    final payloadKb = (layout.boxes.length * 72 + textBytes) / 1024.0;

    // Проверка паритета ширин слов harfrust vs Skia (первые 8 боксов оригинала).
    final maxDiffPct = _probeWidthParity(layout, hFont);

    final archLine =
        'EXP-ARCH layout book=${_book.code} ch=$_chapter font=${_fontPreset.label} '
        'boxes=${layout.boxes.length} h=${layout.height.toStringAsFixed(0)} '
        'rust_ms=${rustMs.toStringAsFixed(2)} ffi_ms=${ffiMs.toStringAsFixed(2)} '
        'total_ms=${totalMs.toStringAsFixed(2)} payload_kb=${payloadKb.toStringAsFixed(1)} '
        'cache=${layout.cacheHits}h/${layout.cacheMisses}m parity_max=${maxDiffPct.toStringAsFixed(2)}%';
    // ignore: avoid_print
    print(archLine);

    _controller.setLayout(layout);
    if (resetScroll && _scroll.hasClients) {
      _scroll.jumpTo(0);
    }
    setState(() {
      _loading = false;
      _status =
          '${_book.titleRu} $_chapter · ${layout.boxes.length} боксов · '
          'Rust ${rustMs.toStringAsFixed(1)} мс + FFI ${ffiMs.toStringAsFixed(1)} мс · '
          'паритет ≤${maxDiffPct.toStringAsFixed(2)}%';
    });
  }

  double _probeWidthParity(exp.ExpChapterLayout layout, int hebrewFontId) {
    var maxPct = 0.0;
    var checked = 0;
    for (final b in layout.boxes) {
      if (b.tier != 1 || b.wordWidth <= 0 || checked >= 12) continue;
      final fam = b.fontId == hebrewFontId ? 'ExpHebrew' : 'ExpGentium';
      final builder = ui.ParagraphBuilder(
        ui.ParagraphStyle(
          fontFamily: fam,
          fontSize: b.size,
          textAlign: ui.TextAlign.left,
          textDirection: b.rtl ? ui.TextDirection.rtl : ui.TextDirection.ltr,
        ),
      )
        ..pushStyle(ui.TextStyle(fontFamily: fam, fontSize: b.size))
        ..addText(b.text);
      final p = builder.build()
        ..layout(const ui.ParagraphConstraints(width: double.infinity));
      final flt = p.maxIntrinsicWidth;
      p.dispose();
      final pct = ((flt - b.wordWidth) / b.wordWidth * 100.0).abs();
      if (pct > maxPct) maxPct = pct;
      checked++;
    }
    return maxPct;
  }

  /// Извлекает стандартные коды Стронга (`H8199`, `G2316`) из разметки
  /// unfoldingWord (`c:d:H8199`, `b:H3117`, `G35880` → `G3588`).
  static String _cleanStrong(String raw) {
    final matches = RegExp(r'[HG]\d+').allMatches(raw.toUpperCase());
    final codes = <String>[];
    for (final m in matches) {
      var code = m.group(0)!;
      // В НЗ unfoldingWord иногда 5 цифр с хвостовым нулём (G35880 -> G3588).
      if (code.length == 6 && code.endsWith('0')) {
        code = code.substring(0, 5);
      }
      if (!codes.contains(code)) codes.add(code);
    }
    return codes.isEmpty ? raw : codes.join(' ');
  }

  void _openStrongFor(exp.ExpWordBox box, exp.ExpWordBox? pairedOriginal) {
    final target = (pairedOriginal != null && pairedOriginal.strong.isNotEmpty)
        ? pairedOriginal
        : box;
    if (target.strong.isEmpty) {
      ScaffoldMessenger.of(context).showSnackBar(
        SnackBar(
          duration: const Duration(seconds: 2),
          content: Text(
            '«${target.text}» — ${tr('нет номера Стронга в разметке', 'no Strong number in markup')}',
          ),
        ),
      );
      return;
    }
    final cleanStrong = _cleanStrong(target.strong);
    final modPath = modulePathOf(mainModuleId());
    final attrs = [
      if (target.lemma.isNotEmpty) 'lemma="${target.lemma}"',
      if (target.morph.isNotEmpty) 'morph="${target.morph}"',
    ].join(' ');
    showStrongCard(
      context,
      cleanStrong,
      target.text,
      attrs: attrs,
      modulePath: modPath,
    );
  }

  /// Автоскролл текущей главы туда-обратно с замером кадров.
  Future<void> _measureScroll() async {
    if (_controller.layout == null || _measuring || !_scroll.hasClients) return;
    setState(() {
      _measuring = true;
      _benchLog = 'Замер скролла…';
    });
    _scroll.jumpTo(0);
    await Future.delayed(const Duration(milliseconds: 120));

    final maxScroll = _scroll.position.maxScrollExtent;
    if (maxScroll <= 10) {
      setState(() {
        _measuring = false;
        _benchLog = 'Глава короче экрана — скроллить нечего.';
      });
      return;
    }

    _perf.start('scroll_${_book.code}_ch$_chapter');
    final ms = (maxScroll / 2500 * 1000).clamp(1200, 20000).round();
    await _scroll.animateTo(
      maxScroll,
      duration: Duration(milliseconds: ms),
      curve: Curves.linear,
    );
    await _scroll.animateTo(
      0,
      duration: Duration(milliseconds: ms),
      curve: Curves.linear,
    );
    await Future.delayed(const Duration(milliseconds: 120));
    final report = _perf.stop();
    final line = report?.toCompactLine() ?? 'нет кадров';
    // ignore: avoid_print
    print('EXP-PERF $line');
    if (!mounted) return;
    setState(() {
      _measuring = false;
      _benchLog = line;
    });
  }

  /// Прогон архитектурных замеров: смена кеглей (S/M/L) + смена глав + скролл
  /// на текущей книге. Все числа пишутся в logcat с префиксами EXP-ARCH / EXP-PERF.
  Future<void> _runArchSuite() async {
    if (_measuring) return;
    setState(() {
      _measuring = true;
      _benchLog = 'Прогон архитектуры (кегли, главы, скролл)…';
    });
    final lines = <String>[];
    final origPreset = _fontPreset;
    final origChapter = _chapter;

    for (final preset in _FontScalePreset.values) {
      _fontPreset = preset;
      await _layoutCurrent(resetScroll: true);
      await Future.delayed(const Duration(milliseconds: 80));
      lines.add('font ${preset.label}: $_status');
    }
    _fontPreset = origPreset;

    for (final ch in _chapters.take(4)) {
      _chapter = ch;
      await _layoutCurrent(resetScroll: true);
      await Future.delayed(const Duration(milliseconds: 60));
    }
    _chapter = origChapter;
    await _layoutCurrent(resetScroll: true);

    if (!mounted) return;
    setState(() => _measuring = false);
    await _measureScroll();
    await _measureSelectionDrag();
    if (!mounted) return;
    setState(() {
      _benchLog = '${lines.join('\n')}\n$_benchLog';
    });
  }

  /// Покадровый прогон драга выделения по 60 точкам (ярус перевода → колонки):
  /// меряет реальную стоимость hit-test + перерисовки CustomPainter на 120 Гц.
  Future<void> _measureSelectionDrag() async {
    final layout = _controller.layout;
    if (layout == null || !mounted) return;
    final transBoxes = [
      for (final b in layout.boxes)
        if (b.tier == 0 && b.y < 700) b,
    ];
    if (transBoxes.length < 6) return;

    _controller.resetHitStats();
    _controller.setScope(SelectionScope.tierOnly);
    final first = transBoxes.first;
    _controller.startSelectionAt(
      first.x + first.width * 0.5,
      first.y + first.height * 0.5,
    );
    _perf.start('drag_${_book.code}_ch$_chapter');
    for (var step = 0; step < 60; step++) {
      final b = transBoxes[(step * transBoxes.length) ~/ 60];
      _controller.updateSelectionAt(
        b.x + b.width * 0.5,
        b.y + b.height * 0.5,
      );
      await Future.delayed(const Duration(milliseconds: 8));
    }
    final report = _perf.stop();
    _controller.endSelection();
    if (report != null) {
      final selLine =
          '${report.toCompactLine()} | sel_boxes=${_controller.selectedIndices.length} '
          'tokens=${_controller.selectedTokenIds().length} '
          'hit=${_controller.hitCount} (exact=${_controller.exactHitCount} slop=${_controller.slopHitCount}) '
          'miss=${_controller.missCount} '
          'hit_us_avg=${_controller.avgHitUs.toStringAsFixed(0)} max=${_controller.maxHitUs}';
      // ignore: avoid_print
      print('EXP-SEL $selLine');
      if (mounted) {
        setState(() => _benchLog = '$_benchLog\n$selLine');
      }
    }
  }

  void _onDragStart() {
    if (!_measuring) {
      _perf.start('drag_${_book.code}_ch$_chapter');
    }
  }

  void _onDragEnd() {
    if (_measuring) return;
    final report = _perf.stop();
    if (report == null) return;
    final selLine =
        '${report.toCompactLine()} | sel_boxes=${_controller.selectedIndices.length} '
        'tokens=${_controller.selectedTokenIds().length} '
        'hit=${_controller.hitCount} (exact=${_controller.exactHitCount} slop=${_controller.slopHitCount}) '
        'miss=${_controller.missCount} '
        'hit_us_avg=${_controller.avgHitUs.toStringAsFixed(0)} max=${_controller.maxHitUs}';
    // ignore: avoid_print
    print('EXP-SEL $selLine');
    if (mounted) {
      setState(() => _benchLog = selLine);
    }
  }

  @override
  Widget build(BuildContext context) {
    final p = context.palette;
    final currentWidth =
        (MediaQuery.of(context).size.width - 24).clamp(240.0, 1400.0);
    if (!_loading &&
        _lastWidth > 0 &&
        (currentWidth - _lastWidth).abs() > 2.0) {
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (mounted) _layoutCurrent();
      });
    }

    return Scaffold(
      appBar: AppBar(
        title: Text(tr('Подстрочник · studybible-text', 'Interlinear · studybible-text')),
        actions: [
          PopupMenuButton<_FontScalePreset>(
            tooltip: tr('Размер шрифта', 'Font size'),
            initialValue: _fontPreset,
            onSelected: (v) {
              setState(() => _fontPreset = v);
              _layoutCurrent();
            },
            itemBuilder: (_) => [
              for (final f in _FontScalePreset.values)
                PopupMenuItem(
                  value: f,
                  child: Text('${f.label} (${f.transSize.toInt()}/${f.interSize.toStringAsFixed(1)} pt)'),
                ),
            ],
            child: Padding(
              padding: const EdgeInsets.symmetric(horizontal: 10),
              child: Center(
                child: Text(
                  _fontPreset.label,
                  style: TextStyle(
                    fontWeight: FontWeight.w700,
                    color: p.accent,
                  ),
                ),
              ),
            ),
          ),
          IconButton(
            tooltip: tr('Панель замеров', 'Benchmarks'),
            icon: Icon(
              _showBenchPanel ? Icons.speed : Icons.speed_outlined,
              color: _showBenchPanel ? p.accent : p.muted,
            ),
            onPressed: () => setState(() => _showBenchPanel = !_showBenchPanel),
          ),
        ],
      ),
      body: Column(
        children: [
          _bookAndChapterBar(p),
          if (_showBenchPanel) _benchmarkBar(p),
          Expanded(
            child: _loading || _controller.layout == null
                ? Center(
                    child: Column(
                      mainAxisSize: MainAxisSize.min,
                      children: [
                        const CircularProgressIndicator(),
                        const SizedBox(height: 12),
                        Text(_status, style: TextStyle(color: p.muted)),
                      ],
                    ),
                  )
                : InterlinearView(
                    layout: _controller.layout!,
                    controller: _controller,
                    scrollController: _scroll,
                    scrollOffset: _scrollOffset,
                    hebrewFontId: _cachedHebrewFontId ?? 0,
                    onWordTap: _openStrongFor,
                    onDragStart: _onDragStart,
                    onDragEnd: _onDragEnd,
                  ),
          ),
          ListenableBuilder(
            listenable: _controller.uiVersion,
            builder: (ctx, _) => _controller.hasSelection
                ? _selectionBar(p)
                : const SizedBox.shrink(),
          ),
        ],
      ),
    );
  }

  Widget _bookAndChapterBar(Palette p) {
    return Container(
      decoration: BoxDecoration(
        color: p.card,
        border: Border(bottom: BorderSide(color: p.edge)),
      ),
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 6),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          SingleChildScrollView(
            scrollDirection: Axis.horizontal,
            child: Row(
              children: [
                for (final b in _kBooks)
                  Padding(
                    padding: const EdgeInsets.only(right: 6),
                    child: ChoiceChip(
                      visualDensity: VisualDensity.compact,
                      label: Text('${tr(b.titleRu, b.titleEn)} (${b.langTag})'),
                      selected: b.code == _book.code,
                      onSelected: _measuring
                          ? null
                          : (_) {
                              if (b.code != _book.code) _loadBook(b);
                            },
                    ),
                  ),
              ],
            ),
          ),
          const SizedBox(height: 4),
          SingleChildScrollView(
            scrollDirection: Axis.horizontal,
            child: Row(
              children: [
                Text(
                  tr('Глава:', 'Ch:'),
                  style: TextStyle(fontSize: 12, color: p.muted),
                ),
                const SizedBox(width: 6),
                for (final ch in _chapters)
                  Padding(
                    padding: const EdgeInsets.only(right: 4),
                    child: InkWell(
                      borderRadius: BorderRadius.circular(6),
                      onTap: _measuring
                          ? null
                          : () {
                              if (_chapter == ch) return;
                              setState(() => _chapter = ch);
                              _layoutCurrent(resetScroll: true);
                            },
                      child: Container(
                        padding: const EdgeInsets.symmetric(
                          horizontal: 10,
                          vertical: 4,
                        ),
                        decoration: BoxDecoration(
                          color: _chapter == ch
                              ? p.accent.withValues(alpha: 0.16)
                              : Colors.transparent,
                          borderRadius: BorderRadius.circular(6),
                          border: Border.all(
                            color: _chapter == ch ? p.accent : p.edge,
                          ),
                        ),
                        child: Text(
                          '$ch',
                          style: TextStyle(
                            fontSize: 13,
                            fontWeight: _chapter == ch
                                ? FontWeight.w700
                                : FontWeight.w400,
                            color: _chapter == ch ? p.accent : p.ink,
                          ),
                        ),
                      ),
                    ),
                  ),
              ],
            ),
          ),
        ],
      ),
    );
  }

  Widget _benchmarkBar(Palette p) {
    return Container(
      width: double.infinity,
      decoration: BoxDecoration(
        color: p.card.withValues(alpha: 0.7),
        border: Border(bottom: BorderSide(color: p.edge)),
      ),
      padding: const EdgeInsets.fromLTRB(12, 6, 12, 6),
      child: Column(
        crossAxisAlignment: CrossAxisAlignment.start,
        children: [
          Text(_status, style: TextStyle(fontSize: 11.5, color: p.muted)),
          const SizedBox(height: 4),
          Wrap(
            spacing: 6,
            runSpacing: 4,
            crossAxisAlignment: WrapCrossAlignment.center,
            children: [
              FilledButton.tonal(
                style: FilledButton.styleFrom(
                  visualDensity: VisualDensity.compact,
                  padding: const EdgeInsets.symmetric(horizontal: 10),
                ),
                onPressed: _measuring ? null : _measureScroll,
                child: Text(
                  _measuring ? tr('Замер…', 'Measuring…') : tr('Скролл FPS', 'Scroll FPS'),
                  style: const TextStyle(fontSize: 12),
                ),
              ),
              OutlinedButton(
                style: OutlinedButton.styleFrom(
                  visualDensity: VisualDensity.compact,
                  padding: const EdgeInsets.symmetric(horizontal: 10),
                ),
                onPressed: _measuring ? null : _runArchSuite,
                child: Text(
                  tr('Арх-прогон', 'Arch suite'),
                  style: const TextStyle(fontSize: 12),
                ),
              ),
              ListenableBuilder(
                listenable: _controller.uiVersion,
                builder: (_, _) => FilterChip(
                  visualDensity: VisualDensity.compact,
                  label: Text(
                    tr('Сетка hit-test', 'Hit grid'),
                    style: const TextStyle(fontSize: 11.5),
                  ),
                  selected: _controller.debugOverlay,
                  onSelected: _controller.setDebugOverlay,
                ),
              ),
            ],
          ),
          if (_benchLog.isNotEmpty) ...[
            const SizedBox(height: 4),
            Text(
              _benchLog,
              style: TextStyle(
                fontSize: 11,
                fontFamily: 'monospace',
                color: p.ink,
              ),
            ),
          ],
        ],
      ),
    );
  }

  Widget _selectionBar(Palette p) {
    final count = _controller.selectedIndices.length;
    final tokenCount = _controller.selectedTokenIds().length;
    final strongBox = _controller.primaryStrongBox();
    return SafeArea(
      top: false,
      child: Container(
        decoration: BoxDecoration(
          color: p.card,
          border: Border(top: BorderSide(color: p.edge)),
        ),
        padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Row(
              children: [
                Expanded(
                  child: Text(
                    tr(
                      'Выделено: $count бокс. · $tokenCount ток.',
                      'Selected: $count boxes · $tokenCount tok.',
                    ),
                    style: TextStyle(
                      fontSize: 12.5,
                      fontWeight: FontWeight.w600,
                      color: p.ink,
                    ),
                  ),
                ),
                SegmentedButton<SelectionScope>(
                  style: SegmentedButton.styleFrom(
                    visualDensity: VisualDensity.compact,
                    textStyle: const TextStyle(fontSize: 11.5),
                  ),
                  segments: [
                    ButtonSegment(
                      value: SelectionScope.tierOnly,
                      label: Text(tr('Ярус', 'Tier')),
                    ),
                    ButtonSegment(
                      value: SelectionScope.column,
                      label: Text(tr('Колонки', 'Columns')),
                    ),
                  ],
                  selected: {_controller.scope},
                  onSelectionChanged: (s) => _controller.setScope(s.first),
                ),
              ],
            ),
            const SizedBox(height: 6),
            Row(
              children: [
                FilledButton.icon(
                  style: FilledButton.styleFrom(
                    visualDensity: VisualDensity.compact,
                  ),
                  onPressed: strongBox == null
                      ? null
                      : () => _openStrongFor(strongBox, strongBox),
                  icon: const Icon(Icons.menu_book_outlined, size: 16),
                  label: Text(
                    strongBox == null
                        ? tr('Стронг', 'Strong')
                        : _cleanStrong(strongBox.strong),
                  ),
                ),
                const SizedBox(width: 8),
                OutlinedButton.icon(
                  style: OutlinedButton.styleFrom(
                    visualDensity: VisualDensity.compact,
                  ),
                  onPressed: () {
                    final txt = _controller.selectedText();
                    if (txt.isEmpty) return;
                    Clipboard.setData(ClipboardData(text: txt));
                    ScaffoldMessenger.of(context).showSnackBar(
                      SnackBar(
                        duration: const Duration(seconds: 2),
                        content: Text(tr('Скопировано: $txt', 'Copied: $txt')),
                      ),
                    );
                  },
                  icon: const Icon(Icons.copy, size: 16),
                  label: Text(tr('Копировать', 'Copy')),
                ),
                const Spacer(),
                IconButton(
                  tooltip: tr('Сбросить выделение', 'Clear selection'),
                  icon: const Icon(Icons.close),
                  onPressed: _controller.clearSelection,
                ),
              ],
            ),
          ],
        ),
      ),
    );
  }
}
