/// Бенчмарк FFI-сериализации `exp_layout_chapter` (ADB 0021, этап «плоский
/// буфер»). Отдельная точка входа:
/// `flutter build apk --profile -t lib/experimental/main_ffi_bench.dart`
///
/// Логика: для каждой книги — холодный визит всех глав, затем 8 прогретых
/// визитов в две самые длинные главы (по числу боксов). Каждый визит логирует
/// total (Dart wall) и rust_layout_us; ffi = total - rust. Прогон завершается
/// строкой `FFI-BENCH-DONE` — по ней скрипт на хосте понимает, что всё снято.
library;

import 'dart:async';

import 'package:flutter/widgets.dart';
import 'package:flutter/services.dart';

import '../interlinear/exp_flat_convert.dart';
import '../src/rust/api/experimental.dart' as exp;
import '../src/rust/frb_generated.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  await RustLib.init();
  // ignore: avoid_print
  print('FFI-BENCH start');
  try {
    await _run();
  } catch (e) {
    // ignore: avoid_print
    print('FFI-BENCH error: $e');
  }
  // ignore: avoid_print
  print('FFI-BENCH-DONE');
}

Future<int> _font(String asset) async {
  final bytes = await rootBundle.load(asset);
  final data = bytes.buffer.asUint8List();
  return exp.expRegisterFont(bytes: data);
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

    Future<List<double>> visit(int ch, {required bool flat}) async {
      final sw = Stopwatch()..start();
      int boxes;
      BigInt rustLayoutUs;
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
      }
      sw.stop();
      final totalUs = sw.elapsedMicroseconds.toDouble();
      final rustUs = rustLayoutUs.toDouble();
      return [boxes.toDouble(), rustUs, totalUs - rustUs];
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
        'rust_ms=${(r[1] / 1000).toStringAsFixed(2)} ffi_ms=${(r[2] / 1000).toStringAsFixed(2)}',
      );
    }

    // фиксированная стоимость моста (пустой полезной нагрузки): пол дуплекса
    // на крошечном ответе — нижняя граница, ниже которой ffi не уйдёт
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
    for (final e in sorted.take(2)) {
      final rust = <double>[];
      final ffiS = <double>[];
      final ffiF = <double>[];
      for (var i = 0; i < 8; i++) {
        final rs = await visit(e.key, flat: false);
        final rf = await visit(e.key, flat: true);
        rust.add(rf[1]);
        ffiS.add(rs[2]);
        ffiF.add(rf[2]);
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
      if (a != null && b != null && a.boxes.length == b.boxes.length) {
        for (var i = 0; i < a.boxes.length; i++) {
          final x = a.boxes[i];
          final y = b.boxes[i];
          final same = x.text == y.text &&
              x.strong == y.strong &&
              x.lemma == y.lemma &&
              x.morph == y.morph &&
              (x.x - y.x).abs() < 0.01 &&
              (x.y - y.y).abs() < 0.01 &&
              (x.width - y.width).abs() < 0.01 &&
              (x.height - y.height).abs() < 0.01 &&
              (x.wordWidth - y.wordWidth).abs() < 0.01 &&
              (x.size - y.size).abs() < 0.01 &&
              x.stackId == y.stackId &&
              x.tier == y.tier &&
              x.fontId == y.fontId &&
              x.chapter == y.chapter &&
              x.verse == y.verse &&
              x.rtl == y.rtl &&
              x.tokenIds.length == y.tokenIds.length;
          if (!same) mismatches++;
        }
      } else {
        mismatches = -1;
      }
      rust.sort();
      ffiS.sort();
      ffiF.sort();
      double median(List<double> xs) => xs[xs.length ~/ 2];
      // ignore: avoid_print
      print(
        'FFI-BENCH warm book=${book.$1} ch=${e.key} boxes=${e.value} '
        'ffi_struct_med_ms=${(median(ffiS) / 1000).toStringAsFixed(3)} '
        'ffi_flat_med_ms=${(median(ffiF) / 1000).toStringAsFixed(3)} '
        'ffi_struct_min_ms=${(ffiS.first / 1000).toStringAsFixed(3)} '
        'ffi_flat_min_ms=${(ffiF.first / 1000).toStringAsFixed(3)} '
        'rust_med_ms=${(median(rust) / 1000).toStringAsFixed(3)} '
        'mismatches=$mismatches',
      );
    }
  }
}
