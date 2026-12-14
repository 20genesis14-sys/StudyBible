/// Нативная реализация моста к Rust-ядру через flutter_rust_bridge.
///
/// Загружает libstudybible_flutter_bridge (собирается Dart build hook
/// `hook/build.dart` через flutter_rust_bridge_hooks → native_toolchain_rust).
/// Под `flutter test` flutter_tester не добавляет native-asset в пути
/// dlopen — тогда .so ищется вручную (`_findLib`). Каталог данных —
/// `STUDYBIBLE_DATA`
/// (по умолчанию `~/StudyBible-data`, на Windows `C:\StudyBible-data`).
library;

import 'dart:io';
import 'dart:typed_data';

import 'package:flutter/services.dart' show rootBundle;
import 'package:flutter_rust_bridge/flutter_rust_bridge_for_generated.dart'
    show ExternalLibrary;

import 'package:path_provider/path_provider.dart';

import 'frag.dart';
import 'models.dart';
import 'native_bridge.dart';
import 'refs.dart';
import 'src/rust/frb_generated.dart';
import 'src/rust/api/module.dart' as api_module;
import 'src/rust/api/orig_idx.dart' as api_orig_idx;
import 'src/rust/api/semantic.dart' as api_semantic;
import 'src/rust/api/userdata.dart' as api_userdata;
import 'src/rust/api/voice.dart' as api_voice;

/// Инициализация RustLib — один раз на процесс.
Future<void>? _init;

Future<void> _ensureInit() => _init ??= _initImpl();

Future<void> _initImpl() async {
  if (Platform.isAndroid || Platform.isIOS) {
    _mobileDataDir = (await getApplicationDocumentsDirectory()).path;
  }
  await _seedBundledModules();
  try {
    await RustLib.init();
    return;
  } catch (_) {
    // flutter test не раскладывает hook-ассеты по путям dlopen —
    // ищем собранную библиотеку сами и отдаём её явно.
  }
  final lib = _findLib();
  if (lib == null) {
    // Повторный вызов — вернёт исходную ошибку загрузки.
    await RustLib.init();
    return;
  }
  await RustLib.init(externalLibrary: ExternalLibrary.open(lib.path));
}

/// Модуль, упакованный в сборку как ассет `.sbz` (решение
/// 08.10.2026: один базовый перевод; дополнено 10.10.2026 — второй
/// базовый: eng-kjv2006, KJV 1769 со Стронгом и параллельными,
/// public domain). .sbz читается store напрямую
/// (распаковка в ОЗУ при открытии), распаковывать не нужно.
/// 10.10.2026 — + `openbible-xrefs`: общий слой параллельных мест
/// (ADR 0023), сидируется так же, но это `kind="layer"`, в списках
/// переводов не показывается.
/// 16.10.2026 — слой заменён консенсусным `xrefs-consensus`
/// (семейный скоринг по 18 источникам, ~199k целей); `openbible-xrefs`
/// остаётся фолбэком в `bridgeSetXrefLayer` для старых установок.
const _bundledModules = ['russyn', 'eng-kjv2006', 'xrefs-consensus'];

/// Скопировать встроенные .sbz в каталог данных при первом запуске:
/// пропускаем модуль, если уже есть .sb или .sbz — импортированные
/// пользователем и ранее посеянные файлы не трогаем.
Future<void> _seedBundledModules() async {
  final dir = Directory(_modulesDir());
  for (final id in _bundledModules) {
    final sbz = File('${dir.path}${Platform.pathSeparator}$id.sbz');
    final sb = File('${dir.path}${Platform.pathSeparator}$id.sb');
    if (sbz.existsSync() || sb.existsSync()) continue;
    try {
      final bytes = await rootBundle.load('assets/modules/$id.sbz');
      await dir.create(recursive: true);
      await sbz.writeAsBytes(bytes.buffer.asUint8List(), flush: true);
    } catch (e) {
      stderr.writeln('[bridge] распаковка модуля $id: $e');
    }
  }
}

/// Имя динамической библиотеки моста на текущей платформе.
String get _libName {
  if (Platform.isWindows) return 'studybible_flutter_bridge.dll';
  if (Platform.isMacOS) return 'libstudybible_flutter_bridge.dylib';
  return 'libstudybible_flutter_bridge.so';
}

