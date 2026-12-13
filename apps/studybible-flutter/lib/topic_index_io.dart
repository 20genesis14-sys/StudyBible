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

/// Родитель каталога пути — зеркало `std::path::Path::parent()` в Rust:
/// `/a/b` → `/a`, `/a` → `/`, `/` → null, `a/b` → `a`, `eng.sb` → `''`
/// (относительный путь без разделителя: родитель — текущий каталог),
/// `''` → null. Хвостовые разделители отбрасываются (оба слэша — пути
/// модулей могут быть Windows- или POSIX-формы).
String? _parentOf(String path) {
  if (path.isEmpty) return null;
  var p = path;
  while (p.length > 1 && (p.endsWith('/') || p.endsWith('\\'))) {
    p = p.substring(0, p.length - 1);
  }
  if (p == '/' || p == '\\') return null;
  final i = p.lastIndexOf('/');
  final j = p.lastIndexOf('\\');
  final cut = i > j ? i : j;
  if (cut < 0) return ''; // голое имя — родитель текущий каталог
  if (cut == 0) return p.substring(0, 1); // корень '/' или '\'
  return p.substring(0, cut);
}

/// Склейка каталога и относительного пути: для `dir == ''` (текущий
/// каталог в терминах Rust `parent()` = `Some("")`) результат остаётся
/// относительным — как `Path::new("").join(rel)` в Rust.
String _join(String dir, String rel) => dir.isEmpty ? rel : '$dir/$rel';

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
      if (_exists(_join(cur, 'modules/semantic-vec.$ext'))) return true;
      if (_exists(_join(cur, 'work/strongs/semantic/semantic-vec.$ext'))) {
          return true;
        }
      if (_exists(_join(cur, 'semantic-vec.$ext'))) return true;
    }
    final parent = _parentOf(cur);
    if (parent == null) return false;
    cur = parent;
  }
}
