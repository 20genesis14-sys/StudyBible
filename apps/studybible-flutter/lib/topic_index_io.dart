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

bool _isSep(int cu) => cu == 0x2f || (Platform.isWindows && cu == 0x5c);

/// Родитель каталога пути — зеркало `std::path::Path::parent()` в Rust.
/// Разбор идёт по компонентам, как `Path::components()`: разделитель на
/// POSIX — только `/` (на Windows — `/` и `\`), повторяющиеся разделители
/// схлопываются, компоненты `.` игнорируются (кроме ведущего `.` у
/// относительного пути). После отбрасывания последнего компонента
/// родитель собирается заново из оставшихся:
/// `/a/b` → `/a`, `/a` → `/`, `/` → null, `/.` → null, `a/b` → `a`,
/// `a/./b` → `a`, `a//b///` → `a`, `a/b/.` → `a`, `eng.sb` → `''`,
/// `''` → null.
String? _parentOf(String path) {
  if (path.isEmpty) return null;

  final comps = <String>[];
  var i = 0;
  final rooted = _isSep(path.codeUnitAt(0));
  if (rooted) {
    while (i < path.length && _isSep(path.codeUnitAt(i))) {
      i++;
    }
  }
  var first = true;
  while (i < path.length) {
    var j = i;
    while (j < path.length && !_isSep(path.codeUnitAt(j))) {
      j++;
    }
    final comp = path.substring(i, j);
    // `.` сохраняется только как ведущий компонент относительного пути.
    if (comp != '.' || (first && !rooted)) {
      comps.add(comp);
    }
    first = false;
    while (j < path.length && _isSep(path.codeUnitAt(j))) {
      j++;
    }
    i = j;
  }

  if (comps.isEmpty) return null; // '/', '/.', '//' — родителя нет
  comps.removeLast();
  if (comps.isEmpty) {
    // Стало пусто: у корня родителя нет, у голого имени — текущий каталог.
    return rooted ? '/' : '';
  }
  final joined = comps.join('/');
  return rooted ? '/$joined' : joined;
}

/// Склейка каталога и относительного пути — зеркало `Path::join`:
/// для `dir == ''` результат остаётся относительным; разделитель не
/// дублируется, если `dir` уже оканчивается на него (`/` → `/modules/…`).
/// На POSIX `\` — обычный символ, разделителем не считается.
String _join(String dir, String rel) {
  if (dir.isEmpty) return rel;
  if (_isSep(dir.codeUnitAt(dir.length - 1))) return '$dir$rel';
  return '$dir/$rel';
}

/// Тестовые прокси приватных хелперов (точное зеркало Rust проверяется
/// напрямую — файловые кейсы на Linux не различают `a/` и `a//`).
String? parentOfForTest(String path) => _parentOf(path);
String joinPathForTest(String dir, String rel) => _join(dir, rel);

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
