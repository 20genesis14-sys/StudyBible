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
import 'package:flutter/scheduler.dart';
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

class _ParityProbeResult {
  const _ParityProbeResult({
    required this.total,
    required this.maxPct,
    required this.transCount,
    required this.transMaxPct,
    required this.origCount,
    required this.origMaxPct,
    required this.origFontFamily,
  });

  final int total;
  final double maxPct;
  final int transCount;
  final double transMaxPct;
  final int origCount;
  final double origMaxPct;
  final String origFontFamily;
}

class _InterlinearStudyScreenState extends State<InterlinearStudyScreen> {
  static int? _cachedTransFontId;
  static int? _cachedHebrewFontId;
  static final Set<String> _visitedChapters = <String>{};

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

  /// Поколение layout-вызовов. Каждый `_loadBook`/`_layoutCurrent` увеличивает
  /// счётчик; устаревший вызов после await отбрасывает результат целиком —
  /// частично применённое состояние хуже устаревшего.
  int _layoutGen = 0;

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
    final gen = ++_layoutGen;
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

    if (!mounted || gen != _layoutGen) return;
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
    final gen = ++_layoutGen;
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

    // Гонка быстрых переключений: если за время await пришёл более новый
    // вызов, этот результат устарел — отбрасываем целиком (ни setLayout,
    // ни setState, ни jumpTo не выполняются, состояние остаётся согласованным).
    if (!mounted || gen != _layoutGen) return;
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

    final visitKey = '${_book.code}:$_chapter';
    final isColdVisit = _visitedChapters.add(visitKey);

    // Проверка паритета ширин слов harfrust vs Skia: 50+ боксов равномерно
    // по всей главе, обе роли (перевод tier=0 и оригинал tier=1).
    final parity = _probeWidthParity(
      layout,
      transFontId: tFont,
      hebrewFontId: hFont,
      greekFontId: tFont,
    );

    final archLine =
        'EXP-ARCH layout book=${_book.code} ch=$_chapter font=${_fontPreset.label} '
        'visit=${isColdVisit ? 'cold' : 'warm'} '
        'boxes=${layout.boxes.length} h=${layout.height.toStringAsFixed(0)} '
        'rust_ms=${rustMs.toStringAsFixed(2)} ffi_ms=${ffiMs.toStringAsFixed(2)} '
        'total_ms=${totalMs.toStringAsFixed(2)} payload_kb=${payloadKb.toStringAsFixed(1)} '
        'cache=${layout.cacheHits}h/${layout.cacheMisses}m '
        'parity_max=${parity.maxPct.toStringAsFixed(2)}% '
        '(n=${parity.total} t0=${parity.transCount}:${parity.transMaxPct.toStringAsFixed(2)}% '
        't1=${parity.origCount}:${parity.origMaxPct.toStringAsFixed(2)}% '
        'orig_font=${parity.origFontFamily})';
    // ignore: avoid_print
    print(archLine);