/// Поиск собранной библиотеки моста в типичных местах сборки.
/// Путь относителен к корню пакета (там живёт `flutter test`).
File? _findLib() {
  final sep = Platform.pathSeparator;
  final name = _libName;
  final candidates = <String>[
    'rust${sep}target${sep}release$sep$name',
    'rust${sep}target${sep}debug$sep$name',
    // Крейт — член workspace, артефакты лежат в общем target/ корня.
    '..$sep..${sep}target${sep}debug$sep$name',
    '..$sep..${sep}target${sep}release$sep$name',
    'build${sep}native_assets${sep}linux$sep$name',
  ];
  for (final c in candidates) {
    final f = File(c);
    if (f.existsSync()) return f;
  }
  // Самый свежий результат сборки Dart build hook (flutter test).
  final hooks = Directory('.dart_tool${sep}hooks_runner');
  if (hooks.existsSync()) {
    final hits =
        hooks
            .listSync(recursive: true)
            .whereType<File>()
            .where((f) => f.path.endsWith('$sep$name'))
            .toList()
          ..sort(
            (a, b) => b.statSync().modified.compareTo(a.statSync().modified),
          );
    if (hits.isNotEmpty) return hits.first;
  }
  return null;
}

/// Каталог данных: STUDYBIBLE_DATA или ~/StudyBible-data (C:\StudyBible-data);
/// на Android/iOS — каталог документов приложения (path_provider).
String dataDir() {
  final env = Platform.environment['STUDYBIBLE_DATA'];
  if (env != null && env.isNotEmpty) return env;
  final home =
      Platform.environment['HOME'] ?? Platform.environment['USERPROFILE'] ?? '';
  if (Platform.isAndroid || Platform.isIOS) {
    // path_provider резолвится в _initImpl; до первого вызова моста —
    // фоллбэк на домашний путь (обычно файлы приложения).
    return _mobileDataDir ?? '$home${Platform.pathSeparator}StudyBible-data';
  }
  if (Platform.isWindows) {
    // Решение 08.10.2026: никаких абсолютных путей — данные живут
    // в пользовательском каталоге (видимое место для импорта модулей
    // и бэкапа userdata).
    return '$home${Platform.pathSeparator}Documents${Platform.pathSeparator}StudyBible-data';
  }
  return '$home${Platform.pathSeparator}StudyBible-data';
}

/// Заполненный каталог документов на мобильных (ленивая инициализация
/// до первого обращения к мосту, см. _ensureInit).
String? _mobileDataDir;

String _modulesDir() => '${dataDir()}${Platform.pathSeparator}modules';

/// Тестовая БД — лениво, один раз на изолят.
String? _testUserdataPath;

/// Под flutter test (FLUTTER_TEST=true) пользовательская БД уходит
/// во временный каталог — тесты не трогают реальный userdata.db.
/// flutter test гоняет файлы в параллельных изолятах — каждому свой
/// свежий userdata.db (Platform.script у всех одинаковый, поэтому
/// просто уникальный каталог на изолят). Иначе записи соседнего файла
/// или прошлого запуска ломают дедуп истории и дефолты настроек.
String _userdataPath() {
  if (Platform.environment['FLUTTER_TEST'] == 'true') {
    return _testUserdataPath ??=
        '${Directory.systemTemp.createTempSync('studybible-test-').path}${Platform.pathSeparator}userdata.db';
  }
  return '${dataDir()}${Platform.pathSeparator}userdata.db';
}

/// Модули .sb в каталоге данных; пусто, если каталога нет или мост упал.
Future<List<SbModuleInfo>> bridgeListModules() async {
  try {
    await _ensureInit();
    final list = await api_module.listModules(dir: _modulesDir());
    return [
      for (final m in list)
        SbModuleInfo(
          id: m.id,
          title: m.title,
          language: m.language,
          path: m.path,
          kind: m.kind,
        ),
    ];
  } catch (_) {
    return const [];
  }
}

/// Ошибки моста — не фатальны: лог в stderr, ответ «нет данных»,
/// и UI остаётся на фоллбэках (JSON-ассеты / прогресс в памяти).
Future<T?> _guard<T>(String what, Future<T?> Function() f) async {
  try {
    await _ensureInit();
    return await f();
  } catch (e) {
    stderr.writeln('[bridge] $what: $e');
    return null;
  }
}

