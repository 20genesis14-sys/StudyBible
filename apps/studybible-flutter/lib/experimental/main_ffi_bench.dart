/// Бенчмарк FFI-сериализации `exp_layout_chapter` (ADB 0021, этап «плоский
/// буфер»). Отдельная точка входа:
/// `flutter build apk --profile -t lib/experimental/main_ffi_bench.dart`
///
/// После ревью 2026-12-16 бенч меряет ПОЛНЫЙ путь, а не только передачу:
/// - `xfer` — await моста минус rust_layout_us (передача + декодирование);
/// - `consume` — настоящее построение пространственного индекса hit-test
///   (копия `_buildSpatialIndex` контроллера: группировка по y-ключу,
///   сортировка входов по centerX, массивы first/last по stackId).
///   Для struct-пути это дешевле (объекты уже созданы в xfer), для flat —
///   сюда попадает материализация видов FlatWordBox;
/// - `vistext` — чтение `text` только боксов видимого окна (~800 px открытия
///   главы); проход идёт ПЕРВЫМ, до нарезки всего текста, иначе flat мерял
///   бы горячий кэш повторного чтения, а не первую нарезку (ревью раунд 3);
/// - `consume_text` — проход с чтением `text` всех боксов ПОСЛЕ visible —
///   для flat это нарезка оставшихся ~90%, worst-case оценивается суммой
///   text+vis (консервативно, слегка сверху);
/// - `full = xfer + consume` — честное сравнение «FFI + потребление».
///
/// Сверка эквивалентности: все скалярные поля (float — точно, оба пути
/// расширяют один и тот же f32), все строки, token_ids ПОЭЛЕМЕНТНО,
/// tokenCount против tokenIds.length, пустые строки и последний бокс
/// включены в общий цикл. Прогон завершается строкой `FFI-BENCH-DONE`.
library;

import 'dart:async';

import 'package:flutter/foundation.dart';
import 'package:flutter/widgets.dart';
import 'package:flutter/services.dart';

import '../interlinear/exp_flat_convert.dart';
import '../src/rust/api/experimental.dart' as exp;
import '../src/rust/frb_generated.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  await RustLib.init();
  // ignore: avoid_print
  print('FFI-BENCH start debug=$kDebugMode');
  try {
    await _run();
  } catch (e) {
    // ignore: avoid_print
    print('FFI-BENCH error: $e');
  }
  // ignore: avoid_print
  print('FFI-BENCH-DONE sink=${_sink.toStringAsFixed(0)}');
}

Future<int> _font(String asset) async {
  final bytes = await rootBundle.load(asset);
  final data = bytes.buffer.asUint8List();
  return exp.expRegisterFont(bytes: data);
}

/// Контрольная сумма — защита от выбрасывания чтений оптимизатором.
double _sink = 0;

