/// Настройки и пользовательский прогресс.
///
/// Настройки пока в памяти. Прогресс на нативных платформах
/// персистируется через Rust-мост в store::UserData (userdata.db
/// в каталоге данных); на web — только в памяти.
library;

import 'dart:async';
import 'dart:convert';
import 'dart:ui' show Color, FontWeight;

import 'package:flutter/foundation.dart';
import 'package:flutter/services.dart' show FontLoader, rootBundle;

// Прогресс через мост; на web — заглушка без сохранения.
import 'native_bridge_stub.dart'
    if (dart.library.io) 'native_bridge_io.dart'
    if (dart.library.js_interop) 'native_bridge_web.dart';
import 'native_bridge.dart' show UserEntry;
import 'data.dart' show installedModules, mainModuleId;
import 'error_log.dart';
import 'theme.dart';

/// Два варианта вёрстки главы.
enum LayoutMode { paragraphs, versePerLine, book }

/// Режим экрана чтения (ADR 0015): «Чтение» — чистый текст без
/// учебных меток; «Изучение» — стих на строку, маркеры сносок,
/// параллельных мест и номеров Стронга.
enum ReaderMode { reading, study }

/// Режим подстрочника (Фаза 4, ADR 0025): контекстный глосс текста
/// (`step-orig`) или словарный глосс `dStrong` + краткая морфология.
enum InterlinearMode { contextual, dictionary }

/// Ширина текстовой колонки на десктопе.
enum ColumnWidth { reading, full }

/// Вид результатов поиска (DECISIONS «Поиск»): плоский список или
/// аккордеон по книгам. Выбор пока живёт в состоянии экрана;
/// поле сериализуется — возможность «запоминать вид» есть в коде,
/// в интерфейс настроек сознательно не выносится.
enum SearchResultsView { list, books }

/// Шрифт основного текста главы.
enum ReadingFont {
  /// Literata — шрифт Google для чтения с экрана.
  literata,

  /// Gentium Book Plus — SIL, книжный набор с широкой поддержкой Unicode.
  gentium,

  /// Системный (Roboto/по умолчанию платформы).
  system,

  /// PT Serif — книжная антиква (ADR 0015).
  ptSerif,

  // Кандидаты на расширение набора (прогон по читаемости). Новые
  // значения добавлять строго в конец — в настройках хранится индекс.
  /// Lora — книжная антиква, переменная насыщенность.
  lora,

  /// Alegreya — спроектирована для длительного чтения.
  alegreya,

  /// Source Serif 4 — переменная, Adobe.
  sourceSerif,

  /// Roboto Serif — надгробие: шрифт вырезан из бандла (тяжёлый).
  robotoSerif,

  /// Charis SIL — надгробие: шрифт вырезан из бандла.
  charisSil,

  /// Paper Mono — надгробие: шрифт вырезан из бандла.
  paperMono,
}

/// Значения, чьи файлы вырезаны из бандла: скрываются из выбора,
/// сохранённый выбор коэрсится в [ReadingFont.literata] при загрузке.
/// Значения остаются в enum — в настройках хранится индекс.
const Set<ReadingFont> kRemovedReadingFonts = {
  ReadingFont.robotoSerif,
  ReadingFont.charisSil,
  ReadingFont.paperMono,
};

/// Шрифты вне web-манифеста (pubspec): фоллбэк-проба движка качает
/// каждое объявленное семейство при старте, поэтому опциональные
/// грузятся явно через [ensureReadingFontLoaded] при выборе.
const Map<ReadingFont, List<String>> kLazyReadingFontAssets = {
  ReadingFont.ptSerif: [
    'assets/fonts/PTSerif-Regular.ttf',
    'assets/fonts/PTSerif-Italic.ttf',
    'assets/fonts/PTSerif-Bold.ttf',
    'assets/fonts/PTSerif-BoldItalic.ttf',
  ],
  ReadingFont.lora: [
    'assets/fonts/Lora-VF.ttf',
    'assets/fonts/Lora-Italic-VF.ttf',
  ],
  ReadingFont.alegreya: [
    'assets/fonts/Alegreya-VF.ttf',
    'assets/fonts/Alegreya-Italic-VF.ttf',
  ],
  ReadingFont.sourceSerif: [
    'assets/fonts/SourceSerif4-VF.ttf',
    'assets/fonts/SourceSerif4-Italic-VF.ttf',
  ],
};