/// Найти слойный файл в каталоге модулей: первый существующий
/// `id.sbz`/`.sb` из [ids]; '' — ничего нет.
String _findLayerFile(List<String> ids) {
  final dir = _modulesDir();
  for (final id in ids) {
    for (final ext in ['sbz', 'sb']) {
      final f = File('$dir${Platform.pathSeparator}$id.$ext');
      if (f.existsSync()) return f.path;
    }
  }
  return '';
}

/// Native unpacked-module cache budget, in MiB.
Future<void> bridgeSetModuleCacheBudget(int mb) =>
    _guard('moduleCacheBudget', () async {
      await api_module.moduleCacheBudgetSet(mb: mb);
    }).then((_) {});

/// Общий слой параллельных мест (ADR 0023): файл `xrefs-consensus`
/// в каталоге модулей (фолбэк — старый `openbible-xrefs`). Мост
/// подмешивает его ссылки модулям без собственных `x`-спанов;
/// настройка — `settings.externalXrefs`.
Future<void> bridgeSetXrefLayer(bool enabled) => _guard('xrefLayer', () async {
  final path = enabled
      ? _findLayerFile(const ['xrefs-consensus', 'openbible-xrefs'])
      : '';
  await api_module.xrefLayerSet(path: path);
}).then((_) {});

/// Второй ярус ссылок (`xrefs-consensus-plus`, «показать ещё»):
/// не подмешивается в главу — читается лениво через
/// [bridgeXrefsPanel]. Файл необязателен: нет — панель пуста.
Future<void> bridgeSetXrefPanel(bool enabled) => _guard('xrefPanel', () async {
  final path = enabled ? _findLayerFile(const ['xrefs-consensus-plus']) : '';
  await api_module.xrefPanelSet(path: path);
}).then((_) {});

/// Цели консенсусного слоя главы с типами связи (`xrefs_meta`):
/// метки уже в версификации модуля, в OSIS-профиле имён (клиент
/// локализует `localizeRefs`). Для фильтров UI по типу связи.
Future<List<XrefMeta>> bridgeXrefsMeta(String path, String book, int chapter) =>
    _guard(
      'xrefsMeta',
      () =>
          api_module.chapterXrefsMeta(path: path, book: book, chapter: chapter),
    ).then(
      (v) => [
        for (final x in v ?? const <api_module.XrefMetaItem>[])
          XrefMeta(x.verse.toInt(), x.label, [
            for (final k in x.kinds.split(','))
              if (k.isNotEmpty) k,
          ], x.score.toInt()),
      ],
    );

/// Панельные ссылки главы модуля [path] (версификация модуля).
Future<List<PanelRef>> bridgeXrefsPanel(
  String path,
  String book,
  int chapter,
) =>
    _guard(
      'xrefsPanel',
      () => api_module.chapterXrefsPanel(
        path: path,
        book: book,
        chapter: chapter,
      ),
    ).then(
      (v) => [for (final x in v ?? const []) PanelRef(x.verse.toInt(), x.refs)],
    );

/// JSON-документ модуля формата export.rs (без глав).
Future<String?> bridgeModuleDoc(String path) =>
    _guard('moduleDoc', () => api_module.moduleDoc(path: path));

/// Глава в формате export.rs; null — если её нет в модуле.
Future<String?> bridgeChapterDoc(String path, String book, int chapter) =>
    _guard(
      'chapterDoc',
      () => api_module.chapterDoc(path: path, book: book, chapter: chapter),
    );

SpanDoc _spanFromInfo(api_module.SpanDocInfo s) {
  if (s.kind == 'v') return VerseSpanDoc(s.verse.toInt());
  if (s.kind == 'f' || s.kind == 'x') {
    return NoteSpanDoc(
      kind: s.kind,
      caller: s.caller,
      text: s.text,
      attrs: s.attrs,
    );
  }
  return TextSpanDoc(text: s.text, style: s.style, attrs: s.attrs);
}

BlockDoc _blockFromInfo(api_module.BlockDocInfo b) => BlockDoc(
  kind: switch (b.kind) {
    'q' => BlockKind.poetry,
    'h' => BlockKind.heading,
    'd' => BlockKind.superscription,
    'b' => BlockKind.blank,
    _ => BlockKind.paragraph,
  },
  marker: b.marker,
  spans: [for (final s in b.spans) _spanFromInfo(s)],
);

