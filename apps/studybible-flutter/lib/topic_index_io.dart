/// Проверка наличия модуля тематического индекса semantic-vec
/// (десктоп/Android/iOS): точный порядок поиска Rust
/// `find_aux_module` (apps/studybible-flutter/rust/src/api/module.rs)
/// относительно пути открытого перевода, вверх по родителям:
/// `<dir>/modules/<name>.{sbz,sb}`, затем
/// `<dir>/work/strongs/semantic/<name>.{sbz,sb}`, затем соседний
/// `<dir>/<name>.{sbz,sb}`. Движок резолвит индекс сам; Dart-стороне
/// проверка нужна только чтобы отличить «индекса нет» от «нет
/// совпадений» — мост отдаёт пустой список в обоих случаях (ADR 0044).
library;

import 'dart:io';

/// Родитель каталога пути: простая строковая обрезка по разделителю
/// (оба слэша — пути модулей могут быть Windows- или POSIX-формы).
/// Корень/пусто — null, совпадает с `.parent()` в Rust.
String? _parentOf(String path) {
  var p = path;
  while (p.endsWith('/') || p.endsWith('\\')) {
    p = p.substring(0, p.length - 1);
  }
  final i = p.lastIndexOf('/');
  final j = p.lastIndexOf('\\');
  final cut = i > j ? i : j;
  if (cut <= 0) return null;
  final parent = p.substring(0, cut);
  return parent.isEmpty ? null : parent;
}

bool _exists(String path) =>
    File(path).existsSync() || Directory(path).existsSync();

/// Есть ли semantic-vec для перевода по пути [modulePath]
/// (файл .sb/.sbz открытого модуля). Порядок кандидатов на каждом
/// уровне совпадает с find_aux_module: modules/, work/strongs/,
/// соседний файл; расширение .sbz приоритетнее .sb.
bool semanticVecInstalled(String modulePath) {
  var cur = modulePath;
  for (;;) {
    for (final ext in ['sbz', 'sb']) {
      if (_exists('$cur/modules/semantic-vec.$ext')) return true;
      if (_exists('$cur/work/strongs/semantic/semantic-vec.$ext')) return true;
      if (_exists('$cur/semantic-vec.$ext')) return true;
    }
    final parent = _parentOf(cur);
    if (parent == null) return false;
    cur = parent;
  }
}
