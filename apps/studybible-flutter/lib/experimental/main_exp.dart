/// Экспериментальный экран текстового движка (ADR 0021, этап 2b).
///
/// Вертикальный срез: Rust (studybible-text) считает двухъярусную
/// раскладку книги Руфь, Flutter CustomPainter рисует боксы.
/// Замеряем fps/jank при скролле главы на целевом устройстве.
/// Отдельная точка входа: `flutter run -t lib/experimental/main_exp.dart`.
library;

import 'dart:async';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';
import 'package:flutter/scheduler.dart';
import 'package:flutter/services.dart';

import '../interlinear/exp_flat_convert.dart';
import '../src/rust/api/experimental.dart' as exp;
import '../src/rust/frb_generated.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  // портрет — воспроизводимость замеров (в ландшафте глава короче)
  await SystemChrome.setPreferredOrientations([DeviceOrientation.portraitUp]);
  await RustLib.init();
  runApp(const ExpApp());
}

class ExpApp extends StatelessWidget {
  const ExpApp({super.key});

  @override
  Widget build(BuildContext context) {
    return MaterialApp(
      title: 'studybible-text exp',
      theme: ThemeData.light(useMaterial3: true),
      home: const InterlinearScreen(),
    );
  }
}

/// Состояние загрузки: шрифты регистрируются и во Flutter (те же
/// байты, что в Rust — иначе позиции разъедутся), и в движке.
class ExpState {
  int translationFont = 0;
  int hebrewFont = 0;
  int tokens = 0;
  FlatChapterLayout? layout;
  int chapter = 1;
  bool fontsReady = false;
}

class InterlinearScreen extends StatefulWidget {
  const InterlinearScreen({super.key});

  @override
  State<InterlinearScreen> createState() => _InterlinearScreenState();
}

class _InterlinearScreenState extends State<InterlinearScreen> {
  final ExpState st = ExpState();
  final ScrollController scroll = ScrollController();
  final ValueNotifier<double> scrollOffset = ValueNotifier(0);
  String status = 'загрузка…';
  bool measuring = false;
  String perfReport = '';

  // --- замер кадров ---
  final List<Duration> frameBuild = [];
  final List<Duration> frameRaster = [];
  final List<Duration> frameSpan = [];
  int frameVsyncStartUs = 0;
  int frameVsyncEndUs = 0;
  late final TimingsCallback timingsCallback;

  @override
  void initState() {
    super.initState();
    timingsCallback = (timings) {
      if (!measuring) return;
      for (final t in timings) {
        frameBuild.add(t.buildDuration);
        frameRaster.add(t.rasterDuration);
          frameSpan.add(t.totalSpan);
          final start = t.timestampInMicroseconds(ui.FramePhase.vsyncStart);
        final end = t.timestampInMicroseconds(ui.FramePhase.rasterFinish);
        if (frameVsyncStartUs == 0 || start < frameVsyncStartUs) {
          frameVsyncStartUs = start;
        }
        if (end > frameVsyncEndUs) frameVsyncEndUs = end;
      }
    };
    SchedulerBinding.instance.addTimingsCallback(timingsCallback);
    scroll.addListener(() => scrollOffset.value = scroll.offset);
    _bootstrap();
  }

  @override
  void dispose() {
    SchedulerBinding.instance.removeTimingsCallback(timingsCallback);
    scroll.dispose();
    super.dispose();
  }

  Future<void> _bootstrap() async {
    try {
      final usfm = await rootBundle.loadString('assets/interlinear/08-RUT.usfm');
      st.tokens = await exp.expLoadBook(usfm: usfm);

      Future<int> font(String path, String family) async {
        final bytes = await rootBundle.load(path);
        final data = bytes.buffer.asUint8List();
        final loader = FontLoader(family)..addFont(Future.value(bytes));
        await loader.load();
        final id = await exp.expRegisterFont(bytes: data);
        return id;
      }

      st.translationFont = await font('assets/fonts/GentiumBookPlus-Regular.ttf', 'ExpGentium');
      st.hebrewFont = await font('assets/fonts/NotoSerifHebrew.ttf', 'ExpHebrew');
      st.fontsReady = true;
      setState(() => status = 'токенов: ${st.tokens}, шрифты: ${st.translationFont}/${st.hebrewFont}');
      await _layout();
    } catch (e) {
      setState(() => status = 'ошибка: $e');
    }
  }