/// Прямая типизированная загрузка главы из `.sb` без JSON-строки.
Future<ChapterDoc?> bridgeLoadChapterDoc(
  String path,
  String book,
  int chapter,
) async {
  final info = await _guard(
    'chapterDocTyped',
    () => api_module.chapterDocTyped(path: path, book: book, chapter: chapter),
  );
  if (info == null) return null;
  return ChapterDoc(
    number: info.number.toInt(),
    blocks: [for (final b in info.blocks) _blockFromInfo(b)],
    variants: [
      for (final v in info.variants)
        VariantDoc(
          verse: v.verse.toInt(),
          tokenFrom: v.tokenFrom.toInt(),
          tokenTo: v.tokenTo.toInt(),
          readings: [
            for (final r in v.readings)
              ReadingDoc(
                text: r.text,
                isBase: r.isBase,
                witnesses: r.witnesses,
              ),
          ],
        ),
    ],
    layerMismatch: info.layerMismatch,
  );
}

/// Прямая типизированная загрузка документа модуля из `.sb` без JSON-строки.
Future<ModuleDoc?> bridgeLoadModuleDoc(String id, String path) async {
  final info = await _guard(
    'moduleDocTyped',
    () => api_module.moduleDocTyped(path: path),
  );
  if (info == null) return null;
  return ModuleDoc(
    id: info.id.isEmpty ? id : info.id,
    title: info.title,
    language: info.language,
    kind: info.kind.isEmpty ? 'bible' : info.kind,
    features: info.features,
    rights: info.rights,
    versification: info.versification,
    books: [
      for (final b in info.books)
        BookDoc(code: b.code, title: b.title, chapters: b.chapters.toInt()),
    ],
    chapters: {},
    verseCounts: {for (final vc in info.verseCounts) vc.key: vc.count.toInt()},
    chapterLoader: (code, n) => bridgeChapterDoc(path, code, n),
    typedChapterLoader: (code, n) => bridgeLoadChapterDoc(path, code, n),
  );
}

Future<String?> bridgeSettingsLoad() => _guard(
  'settingsLoad',
  () => api_userdata.settingsLoad(path: _userdataPath()),
);

Future<void> bridgeSettingsSave(String json) => _guard(
  'settingsSave',
  () => api_userdata.settingsSave(path: _userdataPath(), json: json),
);

Future<String?> bridgeProgressLoad() => _guard(
  'progressLoad',
  () => api_userdata.progressLoad(path: _userdataPath()),
);

Future<void> bridgeProgressMarkRead(String book, int chapter) => _guard(
  'progressMarkRead',
  () => api_userdata.progressMarkRead(
    path: _userdataPath(),
    book: book,
    chapter: chapter,
  ),
);

Future<void> bridgeProgressSetPosition(String book, int chapter, int verse) =>
    _guard(
      'progressSetPosition',
      () => api_userdata.progressSetPosition(
        path: _userdataPath(),
        book: book,
        chapter: chapter,
        verse: verse,
      ),
    );

Future<void> bridgeProgressSetVerse(String book, int chapter, int verse) =>
    _guard(
      'progressSetVerse',
      () => api_userdata.progressSetVerse(
        path: _userdataPath(),
        book: book,
        chapter: chapter,
        verse: verse,
      ),
    );

Future<void> bridgeProgressReset() => _guard(
  'progressReset',
  () => api_userdata.progressReset(path: _userdataPath()),
);

// ---------- записи пользователя (заметки/закладки/выделения) ----------

UserEntry _entry(api_userdata.UserEntryInfo e) => UserEntry(
  id: e.id,
  module: e.module,
  kind: e.kind,
  book: e.book,
  chapter: e.chapter.toInt(),
  verse: e.verse.toInt(),
  text: e.text,
  context: e.context,
  frag: e.frag,
  created: e.created.toInt(),
  updated: e.updated.toInt(),
);

/// Записи одного вида; module=null — по всем модулям.
Future<List<UserEntry>> bridgeEntriesList(String kind, {String? module}) async {
  final list = await _guard(
    'entriesList',
    () => api_userdata.entriesList(
      path: _userdataPath(),
      kind: kind,
      module: module,
    ),
  );
  return [
    for (final e in list ?? const <api_userdata.UserEntryInfo>[]) _entry(e),
  ];
}

/// Все живые записи пользователя (`hl`, `note`, `mark`, `tag`) одной главы.
Future<List<UserEntry>> bridgeEntriesChapter(
  String module,
  String book,
  int chapter,
) async {
  final list = await _guard(
    'entriesChapter',
    () => api_userdata.entriesChapter(
      path: _userdataPath(),
      module: module,
      book: book,
      chapter: chapter,
    ),
  );
  return [
    for (final e in list ?? const <api_userdata.UserEntryInfo>[]) _entry(e),
  ];
}