final Map<ReadingFont, Future<bool>> _lazyFontLoads = {};

/// Грузит файлы ленивого шрифта [f] через FontLoader; no-op для
/// семейств из манифеста. Возвращает false при неудаче — вызывающий
/// оставляет прежний шрифт.
Future<bool> ensureReadingFontLoaded(ReadingFont f) {
  if (!kLazyReadingFontAssets.containsKey(f)) return Future.value(true);
  return _lazyFontLoads.putIfAbsent(f, () async {
    final family = readingFontFamily(f);
    if (family == null) return true;
    final loader = FontLoader(family);
    for (final path in kLazyReadingFontAssets[f]!) {
      loader.addFont(rootBundle.load(path));
    }
    try {
      await loader.load();
      return true;
    } catch (e, st) {
      // Шрифт не загрузился — вызывающий оставляет прежний; провал
      // фиксируем в журнале (BUGS 18.10.2026).
      errorLog.logError('settings.font.load', e, st);
      _lazyFontLoads.remove(f);
      return false;
    }
  });
}

/// Имя семейства из pubspec (null — системный).
String? readingFontFamily(ReadingFont f) => switch (f) {
  ReadingFont.literata => 'Literata',
  ReadingFont.gentium => 'GentiumBookPlus',
  ReadingFont.system => null,
  ReadingFont.ptSerif => 'PTSerif',
  ReadingFont.lora => 'Lora',
  ReadingFont.alegreya => 'Alegreya',
  ReadingFont.sourceSerif => 'SourceSerif4',
  ReadingFont.robotoSerif => 'RobotoSerif',
  ReadingFont.charisSil => 'CharisSIL',
  ReadingFont.paperMono => 'PaperMono',
};

/// Отображаемое имя в выборе шрифта.
String readingFontLabel(ReadingFont f) => switch (f) {
  ReadingFont.literata => 'Literata',
  ReadingFont.gentium => 'Gentium',
  ReadingFont.system => '', // локализуется в месте использования
  ReadingFont.ptSerif => 'PT Serif',
  ReadingFont.lora => 'Lora',
  ReadingFont.alegreya => 'Alegreya',
  ReadingFont.sourceSerif => 'Source Serif 4',
  ReadingFont.robotoSerif => 'Roboto Serif',
  ReadingFont.charisSil => 'Charis SIL',
  ReadingFont.paperMono => 'Paper Mono',
};

/// Цвета выделения стихов (kind='hl' в UserData): имя хранится
/// в поле `text` записи — 'yellow' у всех старых выделений.
const Map<String, Color> kHighlightColors = {
  'yellow': Color(0xFFFFC34D),
  'green': Color(0xFF66B96B),
  'blue': Color(0xFF5C9BD6),
  'pink': Color(0xFFE08BB0),
  'purple': Color(0xFF9B7FD4),
  'orange': Color(0xFFE8963C),
};

/// Цвет выделения по имени (неизвестное → жёлтый).
Color highlightColor(String name) =>
    kHighlightColors[name] ?? kHighlightColors['yellow']!;

class Settings extends ChangeNotifier {
  AppTheme theme = AppTheme.light;

  /// Авто-ночной режим по времени (roadmap): [theme] остаётся
  /// дневной темой пользователя; ночью действует [nightTheme].
  bool autoNight = false;

  /// Границы ночи в минутах суток (по умолчанию 22:00–07:00);
  /// интервал через полночь поддержан.
  int nightStart = 22 * 60;
  int nightEnd = 7 * 60;

  /// Тема, подставляемая ночью (тёмная или AMOLED).
  AppTheme nightTheme = AppTheme.dark;