  Future<void> _layout() async {
    if (!st.fontsReady) return;
    final width = MediaQuery.of(context).size.width - 16;
    final sw = Stopwatch()..start();
    final layout = await layoutChapterFlat(
      chapter: st.chapter,
      width: width,
      translationFont: st.translationFont,
      hebrewFont: st.hebrewFont,
      greekFont: st.translationFont,
      translationSize: 17,
      interlinearSize: 13,
    );
    sw.stop();
    if (layout == null) {
      setState(() => status = 'глава ${st.chapter}: нет данных');
      return;
    }
    st.layout = layout;
    // прокси-диагностика паритета: ширина слова по Flutter/Skia
    // против бокса раскладки Rust (max двух ярусов) — грубая оценка,
    // потолок позиций глифов меряется позже на drawGlyphs-пути
    final probe = InterlinearPainter(
      layout: layout,
      scrollListenable: scrollOffset,
      viewportHeight: 1000,
    );
    final diffs = <String>[];
    var checked = 0;
    // Счётчик ленивости ДО пробы: проба читает text всех боксов tier=1
      // (maxIntrinsicWidth требует текст параграфа), поэтому её вклад в
      // срезы отделяем от painter'а — см. ревью 2026-12-16, раунд 3.
      final slicesBeforeProbe = layout.slicedStrings;
      final unitsBeforeProbe = layout.slicedUnits;
      for (final b in layout.boxes) {
      if (b.tier != 1 || checked >= 5) continue;
      final p = probe.paragraphFor(b);
      final flt = p.maxIntrinsicWidth;
        final pct = b.wordWidth == 0 ? 0.0 : (flt - b.wordWidth) / b.wordWidth * 100;
        if (pct.abs() < 0.5) continue;
        diffs.add('${b.text}: rust ${b.wordWidth.toStringAsFixed(1)} vs flt ${flt.toStringAsFixed(1)} (${pct.toStringAsFixed(0)}%)');
        checked++;
      }
      // ignore: avoid_print
      print('EXP-WIDTH ${diffs.join(" | ")}');
      // Контроль ленивости: три отдельных числа —
      // - bootstrap: срезы до пробы (конструирование layout/пробы — должно быть 0);
      // - probe: срезы паритет-пробы (читает text всех боксов tier=1);
      // - firstframe: срезы после первого отрисованного кадра — это и есть
      //   настоящее «открытие главы painter'ом» (ожидается порядка видимых
      //   боксов, не 4×число боксов).
      final probeSlices = layout.slicedStrings - slicesBeforeProbe;
      final probeUnits = layout.slicedUnits - unitsBeforeProbe;
      final chapter = st.chapter;
      final totalCap = layout.boxes.length * 4;
      // ignore: avoid_print
      print('EXP-LAZY open ch=$chapter bootstrap=$slicesBeforeProbe probe=$probeSlices');
      WidgetsBinding.instance.addPostFrameCallback((_) {
      final lay = st.layout;
      if (lay == null || st.chapter != chapter) return;
      // ignore: avoid_print
      print('EXP-LAZY firstframe ch=$chapter '
          'sliced=${lay.slicedStrings}/$totalCap units=${lay.slicedUnits} '
          '(probe_units=$probeUnits)');
      });
      setState(() {
        status =
          'гл ${st.chapter}: ${layout.boxes.length} боксов, '
          'h=${layout.height.toStringAsFixed(0)}, layout ${sw.elapsedMilliseconds} мс, '
          'кэш ${layout.cacheHits}h/${layout.cacheMisses}m';
    });
  }