/// Добавить запись к стиху модуля; null — ошибка моста.
/// [frag] — селектор куска стиха `{exact,pre,post}` (JSON);
/// [created] — общая метка времени пачки (одно действие на
/// несколько стихов), null = сейчас.
Future<String?> bridgeEntryAdd({
  required String kind,
  required String module,
  required String book,
  required int chapter,
  required int verse,
  required String text,
  required String context,
  String frag = '',
  int? created,
}) => _guard(
  'entryAdd',
  () => api_userdata.entryAdd(
    path: _userdataPath(),
    kind: kind,
    module: module,
    book: book,
    chapter: chapter,
    verse: verse,
    text: text,
    context: context,
    frag: frag,
    created: created,
  ),
);

/// Диапазоны frag-селектора в тексте стиха: байтовые пары ядра →
/// UTF-16 индексы строки. Пусто — селектор не нашёлся (не красим).
Future<List<({int s, int e})>> bridgeFragRanges(
  String verseText,
  String frag,
) async {
  if (frag.isEmpty) return const [];
  final pairs = await _guard(
    'fragRanges',
    () async => api_userdata.fragRanges(text: verseText, frag: frag),
  );
  if (pairs == null) return const [];
  return byteToUtf16(verseText, [for (final n in pairs) n.toInt()]);
}

Future<bool> bridgeEntryUpdate(String id, String text) async =>
    await _guard(
      'entryUpdate',
      () => api_userdata.entryUpdate(path: _userdataPath(), id: id, text: text),
    ) ==
    true;

Future<bool> bridgeEntryRemove(String id) async =>
    await _guard(
      'entryRemove',
      () => api_userdata.entryRemove(path: _userdataPath(), id: id),
    ) ==
    true;

/// Перепривязка записей после установки/обновления модуля (вопрос №12):
/// возвращает строку-итог или null при ошибке моста.
Future<String?> bridgeEntriesRelink() async {
  await _ensureInit();
  return _guard('entriesRelink', () async {
    return api_userdata.entriesRelink(path: _userdataPath());
  });
}

/// Записи других модулей к стиху (в.12, этап А): только по
/// установленным модулям, координаты — в их родных сетках.
Future<List<UserEntry>> bridgeEntriesForeign(
  String module,
  String book,
  int chapter,
  int verse,
) async {
  final list = await _guard(
    'entriesForeign',
    () => api_userdata.entriesForeignList(
      path: _userdataPath(),
      module: module,
      book: book,
      chapter: chapter,
      verse: verse,
    ),
  );
  return [
    for (final e in list ?? const <api_userdata.UserEntryInfo>[]) _entry(e),
  ];
}

/// Id записей-сирот из последнего прогона relink — секция
/// «Потерянные» на экране записей.
Future<List<String>> bridgeOrphanIds() async {
  await _ensureInit();
  final list = await _guard(
    'orphanIds',
    () async => api_userdata.orphanIds(path: _userdataPath()),
  );
  return list ?? const [];
}

/// Экспорт записей в zip-файл `dest`; число записей или null.
Future<int?> bridgeEntriesExport(String dest) async {
  await _ensureInit();
  return _guard('entriesExport', () async {
    final n = await api_userdata.entriesExport(
      path: _userdataPath(),
      file: dest,
    );
    return n.toInt();
  });
}

/// Экспорт записей в Markdown-файл `dest`; число записей или null.
Future<int?> bridgeEntriesExportMd(String dest) async {
  await _ensureInit();
  return _guard('entriesExportMd', () async {
    final n = await api_userdata.entriesExportMd(
      path: _userdataPath(),
      file: dest,
    );
    return n.toInt();
  });
}

/// Импорт записей из zip-файла `src`; строка-итог или null.
Future<String?> bridgeEntriesImport(String src) async {
  await _ensureInit();
  return _guard('entriesImport', () async {
    return api_userdata.entriesImport(path: _userdataPath(), file: src);
  });
}

// ---------- версификации (ADR 0015, вопрос 8) ----------