  /// Оттенок бумаги светлой темы (DECISIONS 18.10.2026): 0 —
  /// «Классическая», 1 — «Светлая», 2 — «Сепия» (индекс в таблице
  /// kPaperTones, theme.dart); тёмными темами игнорируется.
  int paperTone = 0;

  /// Native unpacked-module disk cache, in MiB (UI: MB).
  int moduleCacheMb = 400;
  static const minModuleCacheMb = 100;
  static const maxModuleCacheMb = 2000;

  Future<void> setModuleCacheMb(int mb) async {
    update(() => moduleCacheMb = mb.clamp(minModuleCacheMb, maxModuleCacheMb));
    await bridgeSetModuleCacheBudget(moduleCacheMb);
  }

  /// Действующая тема с учётом автоночного режима — то, что
  /// показывает MaterialApp; выбор пользователя хранит [theme].
  AppTheme get effectiveTheme {
    if (!autoNight) return theme;
    final now = DateTime.now();
    final m = now.hour * 60 + now.minute;
    final night = nightStart <= nightEnd
        ? (m >= nightStart && m < nightEnd)
        : (m >= nightStart || m < nightEnd);
    return night ? nightTheme : theme;
  }

  AppTheme? _lastEffective;
  Timer? _nightTimer;

  /// Периодический пересчёт автоночи: тема меняется сама на
  /// границе интервала. Таймер живёт только пока режим включён —
  /// вызывается после загрузки и каждого [update].
  void _syncNightTimer() {
    if (autoNight && _nightTimer == null) {
      _lastEffective = effectiveTheme;
      _nightTimer = Timer.periodic(const Duration(minutes: 1), (_) {
        final e = effectiveTheme;
        if (e != _lastEffective) {
          _lastEffective = e;
          notifyListeners();
        }
      });
    } else if (!autoNight && _nightTimer != null) {
      _nightTimer!.cancel();
      _nightTimer = null;
    }
  }

  /// Точка входа при старте приложения (после [load]).
  void startAutoNight() => _syncNightTimer();

  /// Масштаб шрифта: 0.8 – 1.6, шаг настройки.
  double fontScale = 1.0;

  /// Ступени насыщенности текста главы (wght): 0–3 → 400/500/600/700.
  static const kFontWeightSteps = [400, 500, 600, 700];

  /// Ступень насыщенности текста (0 — обычный).
  int fontWeightStep = 0;

  /// FontWeight текущей ступени насыщенности.
  FontWeight get readingWeight =>
      FontWeight.values[kFontWeightSteps[fontWeightStep] ~/ 100 - 1];

  /// Отдельный масштаб текста сносок (карточка «Сноска»).
  double footScale = 1.0;

  /// Отдельный масштаб текста параллельных мест (карточка «°»).
  double xrefScale = 1.0;

  LayoutMode layoutMode = LayoutMode.paragraphs;
  ColumnWidth columnWidth = ColumnWidth.full;

  /// Режим «Чтение» / «Изучение» (ADR 0015).
  ReaderMode readerMode = ReaderMode.reading;

  /// Режим подстрочника: контекстный или словарный (ADR 0025, Фаза 4).
  InterlinearMode interlinearMode = InterlinearMode.contextual;

  /// Вид результатов поиска — сейчас перезаписывается экраном
  /// поиска при переключении сегмента; UI-опции в Настройках нет.
  SearchResultsView searchResultsView = SearchResultsView.list;

  /// Слои учебных меток (лист «Слои», ADR 0014/0015): видны в режиме
  /// «Изучение»; выключенные скрывают маркеры даже там.
  bool layerFootnotes = true;
  bool layerXrefs = true;
  bool layerStrongs = true;

  /// Шрифт текста главы.
  ReadingFont readingFont = ReadingFont.literata;

  /// Полные имена книг на плитках сетки «Библия» (ADR 0015, ≥ 11 sp).
  bool bookFullNames = false;

  /// Показывать выбор стиха после выбора главы (тумблер из ТЗ).
  bool versePickerEnabled = false;