// Элемент и строка пространственного индекса — копия типов контроллера
// (`_HitBoxEntry`/`_HitRow` приватны, поэтому здесь свои).
class _BenchHitEntry {
  const _BenchHitEntry({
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

class _BenchHitRow {
  const _BenchHitRow({
    required this.yKey,
    required this.minY,
    required this.maxBottom,
    required this.entries,
  });

  final int yKey;
  final double minY;
  final double maxBottom;
  final List<_BenchHitEntry> entries;
}

/// Настоящее построение пространственного индекса hit-test: копия
/// `_buildSpatialIndex` контроллера — группировка по y-ключу, сортировка
/// ключей и входов по centerX, границы строк, массивы first/last по stackId.
/// Возвращает число строк+входов как контрольную сумму против DCE.
double _finishIndex(Map<int, List<_BenchHitEntry>> byY, int maxStackId) {
  final yKeys = byY.keys.toList()..sort();
  var entries = 0;
  final rows = <_BenchHitRow>[];
  for (final yKey in yKeys) {
    final es = byY[yKey]!
      ..sort((a, b) => a.centerX.compareTo(b.centerX));
    var minY = es.first.y;
    var maxBottom = es.first.bottom;
    for (var j = 1; j < es.length; j++) {
      final e = es[j];
      if (e.y < minY) minY = e.y;
      if (e.bottom > maxBottom) maxBottom = e.bottom;
    }
    entries += es.length;
    rows.add(_BenchHitRow(
      yKey: yKey,
      minY: minY,
      maxBottom: maxBottom,
      entries: es,
    ));
  }
  return (rows.length + entries).toDouble();
}

// Два типизированных варианта — как в живом приложении, без dynamic-диспетчера
// и без замыканий в горячем цикле (второй проход first/last инлайнен в оба).
double _consumeSpatialStruct(List<exp.ExpWordBox> boxes) {
  final byY = <int, List<_BenchHitEntry>>{};
  var maxStackId = -1;
  for (var i = 0; i < boxes.length; i++) {
    final b = boxes[i];
    if (b.tier == 2) continue;
    final yKey = (b.y * 10.0).round();
    (byY[yKey] ??= <_BenchHitEntry>[]).add(_BenchHitEntry(
      boxIdx: i,
      x: b.x,
      right: b.x + b.width,
      y: b.y,
      bottom: b.y + b.height,
      centerX: b.x + b.width * 0.5,
    ));
    if (b.stackId != 0xFFFFFFFF && b.stackId > maxStackId) {
      maxStackId = b.stackId;
    }
  }
  final rows = _finishIndex(byY, maxStackId);
  // второй проход: массивы first/last по stackId — копия controller 197-205
  var stackAcc = 0;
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
    stackAcc = first[0] + last[maxStackId] + first.length + last.length;
  }
  return rows + stackAcc;
}

double _consumeSpatialFlat(List<FlatWordBox> boxes) {
  final byY = <int, List<_BenchHitEntry>>{};
  var maxStackId = -1;
  for (var i = 0; i < boxes.length; i++) {
    final b = boxes[i];
    if (b.tier == 2) continue;
    final yKey = (b.y * 10.0).round();
    (byY[yKey] ??= <_BenchHitEntry>[]).add(_BenchHitEntry(
      boxIdx: i,
      x: b.x,
      right: b.x + b.width,
      y: b.y,
      bottom: b.y + b.height,
      centerX: b.x + b.width * 0.5,
    ));
    if (b.stackId != 0xFFFFFFFF && b.stackId > maxStackId) {
      maxStackId = b.stackId;
    }
  }
  final rows = _finishIndex(byY, maxStackId);
  // второй проход: массивы first/last по stackId — копия controller 197-205
  var stackAcc = 0;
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
    stackAcc = first[0] + last[maxStackId] + first.length + last.length;
  }
  return rows + stackAcc;
}

double _consumeTextStruct(List<exp.ExpWordBox> boxes) {
  var acc = 0;
  for (var i = 0; i < boxes.length; i++) {
    acc += boxes[i].text.length;
  }
  return acc.toDouble();
}

double _consumeTextFlat(List<FlatWordBox> boxes) {
  var acc = 0;
  for (var i = 0; i < boxes.length; i++) {
    acc += boxes[i].text.length;
  }
  return acc.toDouble();
}

// App-realistic потребление: painter читает text только боксов видимого окна
// (открытие главы = scroll 0, высота вьюпорта ~800 лог. px на PKJ110).
// Возвращает [мкс, число видимых боксов] — вторым значением контролируем,
// что видимых действительно ~10% главы, а не все.
const double _viewportPx = 800.0;

double _consumeVisibleTextStruct(List<exp.ExpWordBox> boxes) {
  var acc = 0;
  for (var i = 0; i < boxes.length; i++) {
    final b = boxes[i];
    if (b.y + b.height < 0 || b.y > _viewportPx) continue;
    acc += b.text.length;
  }
  return acc.toDouble();
}

double _consumeVisibleTextFlat(List<FlatWordBox> boxes) {
  var acc = 0;
  for (var i = 0; i < boxes.length; i++) {
    final b = boxes[i];
    if (b.y + b.height < 0 || b.y > _viewportPx) continue;
    acc += b.text.length;
  }
  return acc.toDouble();
}

int visibleCountExp(List<exp.ExpWordBox> boxes) {
  var vis = 0;
  for (final b in boxes) {
    if (!(b.y + b.height < 0 || b.y > _viewportPx)) vis++;
  }
  return vis;
}

Future<void> _run() async {
  final transFont = await _font('assets/fonts/GentiumBookPlus-Regular.ttf');
  final hebrewFont = await _font('assets/fonts/NotoSerifHebrew.ttf');
  const width = 386.0; // портрет PKJ110: 410 лог. px минус 24 padding

  for (final book in const [
    ('EPH', 'assets/interlinear/50-EPH.usfm'),
    ('RUT', 'assets/interlinear/08-RUT.usfm'),
  ]) {
    final usfm = await rootBundle.loadString(book.$2);
    await exp.expLoadBook(usfm: usfm);
    final chapters = (await exp.expBookChapters()).toList();

    /// Визит: [xferUs] передача, затем потребление. Возвращает
    /// [boxes, rustUs, xferUs, consumeUs, consumeTextUs].
    Future<List<double>> visit(int ch, {required bool flat}) async {
      final sw = Stopwatch()..start();
      int boxes;
      BigInt rustLayoutUs;
      var consumeUs = 0.0;
      var consumeTextUs = 0.0;
      var consumeVisTextUs = 0.0;
        if (flat) {
          final layout = await layoutChapterFlat(
          chapter: ch,
          width: width,
          translationFont: transFont,
          hebrewFont: hebrewFont,
          greekFont: transFont,
          translationSize: 17,
            interlinearSize: 13,
        );
        if (layout == null) return const [];
        boxes = layout.boxes.length;
        rustLayoutUs = layout.rustLayoutUs;
        final xferUs = sw.elapsedMicroseconds.toDouble();
        sw.reset();
        _sink += _consumeSpatialFlat(layout.boxes);
        consumeUs = sw.elapsedMicroseconds.toDouble();
        sw.reset();
            // ВАЖНО: visible-проход первым, до нарезки всего текста —
            // иначе flat меряет горячий кэш повторного чтения, а не первую
            // нарезку (находка ревью 2026-12-16, раунд 3).
          _sink += _consumeVisibleTextFlat(layout.boxes);
          consumeVisTextUs = sw.elapsedMicroseconds.toDouble();
          sw.reset();
          _sink += _consumeTextFlat(layout.boxes);
          consumeTextUs = sw.elapsedMicroseconds.toDouble();
          sw.stop();
          return [
          boxes.toDouble(),
            rustLayoutUs.toDouble(),
            xferUs - rustLayoutUs.toDouble(),
            consumeUs,
          consumeTextUs,
          consumeVisTextUs,
          ];
        } else {
          final layout = await exp.expLayoutChapter(
          chapter: ch,
          width: width,
            translationFont: transFont,
            hebrewFont: hebrewFont,
            greekFont: transFont,
            translationSize: 17,
            interlinearSize: 13,
        );
        if (layout == null) return const [];
        boxes = layout.boxes.length;
        rustLayoutUs = layout.rustLayoutUs;
        final xferUs = sw.elapsedMicroseconds.toDouble();
        sw.reset();
        _sink += _consumeSpatialStruct(layout.boxes);
        consumeUs = sw.elapsedMicroseconds.toDouble();
          sw.reset();
          // симметричный порядок с flat-веткой (для struct порядок
          // неважен — строки созданы в xfer, чтение всегда дешево)
          _sink += _consumeVisibleTextStruct(layout.boxes);
          consumeVisTextUs = sw.elapsedMicroseconds.toDouble();
            sw.reset();
          _sink += _consumeTextStruct(layout.boxes);
          consumeTextUs = sw.elapsedMicroseconds.toDouble();
          sw.stop();
          return [
          boxes.toDouble(),
          rustLayoutUs.toDouble(),
          xferUs - rustLayoutUs.toDouble(),
          consumeUs,
          consumeTextUs,
          consumeVisTextUs,
        ];
      }
      }

      // холодный проход всех глав — собираем число боксов
    final boxCount = <int, int>{};
    for (final ch in chapters) {
      final r = await visit(ch, flat: false);
      if (r.isEmpty) continue;
      boxCount[ch] = r[0].round();
      // ignore: avoid_print
      print(
        'FFI-BENCH cold book=${book.$1} ch=$ch boxes=${r[0].round()} '
        'rust_ms=${(r[1] / 1000).toStringAsFixed(2)} xfer_ms=${(r[2] / 1000).toStringAsFixed(2)}',
      );
    }

    // фиксированная стоимость моста (крошечный ответ) — нижняя граница xfer
    final hop = <double>[];
    for (var i = 0; i < 20; i++) {
      final sw = Stopwatch()..start();
      await exp.expBookChapters();
      sw.stop();
      hop.add(sw.elapsedMicroseconds.toDouble());
    }
    hop.sort();
    // ignore: avoid_print
    print(
      'FFI-BENCH hop book=${book.$1} hop_med_us=${hop[hop.length ~/ 2].toStringAsFixed(0)} '
      'hop_min_us=${hop.first.toStringAsFixed(0)}',
    );

    // две самые длинные главы — прогретые замеры, 8 повторов каждого пути,
    // чередованием внутри одного цикла (одинаковый тепловой режим)
    final sorted = boxCount.entries.toList()
      ..sort((a, b) => b.value.compareTo(a.value));
    // JIT-прогрев в debug-сборке: полный обход обоих путей без замера,
    // чтобы медианы не были раздуты компиляцией первых вызовов.
    for (var w = 0; w < 3; w++) {
      for (final e in sorted.take(2)) {
        await visit(e.key, flat: false);
        await visit(e.key, flat: true);
      }
    }
    for (final e in sorted.take(2)) {
      final rust = <double>[];
      final xferS = <double>[];
      final xferF = <double>[];
      final consS = <double>[];
      final consF = <double>[];
      final textS = <double>[];
      final textF = <double>[];
      final visS = <double>[];
        final visF = <double>[];
        for (var i = 0; i < 8; i++) {
        final rs = await visit(e.key, flat: false);
        final rf = await visit(e.key, flat: true);
        rust.add(rf[1]);
        xferS.add(rs[2]);
        xferF.add(rf[2]);
        consS.add(rs[3]);
        consF.add(rf[3]);
          textS.add(rs[4]);
        textF.add(rf[4]);
        visS.add(rs[5]);
        visF.add(rf[5]);
      }

      // сверка эквивалентности: оба пути обязаны выдать одинаковую раскладку
      final a = await exp.expLayoutChapter(
        chapter: e.key,
        width: width,
        translationFont: transFont,
        hebrewFont: hebrewFont,
        greekFont: transFont,
        translationSize: 17,
        interlinearSize: 13,
      );
      final b = await layoutChapterFlat(
        chapter: e.key,
        width: width,
        translationFont: transFont,
        hebrewFont: hebrewFont,
        greekFont: transFont,
        translationSize: 17,
        interlinearSize: 13,
      );
      var mismatches = 0;
      var tokenMismatches = 0;
      var tokenCountMismatches = 0;
      var emptyStrBoxes = 0;
      if (a != null && b != null && a.boxes.length == b.boxes.length) {
        for (var i = 0; i < a.boxes.length; i++) {
          final x = a.boxes[i];
          final y = b.boxes[i];
          if (x.strong.isEmpty && x.lemma.isEmpty && x.morph.isEmpty) {
            emptyStrBoxes++;
          }
          // float-поля — точное равенство: оба пути расширяют один и тот же
          // f32 в double, любое расхождение — сбой колонки, а не точность
          final same = x.text == y.text &&
              x.strong == y.strong &&
              x.lemma == y.lemma &&
              x.morph == y.morph &&
              x.x == y.x &&
              x.y == y.y &&
              x.width == y.width &&
              x.height == y.height &&
              x.wordWidth == y.wordWidth &&
              x.size == y.size &&
              x.stackId == y.stackId &&
              x.tier == y.tier &&
              x.fontId == y.fontId &&
              x.chapter == y.chapter &&
              x.verse == y.verse &&
              x.rtl == y.rtl &&
              x.tokenIds.length == y.tokenIds.length;
          if (!same) mismatches++;
          // token_ids — поэлементно, включая оффсеты
          if (x.tokenIds.length == y.tokenIds.length) {
            for (var j = 0; j < x.tokenIds.length; j++) {
              if (x.tokenIds[j] != y.tokenIds[j]) {
                tokenMismatches++;
                break;
              }
            }
          } else {
            tokenMismatches++;
          }
          // meta[6] token_count против фактической длины среза
          if (y.tokenCount != y.tokenIds.length) tokenCountMismatches++;
        }
      } else {
        mismatches = -1;
      }
      // контроль последнего бокса (конец блоба/массивов — типовое место off-by-one)
      var lastBoxOk = -1;
      if (a != null && b != null && a.boxes.isNotEmpty && b.boxes.isNotEmpty) {
        final x = a.boxes.last;
        final y = b.boxes.last;
        lastBoxOk = (x.text == y.text &&
                x.morph == y.morph &&
                x.tokenIds.length == y.tokenIds.length &&
                x.x == y.x)
            ? 1
            : 0;
      }

      double median(List<double> xs) => (List<double>.from(xs)..sort())[xs.length ~/ 2];
      String ms(double us) => (us / 1000).toStringAsFixed(3);
      final fullS = median(xferS) + median(consS);
      final fullF = median(xferF) + median(consF);
      final fullTextS = fullS + median(textS);
      // worst-case для flat: visible-проход идёт первым и оставляет кэш
      // нарезанным, поэтому измеренный text-проход — это нарезка оставшихся
      // ~90%. Полный текстовый worst-case = остаток + видимые (консервативно:
        // в vis входит ещё и чтение y/height, так что оценка слегка сверху).
        final fullTextF = fullF + median(textF) + median(visF);
        // app-realistic: открытие главы = передача + spatial index + text
        // только видимых боксов (отдельно проходом, как painter на первом кадре)
        final appS = fullS + median(visS);
        final appF = fullF + median(visF);
        // число видимых боксов для контроля ленивости — один раз на главу
        final visCount = a != null ? visibleCountExp(a.boxes) : -1;
        // ignore: avoid_print
        print(
        'FFI-BENCH warm book=${book.$1} ch=${e.key} boxes=${e.value} vis_boxes=$visCount '
        'xfer_struct_ms=${ms(median(xferS))} xfer_flat_ms=${ms(median(xferF))} '
        'consume_struct_ms=${ms(median(consS))} consume_flat_ms=${ms(median(consF))} '
          'text_struct_ms=${ms(median(textS))} text_flat_ms=${ms(median(textF))} '
        'vistext_struct_ms=${ms(median(visS))} vistext_flat_ms=${ms(median(visF))} '
        'appreal_struct_ms=${ms(appS)} appreal_flat_ms=${ms(appF)} '
        'fulltext_struct_ms=${ms(fullTextS)} fulltext_flat_ms=${ms(fullTextF)} '
        'rust_med_ms=${ms(median(rust))} '
        'mismatches=$mismatches token_mm=$tokenMismatches tokcount_mm=$tokenCountMismatches '
        'last_box_ok=$lastBoxOk empty_str_boxes=$emptyStrBoxes',
      );
    }
  }
}
