/// Заглушка моста для платформ без dart:ffi (web).
///
/// На web Rust-мост недоступен: приложение читает предвыгруженные
/// JSON-ассеты (см. data.dart), а прогресс живёт только в памяти.
library;

import 'models.dart';
import 'native_bridge.dart';
import 'refs.dart';

/// Каталог данных — в среде без файловой системы нет.
String dataDir() => '';

/// Каталог модулей .sb — на web его нет.
Future<List<SbModuleInfo>> bridgeListModules() => Future.value(const []);

/// JSON-документ модуля — на web недоступно.
Future<String?> bridgeModuleDoc(String path) => Future.value(null);

/// Глава из .sb — на web недоступно.
Future<String?> bridgeChapterDoc(String path, String book, int chapter) =>
    Future.value(null);

Future<ModuleDoc?> bridgeLoadModuleDoc(String id, String path) =>
    Future.value(null);
Future<ChapterDoc?> bridgeLoadChapterDoc(
  String path,
  String book,
  int chapter,
) => Future.value(null);

String? _stubSettings;
Future<String?> bridgeSettingsLoad() => Future.value(_stubSettings);
Future<void> bridgeSettingsSave(String json) async {
  _stubSettings = json;
}

/// Общий слой параллельных (ADR 0023) — в стабе нет.
Future<void> bridgeSetXrefLayer(bool enabled) async {}

Future<void> bridgeSetModuleCacheBudget(int mb) async {}

/// Второй ярус ссылок — в стабе нет.
Future<void> bridgeSetXrefPanel(bool enabled) async {}

/// Метаданные типов связей — в стабе пусто.
Future<List<XrefMeta>> bridgeXrefsMeta(
  String path,
  String book,
  int chapter,
) async => const [];

/// Панельные ссылки главы — в стабе пусто.
Future<List<PanelRef>> bridgeXrefsPanel(
  String path,
  String book,
  int chapter,
) async => const [];

/// Прогресс — на web только в памяти.
Future<String?> bridgeProgressLoad() => Future.value(null);
Future<void> bridgeProgressMarkRead(String book, int chapter) async {}
Future<void> bridgeProgressSetPosition(
  String book,
  int chapter,
  int verse,
) async {}
Future<void> bridgeProgressSetVerse(
  String book,
  int chapter,
  int verse,
) async {}
Future<void> bridgeProgressReset() async {}

// ---------- записи пользователя (стаб — только в памяти) ----------

final List<UserEntry> _stubEntries = [];
int _stubSeq = 0;

Future<List<UserEntry>> bridgeEntriesList(
  String kind, {
  String? module,
}) async => [
  for (final e in _stubEntries)
    if ((e.kind == kind ||
            (kind == 'hist' &&
                e.kind == 'mark' &&
                e.text.startsWith('hist'))) &&
        (module == null || e.module == module))
      e,
];

Future<List<UserEntry>> bridgeEntriesChapter(
  String module,
  String book,
  int chapter,
) async => [
  for (final e in _stubEntries)
    if (e.module == module &&
        e.book == book &&
        e.chapter == chapter &&
        const {'hl', 'note', 'mark', 'tag'}.contains(e.kind) &&
        !e.text.startsWith('hist'))
      e,
];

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
}) async {
  final now = created ?? DateTime.now().millisecondsSinceEpoch;
  final id = 'stub-${_stubSeq++}';
  _stubEntries.add(
    UserEntry(
      id: id,
      module: module,
      kind: kind,
      book: book,
      chapter: chapter,
      verse: verse,
      text: text,
      context: context,
      frag: frag,
      created: now,
      updated: now,
    ),
  );
  return id;
}

Future<List<({int s, int e})>> bridgeFragRanges(
  String verseText,
  String frag,
) async => const [];

Future<bool> bridgeEntryUpdate(String id, String text) async {
  final i = _stubEntries.indexWhere((e) => e.id == id);
  if (i < 0) return false;
  final e = _stubEntries[i];
  _stubEntries[i] = UserEntry(
    id: e.id,
    module: e.module,
    kind: e.kind,
    book: e.book,
    chapter: e.chapter,
    verse: e.verse,
    text: text,
    context: e.context,
    created: e.created,
    updated: DateTime.now().millisecondsSinceEpoch,
  );
  return true;
}

Future<bool> bridgeEntryRemove(String id) async {
  final before = _stubEntries.length;
  _stubEntries.removeWhere((e) => e.id == id);
  return _stubEntries.length != before;
}

/// Перепривязка записей — стаб (вопрос №12; на этой платформе нет).
Future<String?> bridgeEntriesRelink() async => null;

/// Чужие записи к стиху — стаб (этап А в.12; на этой платформе нет).
Future<List<UserEntry>> bridgeEntriesForeign(
  String module,
  String book,
  int chapter,
  int verse,
) async => const [];

/// Сироты, экспорт/импорт записей — стаб.
Future<List<String>> bridgeOrphanIds() async => const [];
Future<int?> bridgeEntriesExport(String dest) async => null;
Future<int?> bridgeEntriesExportMd(String dest) async => null;
Future<String?> bridgeEntriesImport(String src) async => null;

// ---------- словарь (стаб — пусто) ----------

Future<List<DictEntryInfo>> bridgeDictEntries(
  String path, {
  int offset = 0,
  int limit = 200,
  String prefix = '',
}) async => const [];

Future<DictArticleInfo?> bridgeDictEntry(String path, int ord) async => null;

/// Strict-вариант в заглушке совпадает с обычным (моста нет — пусто).
Future<List<DictEntryInfo>> bridgeDictEntriesStrict(
  String path, {
  int offset = 0,
  int limit = 200,
  String prefix = '',
}) async => const [];

// ---------- поиск (стаб — пусто) ----------

Future<List<SearchHit>> bridgeModuleSearch(
  String modulePath,
  String query, {
  int limit = 50,
}) async => const [];

Future<List<SearchHit>> bridgeNotesSearch(
  String modulePath,
  String query, {
  int limit = 50,
}) async => const [];

Future<List<SearchHit>> bridgeModuleStrongSearch(
  String modulePath,
  String code, {
  int offset = 0,
  int limit = 50,
}) async => const [];

/// Тонкий индекс step-orig-idx в заглушке недоступен.
Future<List<SearchHit>> bridgeOrigOccurrences(
  String modulePath, {
  String field = 'strong',
  String value = '',
  int offset = 0,
  int limit = 50,
}) async => const [];

/// Whether the last occurrences request used a limited fallback.
bool bridgeLastOrigLimited() => false;

/// Семантический поиск semantic-vec в заглушке недоступен.
Future<List<SearchHit>> bridgeSemanticSearch(
  String modulePath,
  String query, {
  int limit = 20,
}) async => const [];

/// Strict-вариант в заглушке совпадает с обычным.
Future<List<SearchHit>> bridgeSemanticSearchStrict(
  String modulePath,
  String query, {
  int limit = 20,
}) async => const [];