  /// Активный план чтения (id из assets/data/plans.json; '' — нет).
  String activePlan = '';

  /// Дата начала активного плана (ISO yyyy-mm-dd).
  String planStart = '';

  /// Перевод для текстов параллельных мест/сносок ('' — основной).
  String xrefModule = '';

  /// Общий слой параллельных мест openbible-xrefs (ADR 0023):
  /// подмешивается модулям без собственных `x`-спанов.
  bool externalXrefs = true;

  /// Переводы на экране «стих во всех переводах»
  /// (через запятую; '' — все установленные).
  String compareModules = '';

  /// Переводы строчного сравнения 3+ (через запятую, в порядке
  /// показа; '' — старый одиночный второй перевод, ADR 0020).
  String interleavedModules = '';

  /// Язык интерфейса: 'ru' | 'en'.
  String lang = 'ru';

  /// Раскладка названий книг: 'synodal' | 'modern'.
  String bookNames = 'synodal';

  /// Движок чтения вслух: 'auto' | 'system' | 'neural' (ADR 0017).
  String voiceEngine = 'auto';

  /// Выбор нейроголоса по языку: 'ru:pack-id,en:pack-id'.
  String neuralVoices = '';

  /// Скорость чтения 0.6–1.6 (множитель; у neural — speed VITS,
  /// у system — поверх привычных 0.45).
  double voiceRate = 1.0;

  /// Пословная подсветка читаемого стиха (у neural — оценочная).
  bool voiceWords = false;

  /// Автоударения русского текста нейромоделью (только бэкенд
  /// neural; ADR 0017 «Фронтенд языка»).
  bool voiceAccent = true;

  /// Системный TTS-движок (Android): имя пакета, '' — по умолчанию.
  String systemEngine = '';

  /// Голос системного движка: 'name|locale' (как у flutter_tts
  /// getVoices), '' — голос по умолчанию для языка.
  String systemVoice = '';

  /// Основной перевод — модуль, открываемый по умолчанию.
  String defaultModule = 'russyn';

  /// Рабочее место (B10, этап 2 — DECISIONS 18.10.2026): рабочее
  /// место едет в блобе настроек под ключом 'workspace'. Поле —
  /// прозрачный канал: Settings не понимает содержимое и никогда
  /// его не разбирает; мутаторы пишут готовую строку
  /// (`settings.update(() => settings.workspaceJson = ...)`).
  String? workspaceJson;

  /// id голосового пакета для двухбуквенного языка ('ru','en'); '' — нет.
  String voiceFor(String lang) {
    for (final e in neuralVoices.split(',')) {
      final i = e.indexOf(':');
      if (i > 0 && e.substring(0, i) == lang) return e.substring(i + 1);
    }
    return '';
  }

  /// Записать выбор голоса для языка ('' — снять выбор).
  void setVoiceFor(String lang, String id) {
    final m = <String, String>{};
    for (final e in neuralVoices.split(',')) {
      final i = e.indexOf(':');
      if (i > 0) m[e.substring(0, i)] = e.substring(i + 1);
    }
    if (id.isEmpty) {
      m.remove(lang);
    } else {
      m[lang] = id;
    }
    neuralVoices = m.entries.map((e) => '${e.key}:${e.value}').join(',');
  }

  /// Признак завершённой загрузки: до неё сохранять нельзя —
  /// иначе дефолты затёрли бы сохранённые значения.
  bool _loaded = false;

  /// Очередь сохранения настроек — сериализует параллельные вызовы
  /// `_save()`, чтобы быстрые переключения не плодили дубликаты строки.
  Future<void> _saveQueue = Future.value();

