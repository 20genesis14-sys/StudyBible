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
/// `''` → null. Нормализация как у `Path::components()`: разделитель на
/// POSIX — только `/` (на Windows — `/` и `\`), повторяющиеся разделители
/// схлопываются (`a//b///` → родитель `a`), хвостовые компоненты `.`
/// отбрасываются (`a/b/.` → родитель `a`).
String? _parentOf(String path) {
  if (path.isEmpty) return null;
  bool isSep(String ch) =>
      ch == '/' || (Platform.isWindows && ch == '\\');

  // Конец значащей части: хвостовые разделители и компоненты `.` не
  // участвуют (кроме единственного корневого разделителя).
  var end = path.length;
  for (;;) {
    while (end > 1 && isSep(path[end - 1])) {
      end--;
    }
    // Путь из одних разделителей — корень, родителя нет.
    if (end == 1 && isSep(path[0])) return null;
    // Хвостовой компонент `.` — отбросить вместе с разделителями.
    var i = end - 1;
    while (i >= 0 && !isSep(path[i])) {
      i--;
    }
    if (path.substring(i + 1, end) == '.' && i >= 0) {
      end = i;
      continue;
    }
    break;
  }

  // Шаг назад через последний компонент и серию разделителей.
  var i = end - 1;
  while (i >= 0 && !isSep(path[i])) {
    i--;
  }
  if (i < 0) return ''; // голое имя — родитель текущий каталог
  while (i >= 0 && isSep(path[i])) {
    i--;
  }
  if (i < 0) return path.substring(0, 1); // корень '/' (или '\' на Win)
  return path.substring(0, i + 1);
}

/// Склейка каталога и относительного пути — зеркало `Path::join`:
/// для `dir == ''` результат остаётся относительным; разделитель не
/// дублируется, если `dir` уже оканчивается на него (`/` → `/modules/…`).
String _join(String dir, String rel) {
  if (dir.isEmpty) return rel;
  if (dir.endsWith('/') || dir.endsWith('\\')) return '$dir$rel';
  return '$dir/$rel';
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
