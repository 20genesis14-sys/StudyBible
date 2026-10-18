import '../l10n.dart';

import 'dart:async';
import 'dart:convert';
import 'dart:math' as math;
import 'dart:ui' show FontFeature, ImageFilter;

import 'package:flutter/gestures.dart';
import 'package:flutter/material.dart';
import 'package:flutter/scheduler.dart';
import 'package:flutter/services.dart';

import '../data.dart';
import '../error_log.dart';
import '../lexicon.dart';
import '../models.dart';
import '../frag.dart';
import '../native_bridge.dart' show UserEntry;
import '../native_bridge_stub.dart'
    if (dart.library.io) '../native_bridge_io.dart'
    if (dart.library.js_interop) '../native_bridge_web.dart';
import '../reader/line_cache.dart';
import '../reader/notes_sheet.dart';
import '../reader/page_swipe.dart';
import '../reader/reader_dialogs.dart';
import '../reader/tts_service.dart';
import '../refs.dart';
import '../state.dart';
import '../vrs.dart';
import '../theme.dart';
import '../userdata_bus.dart';
import '../voice/voice_backend.dart' show WordMark;
import '../workspace/contributions.dart';
import '../workspace/reader_workspace.dart';
import '../workspace/workspace_model.dart';
import 'chapter_grid_screen.dart';
import 'history_screen.dart';
import '../routes.dart';
import 'search_screen.dart';
import 'verse_compare_screen.dart';

part '../reader/chapter_renderer.dart';
part '../reader/reader_chrome.dart';
part '../reader/reader_controller.dart';
part '../reader/reader_pane.dart';

/// Экран чтения главы: вёрстка абзацами/построчно, свайпы через границы
/// книг, сноски, слова Иисуса, номера Стронга, сравнение переводов.
class ReadingScreen extends StatefulWidget {
  const ReadingScreen({
    super.key,
    required this.bookCode,
    required this.chapter,
    this.verse,
    this.moduleId,
    this.openedFromGrid = false,
  });
  final String bookCode;
  final int chapter;
  final int? verse;

  /// Открыта из сетки глав: «назад» шапки может просто pop'нуться на
  /// неё (иначе — pushReplacement на ChapterGridScreen, см. шапку).
  final bool openedFromGrid;

  /// Стартовый перевод (наследуется у ссылающегося экрана, иначе russyn).
  final String? moduleId;

  @override
  State<ReadingScreen> createState() => _ReadingScreenState();
}

class _ReadingScreenState extends State<ReadingScreen> {
  /// Текущая раскладка ADR 0014: одна панель чтения.
  /// Дальнейшие шаги рефакторинга передают её в ReaderPane.
  /// Имя не `workspace` — не затеняет глобальный синглтон позиций.
  final WorkspaceConfig layout = WorkspaceConfig.singleReader();

  late String _code = widget.bookCode;
  late int _ch = widget.chapter;

  final Map<String, ModuleDoc> _mods = {};
  late String _moduleId = widget.moduleId ?? mainModuleId();
  bool _compare = false;

  /// Строчное сравнение: под каждым стихом основного перевода —
  /// тот же стих второго перевода (макет будущего подстрочника).
  bool _interleaved = false;
  int? _selectedVerse;

  /// Позиция последнего тапа по тексту — якорь всплывающего
  /// меню стиха (меню открывается рядом с местом нажатия).
  Offset _lastTapPos = Offset.zero;

  final _searchCtrl = TextEditingController();

  /// Фокус поля поиска: autofocus одного TextField при вставке в
  /// уже показанный экран ненадёжен — фокус просим явно после
  /// кадра (см. переключатель «Поиск»).
  final _searchFocus = FocusNode();

  /// Второй перевод в режиме сравнения.
  ///
  /// Хранится только явный выбор пользователя; если его не было,
  /// эффективный [_compareModuleId] берёт первый установленный модуль,
  /// отличный от основного (динамический дефолт: следует и за набором
  /// модулей, и за сменой основного перевода).
  String? _compareModuleIdExplicit;

  /// Эффективный второй перевод или null, когда сравнивать не с чем
  /// (явного выбора нет, а установлен единственный модуль).
  String? get _compareModuleIdOrNull {
    final explicit = _compareModuleIdExplicit;
    if (explicit != null) return explicit;
    for (final id in installedModules.keys) {
      if (id != _moduleId) return id;
    }
    return null;
  }

  /// Эффективный второй перевод — не-null для читателей вне этого
  /// файла (reader_pane, chapter_renderer). При единственном
  /// установленном модуле последним рубежом остаётся прежний
  /// литеральный дефолт: модуль не установлен — колонка сравнения
  /// покажет «не выгружена», как и раньше.
  String get _compareModuleId =>
      _compareModuleIdOrNull ?? (_moduleId == 'engwebp' ? 'russyn' : 'engwebp');