  /// Загрузить настройки из `meta('settings')` в UserData
  /// (с прозрачной миграцией из старой записи `entries`, если была).
  Future<void> load() async {
    try {
      var raw = await bridgeSettingsLoad();
      if (raw == null || raw.isEmpty) {
        final all = await bridgeEntriesList('mark', module: 'settings');
        raw = all
            .where((e) => e.module == 'settings' && e.book == 'SET')
            .firstOrNull
            ?.context;
      }
      if (raw != null && raw.isNotEmpty) {
        final j = jsonDecode(raw) as Map<String, dynamic>;
        theme = AppTheme.values[j['theme'] as int? ?? 0];
        autoNight = j['autoNight'] as bool? ?? false;
        nightStart = j['nightStart'] as int? ?? 22 * 60;
        nightEnd = j['nightEnd'] as int? ?? 7 * 60;
        nightTheme = AppTheme.values[j['nightTheme'] as int? ?? 1];
        paperTone = (j['paperTone'] as num? ?? 0).toInt().clamp(0, 2);
        moduleCacheMb = (j['moduleCacheMb'] as num? ?? 400).toInt().clamp(
          minModuleCacheMb,
          maxModuleCacheMb,
        );
        fontScale = (j['fontScale'] as num? ?? 1.0).toDouble();
        fontWeightStep = (j['fontWeightStep'] as num? ?? 0).toInt().clamp(
          0,
          kFontWeightSteps.length - 1,
        );
        footScale = (j['footScale'] as num? ?? 1.0).toDouble();
        xrefScale = (j['xrefScale'] as num? ?? 1.0).toDouble();
        layoutMode = LayoutMode.values[j['layoutMode'] as int? ?? 0];
        columnWidth = ColumnWidth.values[j['columnWidth'] as int? ?? 1];
        readerMode = ReaderMode.values[j['readerMode'] as int? ?? 0];
        interlinearMode =
            InterlinearMode.values[(j['interlinearMode'] as int? ?? 0).clamp(
              0,
              InterlinearMode.values.length - 1,
            )];
        searchResultsView =
            SearchResultsView.values[j['searchResultsView'] as int? ?? 0];
        layerFootnotes = j['layerFootnotes'] as bool? ?? true;
        layerXrefs = j['layerXrefs'] as bool? ?? true;
        layerStrongs = j['layerStrongs'] as bool? ?? true;
        readingFont = ReadingFont.values[j['readingFont'] as int? ?? 0];
        if (kRemovedReadingFonts.contains(readingFont)) {
          readingFont = ReadingFont.literata;
        }
        unawaited(
          ensureReadingFontLoaded(readingFont)
              .then((ok) => ok ? notifyListeners() : null),
        );
        bookFullNames = j['bookFullNames'] as bool? ?? false;
        versePickerEnabled = j['versePickerEnabled'] as bool? ?? false;
        activePlan = j['activePlan'] as String? ?? '';
        planStart = j['planStart'] as String? ?? '';
        xrefModule = j['xrefModule'] as String? ?? '';
        externalXrefs = j['externalXrefs'] as bool? ?? true;
        compareModules = j['compareModules'] as String? ?? '';
        interleavedModules = j['interleavedModules'] as String? ?? '';
        lang = j['lang'] as String? ?? 'ru';
        bookNames = j['bookNames'] as String? ?? 'synodal';
        voiceEngine = j['voiceEngine'] as String? ?? 'auto';
        neuralVoices = j['neuralVoices'] as String? ?? '';
        voiceRate = (j['voiceRate'] as num? ?? 1.0).toDouble();
        voiceWords = j['voiceWords'] as bool? ?? false;
        voiceAccent = j['voiceAccent'] as bool? ?? true;
        systemEngine = j['systemEngine'] as String? ?? '';
        systemVoice = j['systemVoice'] as String? ?? '';
        defaultModule = j['defaultModule'] as String? ?? 'russyn';
        workspaceJson = j['workspace'] as String?;
      }
    } catch (e, st) {
      // Битый JSON/ошибка моста — работаем на значениях по умолчанию,
      // но провал фиксируем в журнале (BUGS 18.10.2026).
      errorLog.logError('settings.load', e, st);
    }
    _loaded = true;
    await bridgeSetModuleCacheBudget(moduleCacheMb);
    _syncNightTimer();
    notifyListeners();
  }