/// Перевод стиха между версификациями через org (ядро):
/// `fromVrs`/`toVrs` — имена `.vrs` ('rsc','eng','vul',…).
/// Ошибка моста/неизвестная версификация — тот же номер.
Future<List<({String book, int chapter, int verse})>> bridgeConvertVerse(
  String book,
  int chapter,
  int verse,
  String fromVrs,
  String toVrs,
) async {
  final pts = await _guard(
    'convertVerse',
    () => api_module.convertVerse(
      book: book,
      chapter: chapter,
      verse: verse,
      fromVrs: fromVrs,
      toVrs: toVrs,
    ),
  );
  if (pts == null) {
    return [(book: book, chapter: chapter, verse: verse)];
  }
  return [
    for (final p in pts)
      (book: p.book, chapter: p.chapter.toInt(), verse: p.verse.toInt()),
  ];
}

// ---------- словарь (entries, ADR 0016) ----------

/// Страница заголовков словаря; prefix — строчный префикс norm.
Future<List<DictEntryInfo>> bridgeDictEntries(
  String path, {
  int offset = 0,
  int limit = 200,
  String prefix = '',
}) async {
  final list = await _guard(
    'dictEntries',
    () => api_module.dictEntries(
      path: path,
      offset: offset,
      limit: limit,
      prefix: prefix,
    ),
  );
  return [
    for (final e in list ?? const <api_module.DictEntry>[])
      DictEntryInfo(ord: e.ord.toInt(), headword: e.headword),
  ];
}

/// Интерактивный вариант [bridgeDictEntries]: ошибки моста НЕ
/// глотаются (в отличие от `_guard`-версии) — экран словаря отличает
/// сбой от «статей нет» и показывает error-состояние с повтором.
Future<List<DictEntryInfo>> bridgeDictEntriesStrict(
  String path, {
  int offset = 0,
  int limit = 200,
  String prefix = '',
}) async {
  await _ensureInit();
  final list = await api_module.dictEntries(
    path: path,
    offset: offset,
    limit: limit,
    prefix: prefix,
  );
  return [
    for (final e in list)
      DictEntryInfo(ord: e.ord.toInt(), headword: e.headword),
  ];
}

/// Статья словаря по ord; null — нет такой или модуль не словарь.
Future<DictArticleInfo?> bridgeDictEntry(String path, int ord) async {
  final a = await _guard(
    'dictEntry',
    () => api_module.dictEntry(path: path, ord: ord),
  );
  return a == null
      ? null
      : DictArticleInfo(ord: a.ord.toInt(), headword: a.headword, text: a.text);
}

// ---------- поиск ----------

/// Поиск по FTS-индексу модуля; кэш-файл — `<module>.idx` рядом.
Future<List<SearchHit>> bridgeModuleSearch(
  String modulePath,
  String query, {
  int limit = 50,
}) async {
  final hits = await _guard(
    'moduleSearch',
    () => api_module.moduleSearch(
      modulePath: modulePath,
      cachePath: '$modulePath.idx',
      query: query,
      limit: limit,
    ),
  );
  return [
    for (final h in hits ?? const <api_module.SearchHitInfo>[])
      SearchHit(
        book: h.book,
        chapter: h.chapter.toInt(),
        verse: h.verse.toInt(),
        snippet: h.snippet,
      ),
  ];
}

/// Поиск по сноскам/параллельным местам модуля — те же операторы.
Future<List<SearchHit>> bridgeNotesSearch(
  String modulePath,
  String query, {
  int limit = 50,
}) async {
  final hits = await _guard(
    'moduleNotesSearch',
    () => api_module.moduleNotesSearch(
      modulePath: modulePath,
      cachePath: '$modulePath.idx',
      query: query,
      limit: limit,
    ),
  );
  return [
    for (final h in hits ?? const <api_module.SearchHitInfo>[])
      SearchHit(
        book: h.book,
        chapter: h.chapter.toInt(),
        verse: h.verse.toInt(),
        snippet: h.snippet,
      ),
  ];
}

/// Поиск стихов по номеру Стронга (обратная сторона омнибокса):
/// при валидном слое `{id}-strongs` — по его `links` (совпавшие
/// слова помечены `[ ]` в сниппете), иначе — по собственной
/// разметке модуля. `code` — как ввёл пользователь (разбор —
/// на стороне ядра: добивка нулями и регистр не влияют).
Future<List<SearchHit>> bridgeModuleStrongSearch(
  String modulePath,
  String code, {
  int offset = 0,
  int limit = 50,
}) async {
  final hits = await _guard(
    'moduleStrongSearch',
    () => api_module.moduleStrongSearch(
      modulePath: modulePath,
      cachePath: '',
      code: code,
      offset: offset,
      limit: limit,
    ),
  );
  return [
    for (final h in hits ?? const <api_module.SearchHitInfo>[])
      SearchHit(
        book: h.book,
        chapter: h.chapter.toInt(),
        verse: h.verse.toInt(),
        snippet: h.snippet,
      ),
  ];
}