    _controller.setLayout(layout);
    if (resetScroll && _scroll.hasClients) {
      _scroll.jumpTo(0);
    }
    setState(() {
      _loading = false;
      _status =
          '${_book.titleRu} $_chapter (${isColdVisit ? 'cold' : 'warm'}) · '
          '${layout.boxes.length} боксов · '
          'Rust ${rustMs.toStringAsFixed(1)} мс + FFI ${ffiMs.toStringAsFixed(1)} мс · '
          'паритет ≤${parity.maxPct.toStringAsFixed(2)}% (${parity.total} бокс.)';
    });
  }

  /// Равномерная выборка до [target] элементов по всей длине списка.
  static List<exp.ExpWordBox> _sampleEvenly(
    List<exp.ExpWordBox> items,
    int target,
  ) {
    if (items.length <= target || target <= 1) return items;
    final out = <exp.ExpWordBox>[];
    final last = items.length - 1;
    for (var i = 0; i < target; i++) {
      out.add(items[(i * last) ~/ (target - 1)]);
    }
    return out;
  }

  /// Проверка паритета ширин harfrust ↔ Skia по ≥50 боксам равномерно по главе
  /// для обеих тировых ролей: перевод (`tier == 0`) и оригинал (`tier == 1`).
  ///
  /// Еврейский оригинал идёт отдельным шрифтом `ExpHebrew` (`NotoSerifHebrew.ttf`),
  /// греческий и русский перевод используют `ExpGentium` (`GentiumBookPlus-Regular.ttf`,
  /// отдельного греческого TTF в `assets/fonts/` нет).
  _ParityProbeResult _probeWidthParity(
    exp.ExpChapterLayout layout, {
    required int transFontId,
    required int hebrewFontId,
    required int greekFontId,
  }) {
    final transBoxes = <exp.ExpWordBox>[];
    final origBoxes = <exp.ExpWordBox>[];
    for (final b in layout.boxes) {
      if (b.wordWidth <= 0) continue;
      if (b.tier == 0) {
        transBoxes.add(b);
      } else if (b.tier == 1) {
        origBoxes.add(b);
      }
    }

    final transSample = _sampleEvenly(transBoxes, 30);
    final origSample = _sampleEvenly(origBoxes, 30);

    String familyFor(exp.ExpWordBox b) {
      if (b.fontId == hebrewFontId) return 'ExpHebrew';
      if (b.fontId == greekFontId && greekFontId != transFontId) {
        return 'ExpGreek';
      }
      return 'ExpGentium';
    }

    double measureDiffPct(exp.ExpWordBox b) {
      final fam = familyFor(b);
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
      return ((flt - b.wordWidth) / b.wordWidth * 100.0).abs();
    }

    var transMax = 0.0;
    for (final b in transSample) {
      final pct = measureDiffPct(b);
      if (pct > transMax) transMax = pct;
    }

    var origMax = 0.0;
    var origFontFamily = 'ExpGentium';
    for (final b in origSample) {
      origFontFamily = familyFor(b);
      final pct = measureDiffPct(b);
      if (pct > origMax) origMax = pct;
    }

    return _ParityProbeResult(
      total: transSample.length + origSample.length,
      maxPct: transMax > origMax ? transMax : origMax,
      transCount: transSample.length,
      transMaxPct: transMax,
      origCount: origSample.length,
      origMaxPct: origMax,
      origFontFamily: origFontFamily,
    );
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

  /// Прогон архитектурных замеров: смена кеглей (S/M/L) + смена глав (холодный
  /// и прогретый FFI) + скролл + честный hitTest-прогон + драг выделения.
  /// Все числа пишутся в logcat с префиксами EXP-ARCH / EXP-PERF / EXP-HIT / EXP-SEL.
  Future<void> _runArchSuite() async {
    if (_measuring) return;
    setState(() {
      _measuring = true;
      _benchLog = 'Прогон архитектуры (кегли, главы, скролл, hitTest, драг)…';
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

    final suiteChapters = _chapters.take(4).toList();
    for (final ch in suiteChapters) {
      _chapter = ch;
      await _layoutCurrent(resetScroll: true);
      await Future.delayed(const Duration(milliseconds: 60));
    }
    // Повторный визит в 2-ю главу — прямой прогретый замер после холодного.
    if (suiteChapters.length >= 2) {
      _chapter = suiteChapters[1];
      await _layoutCurrent(resetScroll: true);
      await Future.delayed(const Duration(milliseconds: 60));
    }
    _chapter = origChapter;
    await _layoutCurrent(resetScroll: true);

    if (!mounted) return;
    setState(() => _measuring = false);
    await _measureScroll();
    final hitLine = _runHonestHitTestProbe();
    await _measureSelectionDrag();
    if (!mounted) return;
    setState(() {
      _benchLog = '${lines.join('\n')}\n$hitLine\n$_benchLog';
    });
  }

  /// Линейный оракул для проверки эквивалентности пространственного индекса.
  static int? _linearHitOracle(
    exp.ExpChapterLayout layout,
    double x,
    double y,
    double slop,
  ) {
    int? bestIdx;
    var bestD2 = double.infinity;
    final boxes = layout.boxes;
    for (var i = 0; i < boxes.length; i++) {
      final b = boxes[i];
      if (b.tier == 2) continue;
      final dx = x < b.x
          ? b.x - x
          : (x > b.x + b.width ? x - (b.x + b.width) : 0.0);
      final dy = y < b.y
          ? b.y - y
          : (y > b.y + b.height ? y - (b.y + b.height) : 0.0);
      if (dx == 0.0 && dy == 0.0) return i;
      if (slop > 0.0 && dx <= slop && dy <= slop) {
        final d2 = dx * dx + dy * dy;
        if (d2 < bestD2) {
          bestD2 = d2;
          bestIdx = i;
        }
      }
    }
    return bestIdx;
  }

  /// Честный hitTest-прогон по всей главе:
  /// - центры боксов (оба яруса);
  /// - смещения ±20% и ±40% ширины/высоты;
  /// - пробелы между соседними словами одной строки;
  /// - узкие слова (`< 3` символов: центр и ±35% ширины);
  /// - далёкие промахи за правым краем строки (проверка miss + fallback).
  String _runHonestHitTestProbe() {
    final layout = _controller.layout;
    if (layout == null) return 'EXP-HIT: no layout';

    final wordBoxes = <exp.ExpWordBox>[];
    final narrowBoxes = <exp.ExpWordBox>[];
    final byRow = <int, List<exp.ExpWordBox>>{};
    for (final b in layout.boxes) {
      if (b.tier == 2) continue;
      wordBoxes.add(b);
      if (b.text.runes.length < 3) {
        narrowBoxes.add(b);
      }
      (byRow[(b.y * 10.0).round()] ??= <exp.ExpWordBox>[]).add(b);
    }

    final sample = _sampleEvenly(wordBoxes, 40);
    final narrowSample = _sampleEvenly(narrowBoxes, 25);

    final gapPoints = <ui.Offset>[];
    final rowKeys = byRow.keys.toList()..sort();
    for (final rk in rowKeys) {
      final row = byRow[rk]!..sort((a, b) => a.x.compareTo(b.x));
      for (var i = 0; i + 1 < row.length; i++) {
        final a = row[i];
        final b = row[i + 1];
        final gap = b.x - (a.x + a.width);
        if (gap > 0.5) {
          gapPoints.add(ui.Offset(
            a.x + a.width + gap * 0.5,
            a.y + a.height * 0.5,
          ));
        }
      }
    }
    final sampledGaps = <ui.Offset>[];
    if (gapPoints.length <= 40) {
      sampledGaps.addAll(gapPoints);
    } else {
      final last = gapPoints.length - 1;
      for (var i = 0; i < 40; i++) {
        sampledGaps.add(gapPoints[(i * last) ~/ 39]);
      }
    }

    final probes = <({String kind, double x, double y})>[];
    for (final b in sample) {
      final cx = b.x + b.width * 0.5;
      final cy = b.y + b.height * 0.5;
      probes.add((kind: 'center', x: cx, y: cy));
      probes.add((kind: 'off20', x: cx - b.width * 0.2, y: cy - b.height * 0.2));
      probes.add((kind: 'off20', x: cx + b.width * 0.2, y: cy + b.height * 0.2));
      probes.add((kind: 'off40', x: cx - b.width * 0.4, y: cy - b.height * 0.4));
      probes.add((kind: 'off40', x: cx + b.width * 0.4, y: cy + b.height * 0.4));
    }
    for (final b in narrowSample) {
      final cx = b.x + b.width * 0.5;
      final cy = b.y + b.height * 0.5;
      probes.add((kind: 'narrow', x: cx, y: cy));
      probes.add((kind: 'narrow', x: cx - b.width * 0.35, y: cy));
      probes.add((kind: 'narrow', x: cx + b.width * 0.35, y: cy));
    }
    for (final pt in sampledGaps) {
      probes.add((kind: 'gap', x: pt.dx, y: pt.dy));
    }
    for (final b in _sampleEvenly(wordBoxes, 15)) {
      probes.add((kind: 'far', x: layout.width + 24.0, y: b.y + b.height * 0.5));
    }

    const probeSlop = 6.0;
    _controller.resetHitStats();
    final timesUs = <int>[];
    final results = <int?>[];
    var narrowTotal = 0;
    var narrowHits = 0;
    var gapTotal = 0;
    var gapHits = 0;

    for (final p in probes) {
      final idx = _controller.hitTest(p.x, p.y, slop: probeSlop);
      timesUs.add(_controller.lastHitUs);
      results.add(idx);
      if (p.kind == 'narrow') {
        narrowTotal++;
        if (idx != null) narrowHits++;
      } else if (p.kind == 'gap') {
        gapTotal++;
        if (idx != null) gapHits++;
      }
    }

    var mismatches = 0;
    for (var i = 0; i < probes.length; i++) {
      final p = probes[i];
      final expected = _linearHitOracle(layout, p.x, p.y, probeSlop);
      if (results[i] != expected) mismatches++;
    }

    final sortedUs = [...timesUs]..sort();
    final p95Us = sortedUs.isEmpty
        ? 0
        : sortedUs[((sortedUs.length - 1) * 0.95).round()];

    final line =
        'EXP-HIT book=${_book.code} ch=$_chapter probes=${probes.length} '
        'rows=${_controller.indexedRowCount} | '
        'hit=${_controller.hitCount} '
        '(exact=${_controller.exactHitCount} slop=${_controller.slopHitCount}) '
        'miss=${_controller.missCount} '
        'fb=${_controller.fallbackCalls}/${_controller.fallbackHitCount} | '
        'narrow=$narrowHits/$narrowTotal gap_slop=$gapHits/$gapTotal | '
        'hit_us_avg=${_controller.avgHitUs.toStringAsFixed(2)} p95=$p95Us '
        'max=${_controller.maxHitUs} | oracle_mismatch=$mismatches';
    // ignore: avoid_print
    print(line);
    return line;
  }

  /// Покадровый честный прогон драга выделения по 90 шагам (центры, ±20%/±40%
  /// смещения, узкие слова <3 символов и межсловесные пробелы) синхронно с vsync:
  /// меряет реальную стоимость hit-test + перерисовки CustomPainter на 120 Гц.
  Future<void> _measureSelectionDrag() async {
    final layout = _controller.layout;
    if (layout == null || !mounted) return;
    final visibleBoxes = [
      for (final b in layout.boxes)
        if (b.tier != 2 && b.y < 700) b,
    ];
    final transBoxes = [
      for (final b in visibleBoxes)
        if (b.tier == 0) b,
    ];
    if (transBoxes.length < 6) return;

    // Строим честную траекторию из 90 точек: центры, ±20%/±40%, пробелы и узкие слова.
    final path = <ui.Offset>[];
    const totalSteps = 90;
    for (var step = 0; step < totalSteps; step++) {
      final idx = (step * transBoxes.length) ~/ totalSteps;
      final b = transBoxes[idx];
      final cx = b.x + b.width * 0.5;
      final cy = b.y + b.height * 0.5;
      switch (step % 6) {
        case 0:
          path.add(ui.Offset(cx, cy));
        case 1:
          path.add(ui.Offset(cx + b.width * 0.2, cy - b.height * 0.2));
        case 2:
          path.add(ui.Offset(cx - b.width * 0.4, cy + b.height * 0.4));
        case 3:
          // Межсловесный пробел (если следующий бокс на той же строке).
          if (idx + 1 < transBoxes.length &&
              (transBoxes[idx + 1].y - b.y).abs() < 1.0) {
            final next = transBoxes[idx + 1];
            path.add(ui.Offset(
              (b.x + b.width + next.x) * 0.5,
              cy,
            ));
          } else {
            path.add(ui.Offset(cx + b.width * 0.4, cy - b.height * 0.4));
          }
        case 4:
          // Узкое слово (<3 символов), если есть рядом.
          final narrow = transBoxes.firstWhere(
            (cand) => cand.text.runes.length < 3 && cand.y >= b.y,
            orElse: () => b,
          );
          path.add(ui.Offset(
            narrow.x + narrow.width * 0.3,
            narrow.y + narrow.height * 0.5,
          ));
        default:
          path.add(ui.Offset(cx - b.width * 0.2, cy + b.height * 0.2));
      }
    }

    // A/B-замер внутри одного билда: одна и та же траектория драга
    // прогоняется дважды — сначала через пространственный индекс (IDX),
    // затем в режиме принудительного линейного скана (LIN, debug-флаг
    // forceLinearHitTest контроллера). Это даёт честное сравнение сторон
      // «до/после» в одной сборке, одной главой и одной траекторией.
      final first = transBoxes.first;
    final startX = first.x + first.width * 0.5;
    final startY = first.y + first.height * 0.5;

    // Прогрев обеих веток hitTest (indexed и linear) БЕЗ замера: иначе
    // первая измеренная сторона съедает JIT-компиляцию и A/B перекошен.
    // Прогоняем сокращённую траекторию в обоих режимах.
    for (final warmLinear in const [false, true]) {
      _controller.forceLinearHitTest = warmLinear;
      _controller.startSelectionAt(startX, startY);
      for (var wi = 0; wi < path.length; wi += 6) {
        if (!mounted) break;
        _controller.updateSelectionAt(path[wi].dx, path[wi].dy);
        SchedulerBinding.instance.scheduleFrame();
        await SchedulerBinding.instance.endOfFrame;
      }
      _controller.endSelection();
      if (!mounted) return;
    }

    for (final linear in const [false, true]) {
        _controller.forceLinearHitTest = linear;
        _controller.resetHitStats();
      _controller.setScope(SelectionScope.tierOnly);
      _controller.startSelectionAt(startX, startY);
      SchedulerBinding.instance.scheduleFrame();
      await SchedulerBinding.instance.endOfFrame;

        final mode = linear ? 'lin' : 'idx';
        _perf.start('drag_${mode}_${_book.code}_ch$_chapter');
        // Замер задержки «ввод → кадр построен»: время от вызова
          // updateSelectionAt (аналог события пальца) до завершения построения
          // кадра, несущего обновлённую подсветку. Не включает raster и
          // scanout — они отдельно в raster-частях report'а.
          final stepUs = <int>[];
        final stepSw = Stopwatch();
        for (final pt in path) {
          if (!mounted) break;
          stepSw
            ..reset()
            ..start();
          _controller.updateSelectionAt(pt.dx, pt.dy);
          SchedulerBinding.instance.scheduleFrame();
          await SchedulerBinding.instance.endOfFrame;
          stepSw.stop();
          stepUs.add(stepSw.elapsedMicroseconds);
        }
        await Future.delayed(const Duration(milliseconds: 80));
        final report = _perf.stop();
        _controller.endSelection();
        if (report != null) {
          final sortedStep = [...stepUs]..sort();
          final stepAvg = stepUs.isEmpty
              ? 0.0
              : stepUs.fold<int>(0, (s, v) => s + v) / stepUs.length;
          final stepP95 = sortedStep.isEmpty
              ? 0
              : sortedStep[((sortedStep.length - 1) * 0.95).round()];
          final stepMax = sortedStep.isEmpty ? 0 : sortedStep.last;
          final selLine =
              '${report.toCompactLine()} | mode=${linear ? 'linear' : 'indexed'} '
              'steps=${path.length} '
              'step_us_avg=${stepAvg.toStringAsFixed(0)} '
              'p95=$stepP95 max=$stepMax '
              'sel_boxes=${_controller.selectedIndices.length} '
              'tokens=${_controller.selectedTokenIds().length} '
              'hit=${_controller.hitCount} (exact=${_controller.exactHitCount} slop=${_controller.slopHitCount}) '
              'miss=${_controller.missCount} '
            'fb=${_controller.fallbackCalls}/${_controller.fallbackHitCount} '
            'hit_us_avg=${_controller.avgHitUs.toStringAsFixed(2)} max=${_controller.maxHitUs}';
        // ignore: avoid_print
        print(linear ? 'EXP-SEL-LIN $selLine' : 'EXP-SEL-IDX $selLine');
        if (mounted) {
          setState(() => _benchLog = '$_benchLog\n$selLine');
        }
      }
      if (!mounted) break;
    }
    _controller.forceLinearHitTest = false;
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
          // Шапка (чипы книг/глав + панель замеров) ограничена долей экрана
          // и скроллится при переполнении: в ландшафте без этого Column
          // переполнялся («BOTTOM OVERFLOWED») и текст не был виден вовсе.
          ConstrainedBox(
            constraints: BoxConstraints(
              maxHeight: MediaQuery.sizeOf(context).height *
                  (MediaQuery.orientationOf(context) == Orientation.landscape
                      ? 0.45
                      : 0.75),
            ),
            child: SingleChildScrollView(
              child: Column(
                mainAxisSize: MainAxisSize.min,
                children: [
                  _bookAndChapterBar(p),
                  if (_showBenchPanel) _benchmarkBar(p),
                ],
              ),
            ),
          ),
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
    final infoText = Text(
      tr(
        'Выделено: $count бокс. · $tokenCount ток.',
        'Selected: $count boxes · $tokenCount tok.',
      ),
      style: TextStyle(
        fontSize: 12.5,
        fontWeight: FontWeight.w600,
        color: p.ink,
      ),
    );
    final scopeButton = SegmentedButton<SelectionScope>(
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
    );
    final strongButton = FilledButton.icon(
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
    );
    final copyButton = OutlinedButton.icon(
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
    );
    final closeButton = IconButton(
      tooltip: tr('Сбросить выделение', 'Clear selection'),
      icon: const Icon(Icons.close),
      onPressed: _controller.clearSelection,
    );
    // В ландшафте ширина большая, а высота дорогая: всё в одну строку,
    // иначе двухрядная панель переполняла низ экрана.
    final landscape =
        MediaQuery.orientationOf(context) == Orientation.landscape;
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