  /// Записать текущее состояние одной записью UserData.
  Future<void> _save() async {
    final j = jsonEncode({
      'theme': theme.index,
      'autoNight': autoNight,
      'nightStart': nightStart,
      'nightEnd': nightEnd,
      'nightTheme': nightTheme.index,
      'paperTone': paperTone,
      'moduleCacheMb': moduleCacheMb,
      'fontScale': fontScale,
      'fontWeightStep': fontWeightStep,
      'footScale': footScale,
      'xrefScale': xrefScale,
      'layoutMode': layoutMode.index,
      'columnWidth': columnWidth.index,
      'readerMode': readerMode.index,
      'interlinearMode': interlinearMode.index,
      'searchResultsView': searchResultsView.index,
      'layerFootnotes': layerFootnotes,
      'layerXrefs': layerXrefs,
      'layerStrongs': layerStrongs,
      'readingFont': readingFont.index,
      'bookFullNames': bookFullNames,
      'versePickerEnabled': versePickerEnabled,
      'activePlan': activePlan,
      'planStart': planStart,
      'xrefModule': xrefModule,
      'externalXrefs': externalXrefs,
      'compareModules': compareModules,
      'interleavedModules': interleavedModules,
      'lang': lang,
      'bookNames': bookNames,
      'voiceEngine': voiceEngine,
      'neuralVoices': neuralVoices,
      'voiceRate': voiceRate,
      'voiceWords': voiceWords,
      'voiceAccent': voiceAccent,
      'systemEngine': systemEngine,
      'systemVoice': systemVoice,
      'defaultModule': defaultModule,
      'workspace': workspaceJson,
    });
    try {
      await bridgeSettingsSave(j);
    } catch (e, st) {
      // Не сохранилось — следующий запуск вернёт старые значения;
      // провал фиксируем в журнале (BUGS 18.10.2026).
      errorLog.logError('settings.save', e, st);
    }
  }

  void _enqueueSave() {
    _saveQueue = _saveQueue.then((_) => _save());
  }

  void update(void Function() fn) {
    fn();
    _syncNightTimer();
    notifyListeners();
    if (_loaded) _enqueueSave();
  }

  /// Изменение без записи — живой предпросмотр (pinch-zoom шлёт
  /// события каждый кадр; сотни записей в userdata.db за один жест
  /// не нужны). Сохранение по концу жеста — через [save].
  void preview(void Function() fn) {
    fn();
    notifyListeners();
  }

  /// Записать текущие настройки (как в конце [update]).
  void save() {
    if (_loaded) _enqueueSave();
  }

  /// Модули для экрана «стих во всех переводах»: явный список или,
  /// если не задан, все установленные.
  List<String> get compareList => compareModules.isEmpty
      ? installedModules.keys.toList()
      : compareModules.split(',').where(installedModules.containsKey).toList();

  /// Модуль для текстов в карточках параллельных мест.
  String get xrefModuleOrMain =>
      xrefModule.isEmpty ? mainModuleId() : xrefModule;

  /// Модули строчного сравнения в порядке показа (только
  /// установленные; '' — пустой список, решение у читалки).
  List<String> get interleavedList => interleavedModules
      .split(',')
      .where(installedModules.containsKey)
      .toList();
}

/// Единственный экземпляр настроек.
final Settings settings = Settings();

/// Прогресс чтения: «глава прочитана» и «последняя позиция».
class ReadProgress extends ChangeNotifier {
  /// 'GEN:1' — прочитанные главы.
  final Set<String> read = {};

  /// 'GEN:1' — где остановился (маркер «продолжить»).
  String? lastPosition;

  /// 'GEN:1' -> последний выбранный стих (для автоскролла при возврате).
  final Map<String, int> lastVerse = {};

  bool isRead(String bookCode, int chapter) =>
      read.contains('$bookCode:$chapter');

  int readCount(String bookCode) =>
      read.where((k) => k.startsWith('$bookCode:')).length;