  /// Автоскролл главы туда-обратно с замером кадров.
  Future<void> _measure() async {
    if (st.layout == null || measuring) return;
    setState(() {
      measuring = true;
      perfReport = '';
    });
    frameBuild.clear();
    frameRaster.clear();
    frameSpan.clear();
    frameVsyncStartUs = 0;
    frameVsyncEndUs = 0;
    // прогрев одного кадра
    await Future.delayed(const Duration(milliseconds: 100));
    frameBuild.clear();
    frameRaster.clear();
    frameSpan.clear();
    frameVsyncStartUs = 0;
    frameVsyncEndUs = 0;

    final maxScroll = scroll.position.maxScrollExtent;
    final distance = maxScroll;
    // темп флип-скролла: ~2500 лог. px/с — агрессивнее читательского,
    // нагружает отрисовку ближе к худшему случаю
    final ms = (distance / 2500 * 1000).clamp(1200, 20000).round();
    await scroll.animateTo(
      maxScroll,
      duration: Duration(milliseconds: ms),
      curve: Curves.linear,
    );
    await scroll.animateTo(0, duration: Duration(milliseconds: ms), curve: Curves.linear);
    await Future.delayed(const Duration(milliseconds: 200));

    measuring = false;
    final layAfterScroll = st.layout;
    if (layAfterScroll != null) {
      // Ленивость после полного скролла главы туда-обратно: painter
      // обязан нарезать text каждого видимого когда-либо бокса, но не более.
      // ignore: avoid_print
      print('EXP-LAZY scroll ch=${st.chapter} sliced=${layAfterScroll.slicedStrings}/${layAfterScroll.boxes.length * 4} units=${layAfterScroll.slicedUnits}');
    }
    if (frameRaster.isEmpty) {
      setState(() => perfReport = 'кадры не захвачены');
      return;
    }
    final sorted = List<Duration>.from(frameRaster)..sort();
    double avg(List<Duration> xs) =>
        xs.map((d) => d.inMicroseconds / 1000).reduce((a, b) => a + b) / xs.length;
    final avgRaster = avg(frameRaster);
    final avgBuild = avg(frameBuild);
    final p95 = sorted[(sorted.length * 0.95).floor().clamp(0, sorted.length - 1)]
            .inMicroseconds /
        1000;
    // jank — по wall-clock спану кадра (vsync→raster finish), это и есть
    // пропуск vsync; raster/build — стоимость самой отрисовки
    final over16 = frameSpan.where((d) => d.inMicroseconds > 16700).length;
    final over8 = frameSpan.where((d) => d.inMicroseconds > 8300).length;
    final totalFrames = frameRaster.length;
      final wallUs = frameVsyncEndUs - frameVsyncStartUs;
      final fps = wallUs > 0 ? totalFrames / (wallUs / 1e6) : 0.0;
      final report =
        'кадров: $totalFrames за ${(wallUs / 1e6).toStringAsFixed(1)} c → '
        '~${fps.toStringAsFixed(1)} fps\n'
        'raster avg ${avgRaster.toStringAsFixed(2)} мс, p95 ${p95.toStringAsFixed(2)} мс\n'
        'build avg ${avgBuild.toStringAsFixed(2)} мс\n'
        'jank span>16.7мс: $over16/$totalFrames (${(100 * over16 / totalFrames).toStringAsFixed(1)}%), '
        '>8.3мс (120fps): $over8 (${(100 * over8 / totalFrames).toStringAsFixed(1)}%)';
    // в logcat для снятия чисел без скриншота
    // ignore: avoid_print
    print('EXP-PERF ${report.replaceAll('\n', ' | ')}');
    // гистограмма raster (диагностика хвоста p95): квантили и топ-всплески
    // с индексами кадров — всплески в начале/конце анимации говорят о
    // режимных переключениях (LTPO, шейдеры), равномерные — о работе painter'а
    if (sorted.isNotEmpty) {
      final qs = [0.5, 0.9, 0.95, 0.99].map((q) {
        final i = ((sorted.length - 1) * q).round();
        return 'q${(q * 100).round()}=${(sorted[i].inMicroseconds / 1000).toStringAsFixed(2)}';
      }).join(' ');
      final maxV = (sorted.last.inMicroseconds / 1000).toStringAsFixed(2);
      // ignore: avoid_print
      print('EXP-RASTER-HIST frames=${sorted.length} $qs max=$maxV');
      final spikes = <String>[];
      for (var i = 0; i < frameRaster.length; i++) {
        final ms = frameRaster[i].inMicroseconds / 1000;
        if (ms > 8) spikes.add('#$i:${ms.toStringAsFixed(1)}');
      }
      // ignore: avoid_print
      print('EXP-RASTER-SPIKES n=${spikes.length} ${spikes.take(24).join(" ")}');
    }
    setState(() => perfReport = report);
  }