  set _compareModuleId(String v) => _compareModuleIdExplicit = v;

  final ScrollController _compareScroll = ScrollController();

  /// Кэши конверсии версификаций по каждому модулю сравнения:
  /// targetId -> карта «стих основного -> координаты в target»
  /// (вопрос 8). null-значение — одинаковые версификации или ещё
  /// не посчитано (тогда используется тот же номер — короткий путь).
  final Map<String, Map<int, List<CvPoint>>?> _convs = {};

  /// Ключи кэшей конверсии: targetId -> 'книга:глава:основной->target'.
  final Map<String, String> _convKeys = {};

  /// Защита от обратного вызова при синхронной прокрутке колонок.
  bool _syncingScroll = false;

  /// verse -> ключ блока, где стих начинается (для прокрутки).
  final Map<int, GlobalKey> _blockKeys = {};

  /// В ленте «книга» номера стихов повторяются между главами,
  /// поэтому ключ — «глава:стих».
  final Map<String, GlobalKey> _bookVerseKeys = {};
  final ScrollController _scroll = ScrollController();

  /// Ленивая глава: стих → индекс его строки в списке элементов
  /// (без учёта заголовка; +1 на месте использования). Заполняется
  /// в построителях главы; пусто в абзацном режиме — там оценка
  /// идёт по карте стих→блок.
  final Map<int, int> _verseItemIndex = {};

  /// Число элементов ленивой ленты главы (заголовок + строки).
  int _itemsTotal = 0;

  /// Записи к стихам текущей главы: verse -> запись.
  /// Выделений у стиха может быть несколько (куски разных цветов,
  /// схема 4) — поэтому список.
  final Map<int, List<UserEntry>> _highlights = {};
  final Map<int, UserEntry> _verseNotes = {};

  /// Разрешённые диапазоны частичных выделений: verse -> срезы
  /// (запись + UTF-16 смещения в плоском тексте стиха без тримма).
  /// Считаются при загрузке записей через fragRanges моста.
  final Map<int, List<({UserEntry rec, int s, int e})>> _hlFrags = {};

  /// Заметки к выделенным фразам (note + frag, схема 4):
  /// verse -> записи. Связь с выделением — по совпадению frag.
  final Map<int, List<UserEntry>> _fragNotes = {};

  /// Стих под pointer-down в начале выделения — основная привязка
  /// для внутристишовых кусков без маркеров « N » (Listener на
  /// SelectionArea, `_verseAtPoint` по ключам _blockKeys).
  int? _selAnchorVerse;

  /// Закладки и теги стихов главы: verse -> запись.
  final Map<int, UserEntry> _verseMarks = {};
  final Map<int, UserEntry> _tagEntries = {};

  // TTS: чтение главы вслух с подсветкой читаемого стиха.
  late final ReaderTtsService _ttsService;

  /// Отложенное возобновление чтения вслух после перехода
  /// (книга, глава, стих). Ставится в [_applyLocation], когда чтение
  /// шло; потребляется в [_load]/[_ensureChapter], когда глава
  /// догрузилась. null — возобновления нет.
  ({String book, int chapter, int verse})? _ttsResumeChapter;

  bool get _ttsPlaying => _ttsService.playing;
  bool get _ttsPaused => _ttsService.paused;
  int? get _ttsVerse => _ttsService.verse;

  /// Очередь чтения: стих -> текст, и текущая позиция в ней.
  List<MapEntry<int, String>> get _ttsList => _ttsService.list;
  int get _ttsIndex => _ttsService.index;

  /// Позиция ползунка плеера во время перетаскивания (null — не тащат).
  /// Нотифаер: на каждый шаг драга перестраивается только мини-плеер,
  /// не весь экран (ADR 0030).
  final ValueNotifier<int?> _ttsDragN = ValueNotifier(null);

  /// «Жидкое стекло» панелей: минимальный блюр (текст сквозь панель
  /// читается), лёгкая заливка и светлый блик по краю, обращённому
  /// к контенту, — как у Apple liquid glass.
  static const double _glassBlur = 2;
  static const double _glassAlpha = 0.3;
  static Color _glassRim(Palette p) => Colors.white.withValues(
    alpha: p.card.computeLuminance() > 0.5 ? 0.5 : 0.12,
  );

  /// Текст последнего выделения в SelectionArea — для меню действий
  /// со стихами (копируется текстом с номерами стихов).
  String? _selectedText;

  final _tapRecognizers = <GestureRecognizer>{};
  Map<String, LexiconEntry>? _lex;