  /// Загрузить сохранённый прогресс (один раз при старте приложения).
  Future<void> load() async {
    final raw = await bridgeProgressLoad();
    if (raw == null) return;
    final j = jsonDecode(raw) as Map<String, dynamic>;
    read
      ..clear()
      ..addAll((j['read'] as List? ?? []).cast<String>());
    lastPosition = j['last_position'] as String?;
    lastVerse
      ..clear()
      ..addAll(
        (j['last_verse'] as Map<String, dynamic>? ?? {}).map(
          (k, v) => MapEntry(k, (v as num).toInt()),
        ),
      );
    notifyListeners();
  }

  void markRead(String bookCode, int chapter) {
    read.add('$bookCode:$chapter');
    // Сохранение — в фоне: UI не ждёт запись в SQLite.
    bridgeProgressMarkRead(bookCode, chapter);
    notifyListeners();
  }

  void setPosition(String bookCode, int chapter) {
    lastPosition = '$bookCode:$chapter';
    bridgeProgressSetPosition(
      bookCode,
      chapter,
      lastVerse['$bookCode:$chapter'] ?? 0,
    );
    notifyListeners();
  }

  void setVerse(String bookCode, int chapter, int verse) {
    lastVerse['$bookCode:$chapter'] = verse;
    bridgeProgressSetVerse(bookCode, chapter, verse);
    notifyListeners();
  }

  void reset() {
    read.clear();
    lastPosition = null;
    lastVerse.clear();
    bridgeProgressReset();
    notifyListeners();
  }
}

final ReadProgress progress = ReadProgress();

/// Хранимый формат заметки: «заголовок\x1Fтекст»; без \x1F — всё тело
/// (совместимо со старыми записями без заголовка).
(String title, String body) splitNote(String s) {
  final i = s.indexOf('\x1F');
  if (i < 0) return ('', s);
  return (s.substring(0, i), s.substring(i + 1));
}

/// Собрать текст записи из заголовка и тела.
String joinNote(String title, String body) =>
    title.isEmpty ? body : '$title\x1F$body';

/// Свободная заметка на странице «Записи».
class NoteItem {
  final String id;
  String text;

  /// Заголовок заметки (может быть пустым).
  String title;

  /// Якорь стиха для заметок, созданных из текста ('' — свободная).
  final String module, book;
  final int chapter, verse;
  final DateTime created;

  NoteItem(
    this.id,
    this.text,
    this.created, {
    this.title = '',
    this.module = '',
    this.book = '',
    this.chapter = 0,
    this.verse = 0,
  });

  /// Есть ли привязка к месту Писания.
  bool get anchored => book.isNotEmpty;

  /// «Бт 1:24» — короткая ссылка для подзаголовка.
  String get ref => anchored ? '$book $chapter:$verse' : '';
}

/// Заметки пользователя: свободный текст, записи UserData kind='note'
/// (userdata.db / localStorage на web). К стихам не привязаны —
/// заметки к стиху живут в листе стиха (notes_sheet).
class Notes extends ChangeNotifier {
  final List<NoteItem> items = [];
  bool _loaded = false;

  Future<void> load() async {
    final all = await bridgeEntriesList('note');
    items
      ..clear()
      ..addAll(
        all.map((e) {
          final (t, b) = splitNote(e.text);
          return NoteItem(
            e.id,
            b,
            DateTime.fromMillisecondsSinceEpoch(e.created),
            title: t,
            module: e.module,
            book: e.book,
            chapter: e.chapter,
            verse: e.verse,
          );
        }),
      );
    // Группы по переводу (в.12, этап А): свободные заметки
    // (module '') впереди, затем по id модуля, внутри — по дате.
    items.sort(
      (a, b) => a.module == b.module
          ? b.created.compareTo(a.created)
          : a.module.compareTo(b.module),
    );
    _loaded = true;
    notifyListeners();
  }