  void _onTap(TapUpDetails d) {
    final layout = st.layout;
    if (layout == null) return;
    final y = d.localPosition.dy + scroll.offset;
    final x = d.localPosition.dx - 8; // padding
    for (final b in layout.boxes) {
      if (b.tier == 2) continue;
      if (x >= b.x && x <= b.x + b.width && y >= b.y && y <= b.y + (b.size * 1.4)) {
        // тап по слову перевода — карточка парного оригинала
        // (бокс подстрочника с тем же x в том же стихе)
        var shown = b;
        if (b.tier == 0) {
          for (final o in layout.boxes) {
            if (o.tier == 1 &&
                o.verse == b.verse &&
                o.chapter == b.chapter &&
                (o.x - b.x).abs() < 2.0) {
              shown = o;
              break;
            }
          }
        }
        _showToken(shown);
        return;
      }
    }
  }

  void _showToken(FlatWordBox b) {
    showModalBottomSheet<void>(
      context: context,
      builder: (ctx) => Padding(
        padding: const EdgeInsets.all(20),
        child: Column(
          mainAxisSize: MainAxisSize.min,
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              b.text,
              style: TextStyle(
                fontFamily: b.rtl ? 'ExpHebrew' : 'ExpGentium',
                fontSize: 26,
              ),
              textDirection: b.rtl ? ui.TextDirection.rtl : ui.TextDirection.ltr,
            ),
            const SizedBox(height: 8),
            Text('Стронг: ${b.strong.isEmpty ? "—" : b.strong}'),
            Text('Лемма: ${b.lemma.isEmpty ? "—" : b.lemma}',
                style: const TextStyle(fontFamily: 'ExpHebrew')),
            Text('Морфология: ${b.morph.isEmpty ? "—" : b.morph}'),
            Text('Руфь ${b.chapter}:${b.verse} · токены ${b.tokenIds.toList()}'),
            if (b.tier == 0) const Text('(слово перевода — карточка по парному оригиналу)'),
          ],
        ),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final layout = st.layout;
    return Scaffold(
      appBar: AppBar(
        title: const Text('studybible-text · Руфь'),
        actions: [
          for (final ch in [1, 2, 3, 4])
            TextButton(
              onPressed: () {
                st.chapter = ch;
                scroll.jumpTo(0);
                _layout();
              },
              child: Text('$ch',
                  style: TextStyle(
                    fontWeight: st.chapter == ch ? FontWeight.bold : FontWeight.normal,
                  )),
            ),
        ],
      ),
      body: Column(
        children: [
          Padding(
            padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 4),
            child: Row(
              children: [
                Expanded(
                  child: Text(status, style: const TextStyle(fontSize: 12)),
                ),
                FilledButton(
                  onPressed: measuring ? null : _measure,
                  child: Text(measuring ? 'замер…' : 'замер fps'),
                ),
              ],
            ),
          ),
          if (perfReport.isNotEmpty)
            Container(
              width: double.infinity,
              color: Colors.amber.shade100,
              padding: const EdgeInsets.all(8),
              child: Text(perfReport, style: const TextStyle(fontSize: 12)),
            ),
          Expanded(
            child: layout == null
                ? const Center(child: CircularProgressIndicator())
                : GestureDetector(
                    onTapUp: _onTap,
                    child: SingleChildScrollView(
                      controller: scroll,
                      child: Padding(
                        padding: const EdgeInsets.symmetric(horizontal: 8),
                        child: SizedBox(
                          width: double.infinity,
                          height: layout.height + 40,
                          child: CustomPaint(
                            painter: InterlinearPainter(
                              layout: layout,
                              scrollListenable: scrollOffset,
                              viewportHeight: MediaQuery.of(context).size.height,
                            ),
                          ),
                        ),
                      ),
                    ),
                  ),
          ),
        ],
      ),
    );
  }
}