  /// Кэш построенных строк главы (ADR 0030): строки стихов (`L:`),
  /// блоки абзацев (`B:`), строки сравнения (`I:`), вторые строки
  /// (`S:`) и подстрочник (`P:`). Инвалидируется сменой сигнатуры
  /// `_lineSig` (глава, модули, настройки отображения, палитра,
  /// словарь, конверсии) и перечиткой записей пользователя.
  final ChapterLineCache _chapterCache = ChapterLineCache();
  String _lineSig = '';

  /// Партия распознавателей текущей строки: открытая партия собирает
  /// их для записи кэша, закрытая уходит во временную ротацию
  /// (ADR 0030).
  final _lineRecs = <GestureRecognizer>[];
  bool _recsOpen = false;

  /// Распознаватели тапов прошлого кадра: динамические строки и
  /// заголовки пересоздаются при каждом build, старые recognizer'ы
  /// надо dispose'ить после кадра (на длинных главах в «Изучении»
  /// иначе копятся сотни).
  final _tapRecognizersOld = <GestureRecognizer>{};
  bool _tapGcQueued = false;

  // ---------- хром на нотифаерах (ADR 0030) ----------

  /// Видимость верхней/нижней панелей и плавающих кнопок.
  final ValueNotifier<bool> _barVisN = ValueNotifier(true);

  /// Плавающее поле поиска (мобильная раскладка).
  final ValueNotifier<bool> _searchOpenN = ValueNotifier(false);

  /// Боковая панель сносок (десктоп).
  final ValueNotifier<bool> _notesOpenN = ValueNotifier(false);

  /// Текущее слово чтения вслух: тик слова перестраивает только
  /// активную строку, слушающую этот нотифаер (ADR 0030).
  final ValueNotifier<WordMark?> _ttsWordN = ValueNotifier(null);

  /// Контроллер скролла десктопной панели сносок — поле состояния:
  /// создание в build() сбрасывало позицию и текло (BUGS 18.10.2026).
  final ScrollController _notesCtrl = ScrollController();

  /// Список модулей строчного сравнения из снимка позиции стека
  /// (ADR 0019): перекрывает настройку на время позиции и не пишет её
  /// (раньше навигация переписывала глобальную настройку).
  String? _interleavedOverride;

  /// Доступ к хрому через нотифаеры (ADR 0030): запись вне build
  /// меняет только слушающий хром, текст не трогает.
  bool get _barVisible => _barVisN.value;
  set _barVisible(bool v) => _barVisN.value = v;
  bool get _searchOpen => _searchOpenN.value;
  bool get _notesOpen => _notesOpenN.value;
  set _notesOpen(bool v) => _notesOpenN.value = v;

  ModuleDoc? get _module => _mods[_moduleId];

  /// Перестроение из reader/*-частей без прямого доступа к protected setState.
  void _rebuild(VoidCallback fn) => setState(fn);

  /// Снимок состояния панели для записи стека (ADR 0019):
  /// «назад» восстанавливает строчное сравнение и его перевод.
  Map<String, Object?> _paneSnapshot() => {
    'interleaved': _interleaved,
    'cmp': _compareModuleId,
    'cmps': _interleavedOverride ?? settings.interleavedModules,
  };

  /// Модули строчного сравнения по порядку показа (основной
  /// исключён); пустой список настроек — старый одиночный второй
  /// перевод. Снимок позиции перекрывает настройку (ADR 0030).
  /// Слой compare как вклад (ADR 0020): `modules: [...]`.
  List<String> get _compareIds {
    final raw = _interleavedOverride ?? settings.interleavedModules;
    final ids = raw
        .split(',')
        .where(installedModules.containsKey)
        .where((id) => id != _moduleId)
        .toList();
    if (ids.isEmpty) {
      final c = _compareModuleIdOrNull;
      if (c != null && c != _moduleId) ids.add(c);
    }
    return ids;
  }