  Future<void> add(String title, String text) async {
    final b = text.trim();
    final t = title.trim();
    if (b.isEmpty && t.isEmpty) return;
    if (!_loaded) await load();
    final id = await bridgeEntryAdd(
      kind: 'note',
      module: '',
      book: '',
      chapter: 0,
      verse: 0,
      text: joinNote(t, b),
      context: '',
    );
    // Мост может вернуть null (стаб/офлайн) — тогда локальный id.
    items.insert(
      0,
      NoteItem(
        id ?? 'local-${DateTime.now().microsecondsSinceEpoch}',
        b,
        DateTime.now(),
        title: t,
      ),
    );
    notifyListeners();
  }

  /// Изменить заголовок/текст заметки (заголовок хранится в text
  /// записи — bridgeEntryUpdate обновляет только text).
  Future<void> edit(NoteItem n, String title, String text) async {
    final b = text.trim();
    final t = title.trim();
    n.title = t;
    n.text = b;
    await bridgeEntryUpdate(n.id, joinNote(t, b));
    notifyListeners();
  }

  Future<void> remove(NoteItem n) async {
    items.remove(n);
    await bridgeEntryRemove(n.id);
    notifyListeners();
  }
}

final Notes notes = Notes();

/// Сквозная история навигации — записи kind='hist' в UserData
/// (userdata.db / localStorage на web).
/// 'hist' — глава/стих, 'hist:dict' — словарь Стронга,
/// 'hist:search' — поисковый запрос. Без ограничения по времени.
class ReadingHistory extends ChangeNotifier {
  /// Отсортировано по убыванию `updated` — свежие сверху.
  final List<UserEntry> items = [];
  bool _loaded = false;

  Future<void> load() async {
    final all = await bridgeEntriesList('hist');
    items
      ..clear()
      ..addAll(all.where((e) => e.text.startsWith('hist')));
    items.sort((a, b) => b.updated.compareTo(a.updated));
    _loaded = true;
    notifyListeners();
  }

  /// Удалить старые записи по [same] и вставить свежую наверх.
  Future<void> _push({
    required String module,
    required String book,
    required int chapter,
    required int verse,
    required String text,
    required String context,
    required bool Function(UserEntry) same,
  }) async {
    if (!_loaded) await load();
    for (final e in items.where(same).toList()) {
      await bridgeEntryRemove(e.id);
      items.remove(e);
    }
    final now = DateTime.now().millisecondsSinceEpoch;
    final id = await bridgeEntryAdd(
      kind: 'hist',
      module: module,
      book: book,
      chapter: chapter,
      verse: verse,
      text: text,
      context: context,
    );
    items.insert(
      0,
      UserEntry(
        id: id ?? 'local-$now',
        module: module,
        kind: 'hist',
        book: book,
        chapter: chapter,
        verse: verse,
        text: text,
        context: context,
        created: now,
        updated: now,
      ),
    );
    notifyListeners();
  }

  /// Отметить посещение главы: одна запись на (модуль, книга, глава)
  /// со свежей меткой и последним открытым стихом.
  Future<void> touch(
    String module,
    String book,
    int chapter, {
    int verse = 0,
  }) => _push(
    module: module,
    book: book,
    chapter: chapter,
    verse: verse,
    text: 'hist',
    context: '',
    same: (e) =>
        e.text == 'hist' &&
        e.module == module &&
        e.book == book &&
        e.chapter == chapter,
  );

  /// Отметить обращение к словарю Стронга (номер + слово в context).
  /// book='LEX': якорь UserData требует ровно 3 символа BookCode.
  Future<void> touchDict(String strong, String word) => _push(
    module: 'lexicon',
    book: 'LEX',
    chapter: 0,
    verse: 0,
    text: 'hist:dict',
    context: '$strong|$word',
    same: (e) => e.text == 'hist:dict' && e.context.split('|').first == strong,
  );

  /// Отметить поисковый запрос (сам запрос в context).
  Future<void> touchSearch(String query) {
    final q = query.trim();
    if (q.isEmpty) return Future.value();
    return _push(
      module: 'search',
      book: 'SRH',
      chapter: 0,
      verse: 0,
      text: 'hist:search',
      context: q,
      same: (e) => e.text == 'hist:search' && e.context == q,
    );
  }
}

final ReadingHistory history = ReadingHistory();