/// Рисует боксы раскладки из Rust. Paragraph кэшируются по
/// (текст, шрифт, размер) — пересоздание на кадр было бы главной
/// стоимостью, в реальном движке кэш так же обязателен.
class InterlinearPainter extends CustomPainter {
  InterlinearPainter({required this.layout, required this.scrollListenable, required this.viewportHeight})
      : super(repaint: scrollListenable);

  final FlatChapterLayout layout;
  final ValueNotifier<double> scrollListenable;
  final double viewportHeight;

  /// Ключ: текст|fontId|size — Paragraph живёт до конца экрана.
  final Map<String, ui.Paragraph> cache = {};
  int paintedLast = 0;
  int skippedLast = 0;

  ui.Paragraph paragraphFor(FlatWordBox b) {
    final key = '${b.text}|${b.fontId}|${b.size}|${b.tier}';
    final cached = cache[key];
    if (cached != null) return cached;
    // подстрочник в этой книге — еврейский шрифт; перевод — Gentium
    final fam = b.tier == 1 ? 'ExpHebrew' : 'ExpGentium';
    // textAlign.left принудительно: без этого RTL-параграф в
    // неограниченной ширине уезжает вправо за пределы экрана
    final builder = ui.ParagraphBuilder(
      ui.ParagraphStyle(
        fontFamily: fam,
        fontSize: b.size,
        textAlign: ui.TextAlign.left,
        textDirection: b.rtl ? ui.TextDirection.rtl : ui.TextDirection.ltr,
      ),
    )..pushStyle(ui.TextStyle(
        fontFamily: fam,
        fontSize: b.size,
        color: switch (b.tier) {
          0 => const Color(0xFF1A1A1A),
          1 => const Color(0xFF7A3B12),
          _ => const Color(0xFF8C8C8C),
        },
        fontWeight: b.tier == 2 ? FontWeight.bold : FontWeight.normal,
      ))
      ..addText(b.text);
    final p = builder.build()..layout(const ui.ParagraphConstraints(width: double.infinity));
    cache[key] = p;
    return p;
  }

  @override
  void paint(Canvas canvas, Size size) {
    final scrollY = scrollListenable.value;
    final top = scrollY - 60;
    final bottom = scrollY + viewportHeight + 60;
    var painted = 0;
    var skipped = 0;
    for (final b in layout.boxes) {
      if (b.y + b.size * 1.6 < top || b.y > bottom) {
        skipped++;
        continue;
      }
      painted++;
      final p = paragraphFor(b);
      // вертикаль — по базовой зоне яруса; y бокса = верх строки
      canvas.drawParagraph(p, Offset(b.x, b.y));
    }
    paintedLast = painted;
    skippedLast = skipped;
  }

  @override
  bool shouldRepaint(InterlinearPainter old) => true;
}