  /// Применить позицию рабочего места к экрану — единый переход для
  /// свайпов, ссылок и шагов «назад/вперёд»: перевод, глава, снимок
  /// панели, прокрутка до стиха, журнал. Новых экранов не создаёт.
  void _applyLocation(Location loc, [String? banner]) {
    // Внешний экран как позиция рабочего места: читалка остаётся
    // под ним, _overlayScreen() в build показывает нужный экран.
    if (loc.kind == 'screen') {
      // Чтение вслух не глушим: слушать главу, пока открыты
      // Поиск/История, — ожидаемый сценарий.
      _rebuild(() {});
      return;
    }
    // Переход на стих не убивает чтение вслух: глушим текущую
    // очередь, но если оно шло — запоминаем стих возобновления;
    // как только новая глава догрузится (_load/_ensureChapter),
    // очередь перезапустится с этого места.
    final wasPlaying = _ttsPlaying;
    _stopTts();
    if (wasPlaying) {
      final target = loc.verse > 0
          ? loc.verse
          : (progress.lastVerse['${loc.book}:${loc.chapter}'] ?? 1);
      _ttsResumeChapter = (book: loc.book, chapter: loc.chapter, verse: target);
    }
    final cmp = loc.pane['cmp'] as String?;
    _rebuild(() {
      _moduleId = loc.moduleId;
      _code = loc.book;
      _ch = loc.chapter;
      _selectedVerse = null;
      _notesOpen = false;
      _interleaved = loc.pane['interleaved'] as bool? ?? _interleaved;
      if (cmp != null && cmp != _moduleId) _compareModuleId = cmp;
      final cmps = loc.pane['cmps'] as String?;
      // Список сравнения — состояние панели позиции, не настройка:
      // навигация не должна переписывать глобальную (ADR 0030).
      if (cmps != null) _interleavedOverride = cmps;
      _blockKeys.clear();
      _bookVerseKeys.clear();
    });
    if (_scroll.hasClients) _scroll.jumpTo(0);
    if (_compareScroll.hasClients) _compareScroll.jumpTo(0);
    _load(_moduleId);
    _loadVerseEntries();
    progress.markRead(loc.book, loc.chapter);
    progress.setPosition(loc.book, loc.chapter);
    history.touch(loc.moduleId, loc.book, loc.chapter, verse: loc.verse);
    // Главы соседних экранов .sb подгружаем по месту.
    for (final m in _mods.values) {
      _ensureChapter(m, loc.book, loc.chapter);
    }
    // Восстановление — до стиха, не до пикселя (ADR 0019).
    final target = loc.verse > 0
        ? loc.verse
        : progress.lastVerse['${loc.book}:${loc.chapter}'];
    _scrollToVerse(target);
    if (banner != null) {
      ScaffoldMessenger.of(context).showSnackBar(
        SnackBar(
          content: Text(banner),
          duration: const Duration(seconds: 2),
          behavior: SnackBarBehavior.floating,
        ),
      );
    }
  }

  /// Отложенная перечитка главы по шине записей пользователя: не
  /// более одной на кадр, сколько бы мутаций ни пришло (B8).
  bool _userDataReloadQueued = false;

  /// Извещение шины записей пользователя (B8): перечитать открытую
  /// главу, когда область мутации совпадает с ней — или область не
  /// указана. События коалицируются: на кадр не больше одной
  /// перечитки. Начальные загрузки (initState, _applyLocation) и
  /// смены контекста (перевод, глава) шину не проходят.
  void _onUserDataChanged() {
    final scope = userDataBus.lastScope;
    if (scope != null &&
        (scope.module != _moduleId ||
            scope.book != _code ||
            scope.chapter != _ch)) {
      return;
    }
    if (_userDataReloadQueued) return;
    _userDataReloadQueued = true;
    WidgetsBinding.instance.addPostFrameCallback((_) {
      _userDataReloadQueued = false;
      if (!mounted) return;
      _loadVerseEntries();
    });
  }