/// Морфемы оригинала для wid из тонкого индекса step-orig-idx
/// (ADR 0032) — JSON-массив `[{strong, morph, lemma, gloss, eid, sns}]`.
/// Тесты/отладка; карточка берёт те же данные внутри `@lex:`-запроса.
Future<String> bridgeOrigToken(String modulePath, String wid) async {
  final raw = await _guard(
    'origToken',
    () => api_orig_idx.origToken(modulePath: modulePath, wid: wid),
  );
  return raw ?? '[]';
}

/// «Все вхождения» из карточки Стронга — тонкий индекс step-orig-idx
/// (ADR 0032): постинг-листы оригинала вместо слоя перевода. Без
/// индекс-модуля ядро само падает на прежний strong-поиск
/// (слой `{id}-strongs` или собственная разметка перевода).
Future<List<SearchHit>> bridgeOrigOccurrences(
  String modulePath, {
  String field = 'strong',
  String value = '',
  int offset = 0,
  int limit = 50,
}) async {
  final hits = await _guard(
    'origOccurrences',
    () => api_orig_idx.origOccurrences(
      modulePath: modulePath,
      field: field,
      value: value,
      offset: offset,
      limit: limit,
    ),
  );
  return [
    for (final h in hits ?? const <api_module.SearchHitInfo>[])
      SearchHit(
        book: h.book,
        chapter: h.chapter.toInt(),
        verse: h.verse.toInt(),
        snippet: h.snippet,
      ),
  ];
}

/// Native resolves the index inside Rust and does not report a fallback.
bool bridgeLastOrigLimited() => false;

/// Семантический поиск «стихи о X» — модуль semantic-vec (ADR 0032):
/// словарь запроса → постинги A + соседи C + FTS → реранк D → топ-K.
/// Без модуля — пустой ответ; ни модели, ни сети на базовом пути.
Future<List<SearchHit>> bridgeSemanticSearch(
  String modulePath,
  String query, {
  int limit = 20,
}) async {
  final hits = await _guard(
    'semanticSearch',
    () => api_semantic.semanticSearch(
      modulePath: modulePath,
      query: query,
      limit: limit,
    ),
  );
  return [
    for (final h in hits ?? const <api_module.SearchHitInfo>[])
      SearchHit(
        book: h.book,
        chapter: h.chapter.toInt(),
        verse: h.verse.toInt(),
        snippet: h.snippet,
      ),
  ];
}

/// Интерактивный вариант [bridgeSemanticSearch]: ошибки моста
/// пробрасываются вызывающему — тематический поиск отличает сбой
/// от «ничего не найдено» и показывает error-состояние.
Future<List<SearchHit>> bridgeSemanticSearchStrict(
  String modulePath,
  String query, {
  int limit = 20,
}) async {
  await _ensureInit();
  final hits = await api_semantic.semanticSearch(
    modulePath: modulePath,
    query: query,
    limit: limit,
  );
  return [
    for (final h in hits)
      SearchHit(
        book: h.book,
        chapter: h.chapter.toInt(),
        verse: h.verse.toInt(),
        snippet: h.snippet,
      ),
  ];
}

// ---------- автоударения (RUAccent, нейробэкенд; ADR 0017) ----------

/// Загрузить модель акцентуации из ассетов (один раз на процесс —
/// мемоизируется вызывающей стороной). Ошибки моста — молча:
/// чтение идёт без ударений.
Future<void> bridgeAccentInit(
  Uint8List model,
  String vocab,
  String yo,
  String lexicon,
) => _guard(
  'accentInit',
  () => api_voice.accentInit(
    model: model,
    vocab: vocab,
    yo: yo,
    lexicon: lexicon,
  ),
);

/// Текст с ударениями U+0301 и ё по словарю; при любой ошибке —
/// исходный текст (чтение не должно падать из-за ударений).
Future<String> bridgeAccentText(String text) async =>
    await _guard('accentText', () => api_voice.accentText(text: text)) ?? text;