  @override
  void initState() {
    super.initState();
    // Шина записей пользователя (B8): мутации извещают — экран
    // перечитывает главу сам, без ручных перечиток у мест мутаций.
    userDataBus.addListener(_onUserDataChanged);
    _ttsService = ReaderTtsService(
      isActive: () => mounted,
      onChanged: () {
        if (mounted) setState(() {});
      },
      // Тик слова обновляет только активную строку через нотифаер
      // (ADR 0030); тик стиха остаётся на экране — с кэшем строк он
      // дёшев (перестраиваются одна-две строки).
      onWordChanged: () => _ttsWordN.value = _ttsService.word,
      onVerse: _scrollToVerse,
      onError: (message) {
        if (!mounted) return;
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(message)));
      },
      titleOf: () => '${_titleOf(_code)} $_ch',
    );
    // Грузим только нужные модули: текущий + перевод сравнения.
    // Загрузка всех модулей сразу (а с большими .sb
    // это сотни МБ JSON) давала пик памяти при каждом
    // переходе на экран чтения — Android убивал процесс
    // (симптом: белый экран и вылет на рабочий стол).
    _load(_moduleId);
    if (_compareModuleId != _moduleId) _load(_compareModuleId);
    _loadVerseEntries();
    history.touch(_moduleId, _code, _ch, verse: widget.verse ?? 0);
    // Входная позиция рабочего места (ADR 0019): стек единый,
    // внутренние переходы не создают новых экранов.
    workspace.go(
      Location.verse(
        moduleId: _moduleId,
        book: _code,
        chapter: _ch,
        verse: widget.verse ?? 0,
        pane: _paneSnapshot(),
      ),
    );
    // Синхронная прокрутка: основная колонка ведёт колонку сравнения и обратно.
    _scroll.addListener(() => _syncScroll(_scroll, _compareScroll));
    _compareScroll.addListener(() => _syncScroll(_compareScroll, _scroll));
    WidgetsBinding.instance.addPostFrameCallback((_) {
      progress.markRead(_code, _ch);
      progress.setPosition(_code, _ch);
      // Явно заданный стих или последний открытый — к нему и прокручиваем.
      _scrollToVerse(widget.verse ?? progress.lastVerse['$_code:$_ch']);
    });
  }

  @override
  void dispose() {
    userDataBus.removeListener(_onUserDataChanged);
    for (final r in _tapRecognizers) {
      r.dispose();
    }
    _tapRecognizers.clear();
    for (final r in _tapRecognizersOld) {
      r.dispose();
    }
    _tapRecognizersOld.clear();
    for (final r in _lineRecs) {
      r.dispose();
    }
    _lineRecs.clear();
    _chapterCache.dispose();
    _barVisN.dispose();
    _searchOpenN.dispose();
    _notesOpenN.dispose();
    _ttsWordN.dispose();
    _ttsDragN.dispose();
    _notesCtrl.dispose();
    _ttsService.dispose();
    _searchCtrl.dispose();
    _searchFocus.dispose();
    _scroll.dispose();
    _compareScroll.dispose();
    super.dispose();
  }

  /// Поиск стиха в ленте книги уже идёт (ленивый ListView).
  bool _seeking = false;

  /// Pinch-zoom основного текста (fontScale): отслеживаемые пальцы,
  /// дистанция и масштаб на старте щипка; _pinching — жест двумя
  /// пальцами реально начался (сохранять настройку по концу).
  final Map<int, Offset> _pinchPtrs = {};
  double _pinchDist0 = 0;
  double _pinchFont = 1.0;
  bool _pinching = false;

  /// Входящая страница листания: целевая глава без прокрутки и без
  /// якорей (peek — превью, ключи нужны только живой странице).
  Widget _peekPage(Palette p, bool wide, String code, int chapter) {
    final doc = _module?.chapter(code, chapter);
    final maxW = settings.columnWidth == ColumnWidth.reading && wide
        ? 720.0
        : double.infinity;
    Widget inner;
    if (doc == null) {
      inner = Padding(
        padding: const EdgeInsets.only(top: 160),
        child: Center(
          child: SizedBox(
            width: 26,
            height: 26,
            child: CircularProgressIndicator(strokeWidth: 2, color: p.muted),
          ),
        ),
      );
    } else {
      final items = <Widget>[
        _chapterHeader(code, chapter, p),
        ...(settings.layoutMode == LayoutMode.book
            ? _bookBlocks(doc, p, chapter, true)
            : _buildChapter(doc, p, true)),
      ];
      // Peek тоже ленивая лента: под свайпом строятся только
      // видимые строки входящей главы, а не все ~20 тыс. объектов.
      inner = ListView.builder(
        physics: const NeverScrollableScrollPhysics(),
        padding: EdgeInsets.fromLTRB(
          wide ? 48 : 20,
          _topClear(),
          wide ? 48 : 20,
          wide ? 20 : _bottomClear(),
        ),
        itemCount: items.length,
        itemBuilder: (_, i) => Align(
          alignment: Alignment.topCenter,
          child: ConstrainedBox(
            constraints: BoxConstraints(maxWidth: maxW),
            child: SizedBox(width: double.infinity, child: items[i]),
          ),
        ),
      );
    }
    return Container(color: p.background, child: inner);
  }

  @override
  Widget build(BuildContext context) {
    final p = context.palette;
    final wide = MediaQuery.of(context).size.width >= 700;
    final group = kBookGroup[_code] ?? BookGroup.torah;
    final color = groupColor(group, appThemeOf(context));
    final ch = _module?.chapter(_code, _ch);
    final notes = ch == null
        ? <({int verse, NoteSpanDoc note})>[]
        : _notesOf(ch);

    return CallbackShortcuts(
      // ← → на клавиатуре листают главы (как свайпы на телефоне).
      bindings: {
        const SingleActivator(LogicalKeyboardKey.arrowRight): () => _go(1),
        const SingleActivator(LogicalKeyboardKey.arrowLeft): () => _go(-1),
      },
      child: Focus(
        autofocus: true,
        // Alt+←/→ — шаги по стеку позиций рабочего места, как
        // в браузере (десктоп; ADR 0019).
        onKeyEvent: (node, event) {
          if (event is! KeyDownEvent ||
              !HardwareKeyboard.instance.isAltPressed) {
            return KeyEventResult.ignored;
          }
          if (event.logicalKey == LogicalKeyboardKey.arrowLeft) {
            _stackBack();
            return KeyEventResult.handled;
          }
          if (event.logicalKey == LogicalKeyboardKey.arrowRight) {
            _stackForward();
            return KeyEventResult.handled;
          }
          return KeyEventResult.ignored;
        },
        // Системный «назад» — сначала шаг по стеку рабочего места;
        // стек пуст — обычный pop (на «Домой»/к открывшему экрану).
        // Открытые листы/меню закрывает само дерево виджетов раньше.
        child: PopScope(
          canPop: _allowRoutePop,
          onPopInvokedWithResult: (didPop, _) {
            if (didPop) return;
            // Порядок закрытия (ADR 0019): шторки/меню закрывает
            // дерево само; поле поиска — следующим; затем стек.
            if (_searchOpenN.value) {
              _searchOpenN.value = false;
              return;
            }
            final loc = workspace.back();
            if (loc != null) {
              _applyLocation(loc);
            } else {
              _popRoute(() => Navigator.of(context).maybePop());
            }
          },
          // Боковые кнопки мыши X1/X2 — шаги по стеку (десктоп).
          child: Listener(
            behavior: HitTestBehavior.translucent,
            onPointerDown: (e) {
              if (e.buttons == kBackMouseButton) {
                _stackBack();
              } else if (e.buttons == kForwardMouseButton) {
                _stackForward();
              }
            },
            child:
                _overlayScreen() ??
                Scaffold(
                  // Боковая панель сносок — снаружи Stack: верхний бар
                  // перекрывает только колонку текста, заголовок панели
                  // виден всегда (десктоп/веб).
                  body: Row(
                    children: [
                      Expanded(
                        child: Stack(
                          children: [
                            NotificationListener<ScrollNotification>(
                              // Прокрутка текста прячет панель управления —
                              // только нотифаер хрома, текст главы не
                              // перестраивается (ADR 0030).
                              onNotification: (n) {
                                if (n is ScrollUpdateNotification &&
                                    _barVisN.value) {
                                  _barVisN.value = false;
                                }
                                return false;
                              },
                              child: ReaderPageSwipe<(String, int, String?)>(
                                targetFor: _goTarget,
                                prepareTarget: (t) {
                                  final m = _module;
                                  if (m != null) _ensureChapter(m, t.$1, t.$2);
                                },
                                peekBuilder: (t) =>
                                    _peekPage(p, wide, t.$1, t.$2),
                                canStart: () =>
                                    _selectedText == null ||
                                    _selectedText!.isEmpty,
                                onTap: () {
                                  if (!_barVisible) {
                                    setState(() => _barVisible = true);
                                  }
                                },
                                onCommit: _go,
                                child: Row(
                                  children: [
                                    Expanded(
                                      child: Directionality(
                                        textDirection: _isRtl
                                            ? TextDirection.rtl
                                            : TextDirection.ltr,
                                        child: _readingBody(ch, p, wide),
                                      ),
                                    ),
                                    if (_compare && wide && !_interleaved)
                                      _compareBody(p),
                                  ],
                                ),
                              ),
                            ),
                            // Верхняя панель: назад + «Книга Гл.» + поле поиска.
                            // На десктопе она же несёт все кнопки управления; на
                            // телефоне кнопки живут в нижней панели.
                            // Хром слушает свои нотифаеры (ADR 0030):
                            // скрытие бара не пересобирает текст главы.
                            Positioned(
                              left: 0,
                              right: 0,
                              top: 0,
                              child: ListenableBuilder(
                                listenable: _barVisN,
                                builder: (_, _) => AnimatedSlide(
                                  offset: _barVisN.value
                                      ? Offset.zero
                                      : const Offset(0, -1),
                                  duration: const Duration(milliseconds: 250),
                                  curve: Curves.easeOut,
                                  child: AnimatedOpacity(
                                    opacity: _barVisN.value ? 1.0 : 0.0,
                                    duration: const Duration(milliseconds: 250),
                                    child: _topBar(p, color, wide: wide),
                                  ),
                                ),
                              ),
                            ),
                            // Нижняя панель кнопок — только на узком экране.
                            if (!wide)
                              Positioned(
                                left: 0,
                                right: 0,
                                bottom: 0,
                                child: ListenableBuilder(
                                  listenable: _barVisN,
                                  builder: (_, _) => AnimatedSlide(
                                    offset: _barVisN.value
                                        ? Offset.zero
                                        : const Offset(0, 1),
                                    duration: const Duration(milliseconds: 250),
                                    curve: Curves.easeOut,
                                    child: AnimatedOpacity(
                                      opacity: _barVisN.value ? 1.0 : 0.0,
                                      duration: const Duration(
                                        milliseconds: 250,
                                      ),
                                      child: _controlBar(p, color, wide: wide),
                                    ),
                                  ),
                                ),
                              ),
                            // Плавающее поле поиска — над нижней панелью, не
                            // закрывает текст (мобильная раскладка).
                            if (!wide)
                              Positioned(
                                left: 12,
                                right: 12,
                                bottom:
                                    MediaQuery.of(context).padding.bottom +
                                    66 +
                                    (_ttsPlaying ? 64 : 0),
                                child: ListenableBuilder(
                                  listenable: _searchOpenN,
                                  builder: (_, _) => _searchOpenN.value
                                      ? _searchField(p)
                                      : const SizedBox.shrink(),
                                ),
                              ),
                            // «Очки» — плавающий переключатель
                            // Чтение ↔ Изучение (ADR 0015): справа
                            // внизу над нижней панелью; живёт и
                            // прячется вместе с остальным хромом.
                            Positioned(
                              right: 16,
                              bottom:
                                  MediaQuery.of(context).padding.bottom +
                                  (wide ? 16 : 76),
                              child: ListenableBuilder(
                                listenable: _barVisN,
                                builder: (_, _) => _searchOpenN.value
                                    ? const SizedBox.shrink()
                                    : AnimatedSlide(
                                        offset: _barVisN.value
                                            ? Offset.zero
                                            : const Offset(0, 0.4),
                                        duration: const Duration(
                                          milliseconds: 250,
                                        ),
                                        curve: Curves.easeOut,
                                        child: AnimatedOpacity(
                                          opacity: _barVisN.value ? 1.0 : 0.0,
                                          duration: const Duration(
                                            milliseconds: 250,
                                          ),
                                          child: _glassesFab(p),
                                        ),
                                      ),
                              ),
                            ),
                            // «Оглавление» — плавающая кнопка выбора
                            // книги/главы слева внизу, пара к «очкам»;
                            // тот же ритм появления/скрытия.
                            Positioned(
                              left: 16,
                              bottom:
                                  MediaQuery.of(context).padding.bottom +
                                  (wide ? 16 : 76),
                              child: ListenableBuilder(
                                listenable: _barVisN,
                                builder: (_, _) => _searchOpenN.value
                                    ? const SizedBox.shrink()
                                    : AnimatedSlide(
                                        offset: _barVisN.value
                                            ? Offset.zero
                                            : const Offset(0, 0.4),
                                        duration: const Duration(
                                          milliseconds: 250,
                                        ),
                                        curve: Curves.easeOut,
                                        child: AnimatedOpacity(
                                          opacity: _barVisN.value ? 1.0 : 0.0,
                                          duration: const Duration(
                                            milliseconds: 250,
                                          ),
                                          child: _bookFab(p),
                                        ),
                                      ),
                              ),
                            ),
                            // Мини-плеер чтения вслух: пауза/перемотка по стихам,
                            // плавает над нижней панелью и остаётся, когда панели
                            // спрятаны прокруткой. Виден и в паузе перехода
                            // (_ttsResumeChapter): смена главы не заставляет его
                            // мигать. Позиция ведётся нотифаером бара (ADR 0030):
                            // скрытие панели уводит плеер вниз сразу, не дожидаясь
                            // тика следующего стиха.
                            if (_ttsPlaying || _ttsResumeChapter != null)
                              ValueListenableBuilder<bool>(
                                valueListenable: _barVisN,
                                builder: (_, visible, _) => AnimatedPositioned(
                                  duration: const Duration(milliseconds: 200),
                                  curve: Curves.easeOut,
                                  left: 12,
                                  right: 12,
                                  bottom: (visible && !wide)
                                      ? MediaQuery.of(context).padding.bottom +
                                            64
                                      : MediaQuery.of(context).padding.bottom +
                                            12,
                                  child: _ttsPlayer(p),
                                ),
                              ),
                          ],
                        ),
                      ),
                      if (wide)
                        ListenableBuilder(
                          listenable: _notesOpenN,
                          builder: (_, _) => _notesOpenN.value
                              ? Container(
                                  width: 360,
                                  decoration: BoxDecoration(
                                    color: p.card,
                                    border: Border(
                                      left: BorderSide(color: p.edge),
                                    ),
                                  ),
                                  child: Column(
                                    children: [
                                      Row(
                                        children: [
                                          const SizedBox(width: 16),
                                          Expanded(
                                            child: Text(
                                              tr(
                                                'Сноски и параллельные',
                                                'Footnotes and cross-refs',
                                              ),
                                              style: TextStyle(
                                                fontWeight: FontWeight.w600,
                                                color: p.ink,
                                              ),
                                            ),
                                          ),
                                          IconButton(
                                            tooltip: tr('Закрыть', 'Close'),
                                            icon: const Icon(
                                              Icons.close,
                                              size: 18,
                                            ),
                                            onPressed: () =>
                                                _notesOpenN.value = false,
                                          ),
                                        ],
                                      ),
                                      Expanded(
                                        child: NotesSheet(
                                          notes: notes,
                                          selectedVerse: _selectedVerse,
                                          // Контроллер — поле состояния:
                                          // создание здесь сбрасывало
                                          // скролл панели при каждой
                                          // пересборке (BUGS 18.10.2026).
                                          controller: _notesCtrl,
                                          onRef: _goToRef,
                                          variants: ch?.variants ?? const [],
                                          openModule: _moduleId,
                                          fromVrs: _module?.versification ?? '',
                                          onOpenModule: _goToRefModule,
                                          panelLoader: _panelLoader(_ch),
                                          metaLoader: _metaLoader(_ch),
                                        ),
                                      ),
                                    ],
                                  ),
                                )
                              : const SizedBox.shrink(),
                        ),
                    ],
                  ),
                ),
          ),
        ),
      ),
    );
  }

  /// Внешний экран (Поиск/История/«Все переводы») как позиция
  /// рабочего места — не новый маршрут: «назад»/Alt+←/X1 ведут
  /// к прежнему стиху по единому стеку (ADR 0019).
  void _openScreen(String name, [Map<String, Object?> extra = const {}]) {
    workspace.go(
      Location(
        kind: 'screen',
        moduleId: _moduleId,
        book: _code,
        chapter: _ch,
        pane: {'screen': name, ...extra},
      ),
    );
    // Чтение вслух не глушим: поиск/история при звучащей главе —
    // нормальный сценарий (экран — не смена места чтения).
    _rebuild(() {});
  }

  /// Встроенный экран текущей позиции стека (null — позиция-стих,
  /// показываем читалку). Переход к стиху из встроенного экрана —
  /// шаг стека, а не новый маршрут.
  Widget? _overlayScreen() {
    final loc = workspace.current;
    if (loc == null || loc.kind != 'screen') return null;
    void openVerse(String module, String book, int chapter, int verse) {
      final l = Location.verse(
        moduleId: module,
        book: book,
        chapter: chapter,
        verse: verse,
        pane: _paneSnapshot(),
      );
      workspace.go(l);
      _applyLocation(l);
    }

    return switch (loc.pane['screen']) {
      'history' => HistoryScreen(
        onBack: _stackBack,
        onOpenVerse: openVerse,
        // «Все вхождения» из карточки Стронга: на экран поиска —
        // автоматический обратный поиск dStrong (18.10.2026).
        onFindStrongVerses: (s) =>
            _openScreen('search', {'module': _moduleId, 'q': s}),
      ),
      'search' => SearchScreen(
        moduleId: loc.pane['module'] as String? ?? _moduleId,
        initialBook: loc.pane['book'] as String? ?? _code,
        initialQuery: loc.pane['q'] as String?,
        onBack: _stackBack,
        onOpenVerse: openVerse,
      ),
      'compare' => VerseCompareScreen(
        bookCode: loc.pane['book'] as String? ?? _code,
        chapter: loc.pane['ch'] as int? ?? _ch,
        verse: loc.pane['v'] as int? ?? 0,
        fromVrs: loc.pane['vrs'] as String? ?? '',
        onBack: _stackBack,
        onOpenVerse: openVerse,
      ),
      _ => null,
    };
  }

  /// Шаг по стеку позиций назад: PopScope, Alt+←, кнопка мыши X1.
  /// Стек пуст — обычный выход с экрана.
  void _stackBack() {
    final loc = workspace.back();
    if (loc != null) {
      _applyLocation(loc);
    } else {
      _popRoute(() => Navigator.of(context).maybePop());
    }
  }

  /// Шаг по стеку вперёд: Alt+→, кнопка мыши X2.
  void _stackForward() {
    final loc = workspace.forward();
    if (loc != null) _applyLocation(loc);
  }

  /// Отпущен ли pop маршрута (PopScope перехватывает «назад» ради
  /// стека workspace; кнопка шапки «уровень вверх» отпускает его
  /// на один кадр через [_popRoute]).
  bool _allowRoutePop = false;

  /// Выполнить pop маршрута, минуя перехват PopScope: поднимаем
  /// [_allowRoutePop] и ждём пересборки кадра.
  void _popRoute(void Function() action) {
    setState(() => _allowRoutePop = true);
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (!mounted) return;
      action();
      if (mounted) setState(() => _allowRoutePop = false);
    });
  }

  /// Кнопка «назад» в шапке — всегда вверх по иерархии: глава →
  /// сетка глав текущей книги (ROADMAP 1.0.2). Не шаг по стеку
  /// позиций: из сетки — pop на ту же сетку; из чужого места или
  /// после свайпа в другую книгу — замена на сетку текущей книги.
  void _hierarchyBack() => _popRoute(() {
    if (widget.openedFromGrid && _code == widget.bookCode) {
      Navigator.of(context).maybePop();
    } else {
      Navigator.of(context)
          .pushReplacement(fastRoute(ChapterGridScreen(bookCode: _code)));
    }
  });

  String _mobilePane = 'main';
}
