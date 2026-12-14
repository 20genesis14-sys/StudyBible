import '../l10n.dart';

import 'dart:async';
import 'dart:convert';
import 'dart:math' as math;
import 'dart:ui' show FontFeature, ImageFilter;

import 'package:flutter/gestures.dart';
import 'package:flutter/material.dart';
import 'package:flutter/rendering.dart' show ScrollDirection;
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
import '../workspace/workspace_presets.dart';
import 'chapter_grid_screen.dart';
import 'history_screen.dart';
import '../routes.dart';
import 'search_screen.dart';
import 'verse_compare_screen.dart';

part '../reader/chapter_renderer.dart';
part '../reader/pane_controller.dart';
part '../reader/reader_chrome.dart';
part '../reader/reader_controller.dart';
part '../reader/reader_pane.dart';
part '../reader/reader_line.dart';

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
  /// Контроллеры панелей чтения (B10 этап 2): список из одной панели —
  /// прежнее поведение экрана; две — режим «две панели». Панечно-
  /// волатильное состояние — в контроллере (B10 этап 1, ADR 0014);
  /// экран владеет TTS, хромом на нотифаерах и стеком рабочего места.
  final List<ReaderPaneController> panes = [];

  /// Активная панель: с ней работают хром, клавиши, запись прогресса
  /// и журнала (B10 этап 2). Тап в панели переводит фокус на неё.
  int activePane = 0;

  /// Панель — владелец очереди чтения вслух (B10 этап 2): очередь
  /// принадлежит панели, где её запустили; смена фокуса её не двигает
  /// и не глушит.
  int ttsOwnerPane = 0;

  /// Активная панель — цель хрома и клавиатуры: все прежние чтения
  /// `pane.` в хроме/построении остались осмысленными (B10 этап 2).
  ReaderPaneController get pane => panes[activePane];

  // TTS: чтение главы вслух с подсветкой читаемого стиха.
  late final ReaderTtsService _ttsService;

  /// Отложенное возобновление чтения вслух после перехода
  /// (книга, глава, стих). Ставится в [_applyLocationFor], когда
  /// чтение шло; потребляется в [ReaderPaneController._load]/
  /// [ReaderPaneController._ensureChapter], когда глава догрузилась.
  /// null — возобновления нет.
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

  final _searchCtrl = TextEditingController();

  /// Фокус поля поиска: autofocus одного TextField при вставке в
  /// уже показанный экран ненадёжен — фокус просим явно после
  /// кадра (см. переключатель «Поиск»).
  final _searchFocus = FocusNode();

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

  /// Доступ к хрому через нотифаеры (ADR 0030): запись вне build
  /// меняет только слушающий хром, текст не трогает.
  bool get _barVisible => _barVisN.value;
  set _barVisible(bool v) => _barVisN.value = v;
  bool get _searchOpen => _searchOpenN.value;
  bool get _notesOpen => _notesOpenN.value;
  set _notesOpen(bool v) => _notesOpenN.value = v;

  /// Отложенная перечитка главы по шине записей пользователя: не
  /// более одной на кадр, сколько бы мутаций ни пришло (B8).
  bool _userDataReloadQueued = false;

  /// Generation of pane synchronization requests: a result that awaited
  /// module loading or versification mapping is applied only if no newer
  /// navigation, scroll or link change happened meanwhile.
  int _syncGen = 0;
  int _navigationSyncGen = 0;

  /// One latest scroll sample per frame; mapping/seeking never runs twice
  /// concurrently and never waits for the finger to stop.
  int? _pendingScrollPane;
  bool _scrollSyncFrame = false;
  bool _scrollSyncRunning = false;
  final _scrollMappings = <(String, String, String, int, int), CvPoint>{};

  /// Synchronous follower changes must not echo back to their source.
  bool _crossSyncing = false;

  // ---------- рабочее место между запусками (B10 этап 2) ----------

  /// Восстановленный снимок рабочего места (decodeWorkspace от
  /// Settings.workspaceJson): панель 0 создаётся из него в initState,
  /// вторая панель — в [didChangeDependencies] на широком экране.
  /// null — прежнее поведение (одна панель от аргументов).
  WorkspaceConfig? _savedWs;

  /// Восстановление снимка выполнено один раз (didChangeDependencies
  /// вызывается и на смены MediaQuery).
  bool _wsRestored = false;

  /// Последний применённый пресет раскладки (B10 этап 2): идёт в
  /// снимок позиции стека ('preset') и в workspaceJson (options
  /// панели 0). null — пресет не выбран (ручная раскладка).
  String? _activePresetId;

  /// Пользователь тащил границу панелей сам — пресеты больше не
  /// сбрасывают [splitRatio] к 0.5.
  bool _ratioTouched = false;

  /// Отложенная запись рабочего места (B10 этап 2): таймер дебаунса
  /// (800 мс) и признак незакрытой записи (дописывается в dispose).
  Timer? _wsSaveTimer;
  bool _wsSavePending = false;

  /// Отношение сторон панелей (B10 этап 2): доля ширины левой панели,
  /// 0.25–0.75; тянется за границей. Едет в снимке позиции ('ratio').
  double splitRatio = 0.5;

  /// Последняя увиденная вёрстка: смена пересоздаёт список прокрутки
  /// панели (лента книги — другой ListView), и позиция чтения без
  /// возврата терялась (BUGS 2026-11-19).
  LayoutMode? _layoutWatch;

  /// Глава, нарисованная сейчас на метке панели: в ленте книги метка
  /// следует за видимой главой, а не за позицией навигации (`_ch`).
  /// Кэш для «позиция сменилась с прошлого кадра?» в конце прокрутки.
  final Map<int, int> _labelChapter = {};

  /// Извещение шины записей пользователя (B8): перечитать главы
  /// панелей, когда область мутации совпадает с ними — или область
  /// не указана. Раздача на все панели (B10 этап 2); события
  /// коалицируются: на кадр не больше одной перечитки. Начальные
  /// загрузки (initState, _applyLocationFor) и смены контекста
  /// (перевод, глава) шину не проходят.
  void _onUserDataChanged() {
    final scope = userDataBus.lastScope;
    if (_userDataReloadQueued) return;
    _userDataReloadQueued = true;
    WidgetsBinding.instance.addPostFrameCallback((_) {
      _userDataReloadQueued = false;
      if (!mounted) return;
      for (final p in panes) {
        if (scope == null ||
            (scope.module == p._moduleId &&
                scope.book == p._code &&
                scope.chapter == p._ch)) {
          p._loadVerseEntries();
        }
      }
    });
  }

  /// Фабрика панелей (B10 этап 2): хуки замыкаются на индекс —
  /// переходы применяются к своей панели ([_applyLocationFor]), тап
  /// по стиху фокусирует свою, [onSelectVerse]/[onOpenNotes] ведут
  /// хром к своей панели. Остальное — экранное (TTS, стек, поиск).
  ReaderPaneController _makePane({
    required int index,
    String? bookCode,
    int? chapter,
    String? moduleId,
    int? verse,
  }) {
    return ReaderPaneController(
      index: index,
      isAlive: () => mounted,
      initialVerse: verse,
      bookCode: bookCode ?? widget.bookCode,
      chapter: chapter ?? widget.chapter,
      moduleId: moduleId ?? widget.moduleId,
      applyLocation: (loc, [banner]) => _applyLocationFor(index, loc, banner),
      openScreen: _openScreen,
      // TTS-хуки отвечают только панели-владельцу очереди (B10
      // этап 2): чужая панель видит «чтения нет» — подсветки и
      // возобновления в ней не будет.
      ttsVerseOf: () => ttsOwnerPane == index ? _ttsService.verse : null,
      ttsWordOf: () => ttsOwnerPane == index ? _ttsService.word : null,
      ttsWordN: _ttsWordN,
      cancelTtsResume: () {
        if (ttsOwnerPane == index) _ttsResumeChapter = null;
      },
      resumeTtsAfterNavigation: ([doc]) {
        if (ttsOwnerPane == index) _ttsResumeAfterNavigation(doc);
      },
      onSelectVerse: (v, [chCtx]) {
        _setActivePane(index);
        _selectVerse(v, chCtx);
      },
      onOpenNotes: () {
        _setActivePane(index);
        _openNotes();
      },
      snapshotExtra: () => _splitSnapshotExtra(index),
    );
  }

  /// Режим «две панели» — длина списка (B10 этап 2).
  bool get _split => panes.length > 1;

  /// Экранная часть снимка позиции (B10 этап 2): режим «две панели»,
  /// отношение сторон, позиция пассивной панели и последний пресет
  /// ('preset'). В одной панели надстройка пуста (кроме пресета) —
  /// снимки стека остаются прежними.
  Map<String, Object?> _splitSnapshotExtra(int index) {
    final preset = _activePresetId;
    if (!_split) {
      return preset == null ? const {} : {'preset': preset};
    }
    final other = panes[index == 0 ? 1 : 0];
    final position = other._visiblePosition();
    return {
      'split': true,
      'ratio': splitRatio,
      'link': _linked,
      // Владелец записи: «назад/вперёд» применяют запись своей
      // панели, а не фокусной (ревью B10-2, находка 1).
      'paneIdx': index,
      'preset': ?preset,
      'other': {
        'module': other._moduleId,
        'book': other._code,
        'ch': position?.chapter ?? other._ch,
        'v': position?.verse ?? other._selectedVerse ?? 0,
      },
    };
  }

  /// Открыть вторую панель: по умолчанию — с позиции первой; из
  /// снимка позиции стека ([_restoreSplit]) или пресета/восстановления
  /// рабочего места — с указанной.
  void _openSplit({
    String? bookCode,
    int? chapter,
    String? moduleId,
    int? verse,
  }) {
    final p0 = panes[0];
    final p1 = _makePane(
      index: 1,
      bookCode: bookCode ?? p0._code,
      chapter: chapter ?? p0._ch,
      moduleId: moduleId ?? p0._moduleId,
      verse: verse,
    );
    panes.add(p1);
    // Скролл второй панели ведёт первую (обратное направление пары).
    p1._scroll.addListener(() => _onPaneScrolled(1));
    p1._load(p1._moduleId);
    p1._loadVerseEntries();
  }

  /// Закрыть вторую панель: контроллер disposable только после кадра —
  /// ListenableBuilder снимает подписку при пересборке, removeListener
  /// у уже закрытого нотифаера уронил бы сборку. Очередь чтения вслух
  /// закрытой панели гасим: перенацелка владельца врала бы заголовком
  /// и подсветкой стиха (ревью B10-2, находка 5).
  void _closeSplit() {
    _navigationSyncGen++;
    _syncGen++;
    _pendingScrollPane = null;
    final second = panes.removeAt(1);
    if (ttsOwnerPane > 0) _stopTts();
    if (activePane > 0) activePane = 0;
    if (ttsOwnerPane > 0) ttsOwnerPane = 0;
    WidgetsBinding.instance.addPostFrameCallback((_) => second.dispose());
  }

  /// Кнопка «Две панели»: развернуть/свернуть вторую панель. Вторая
  /// стартует с позиции первой (или из снимка стека — _restoreSplit).
  /// Ручное переключение — не пресет: выбор раскладки сбрасывается.
  void _toggleSplit() {
    final kept = panes[_split ? 0 : activePane];
    final place = kept._visiblePosition();
    setState(() {
      _activePresetId = null;
      if (_split) {
        _closeSplit();
      } else {
        _openSplit(chapter: place?.chapter, verse: place?.verse);
      }
    });
    _keepPlace(kept, place);
    _scheduleWorkspaceSave();
  }

  /// A width change reflows the text; pixel offsets would show another verse.
  void _keepPlace(ReaderPaneController pane, _VersePosition? place) {
    if (place == null || !panes.contains(pane)) return;
    pane._scrollToVerse(place.verse, chapter: place.chapter);
  }

  /// Применить пресет раскладки (B10 этап 2):
  /// - «Чтение» — закрыть сплит, одна панель на текущей позиции;
  /// - «Сравнение» — две панели, обе привязаны ('main'); вторая —
  ///   второй перевод машины сравнения панели 0 (плейсхолдер пресета
  ///   'russyn', если сравнивать не с чем);
  /// - «Места» — две панели, обе отвязаны (''), вторая — та же книга,
  ///   глава 1, стих 1.
  /// Отношение сторон сбрасывается к 0.5, если пользователь не тащил
  /// границу сам ([_ratioTouched]).
  void _applyPreset(String id) {
    // Narrow screens keep both logical panes but show one at a time with
    // a selector (ADR 0034), so two-pane presets are allowed everywhere.
    // «Сравнение» без второго перевода — подсказка вместо пустой
    // панели (ревью B10-2, находка 9): фолбэк — любой установленный
    // перевод кроме основного.
    // The active pane is the reference: it keeps its place, the other
    // pane gets the second translation at the mapped passage.
    final ref = activePane;
    final p0 = panes[ref];
    final place = p0._visiblePosition();
    final second = id == 'comparing'
        ? (p0._compareModuleIdOrNull ??
              installedBibleModules.keys.firstWhere(
                (id2) => id2 != p0._moduleId,
                orElse: () => '',
              ))
        : '';
    if (id == 'comparing' && second.isEmpty) {
      ScaffoldMessenger.of(context).showSnackBar(
        SnackBar(
          content: Text(
            tr(
              'Нет второго перевода для сравнения',
              'No second translation to compare',
            ),
          ),
          duration: const Duration(seconds: 2),
          behavior: SnackBarBehavior.floating,
        ),
      );
      return;
    }
    setState(() {
      _activePresetId = id;
      switch (id) {
        case 'comparing':
          _crossSyncing = true;
          if (!_split) _openSplit(moduleId: second);
          final other = panes[1 - ref];
          other.applySyncedVerse(second, p0._code, p0._ch, 0);
          panes[0].linkGroup = 'main';
          panes[1].linkGroup = 'main';
          _crossSyncing = false;
        case 'places':
          _crossSyncing = true;
          if (!_split) _openSplit();
          panes[0].linkGroup = '';
          panes[1].linkGroup = '';
          final other = panes[1 - ref];
          other.applySyncedVerse(p0._moduleId, p0._code, 1, 1);
          _crossSyncing = false;
        default:
          // «Чтение» и любой неизвестный пресет — одна панель.
          if (_split) _closeSplit();
          panes[0].linkGroup = 'main';
      }
      if (!_ratioTouched) splitRatio = 0.5;
    });
    _keepPlace(p0, place);
    if (id == 'comparing') _alignPane(1 - ref, ref);
    _scheduleWorkspaceSave();
  }

  // ---------- запись рабочего места (B10 этап 2) ----------

  /// Текущая раскладка как конфиг модели (ADR 0014): раскладка,
  /// панели с позициями/переводами/группами связи, активная панель.
  /// Идентификатор пресета едет в options панели 0 — модель не меняется.
  WorkspaceConfig _workspaceFromState() {
    final panesCfg = <PaneConfig>[];
    for (var i = 0; i < panes.length; i++) {
      final c = panes[i];
      final position = c._visiblePosition();
      panesCfg.add(
        PaneConfig(
          id: i == 0 ? 'reader' : 'pane-$i',
          type: PaneType.reader,
          source: c._moduleId,
          linkGroup: c.linkGroup.isEmpty ? null : c.linkGroup,
          book: c._code,
          chapter: position?.chapter ?? c._ch,
          verse: position?.verse ?? c._selectedVerse ?? 0,
          options: (i == 0 && _activePresetId != null)
              ? {'preset': _activePresetId!}
              : const {},
        ),
      );
    }
    return WorkspaceConfig(
      layout: _split
          ? WorkspaceLayoutSpec.splitHorizontal(ratio: splitRatio)
          : const WorkspaceLayoutSpec.single(),
      activePane: activePane.clamp(0, panes.length - 1),
      panes: panesCfg,
    );
  }

  /// Отложить запись рабочего места на 800 мс: осмысленные изменения
  /// (сплит, конец драга границы, пресет, переход по позиции, связь
  /// панелей) коалицируются в одну запись настроек.
  void _scheduleWorkspaceSave() {
    _wsSavePending = true;
    _wsSaveTimer?.cancel();
    _wsSaveTimer = Timer(
      const Duration(milliseconds: 800),
      _flushWorkspaceSave,
    );
  }

  /// Записать рабочее место в настройки: конфиг из живого состояния —
  /// в JSON-канал Settings.workspaceJson (запись/загрузку ведёт
  /// Settings, содержимое он не разбирает).
  void _flushWorkspaceSave() {
    _wsSaveTimer = null;
    if (!_wsSavePending || panes.isEmpty) return;
    _wsSavePending = false;
    final json = encodeWorkspace(_workspaceFromState());
    if (json == null) return;
    settings.update(() => settings.workspaceJson = json);
  }

  /// Шаг стека позиций — тоже изменение рабочего места: запись
  /// откладывается (панель ушла на новую позицию).
  void _onWorkspaceChanged() => _scheduleWorkspaceSave();

  /// Смена вёрстки («Ещё» → «Вёрстка», экран настроек): список
  /// прокрутки панели пересоздаётся (лента книги — другой ListView),
  /// и без возврата позиция чтения сбрасывалась на начало (BUGS
  /// 2026-11-19). Нотификация приходит после мутации, но до кадра
  /// перестройки — старые скроллы ещё живы: позиции панелей снимаем
  /// сейчас, к стихам возвращаемся после кадра с новыми списками
  /// (ленивые поиски [_scrollToVerse] сами дожидаются клиентов).
  void _onLayoutChanged() {
    if (settings.layoutMode == _layoutWatch) return;
    _layoutWatch = settings.layoutMode;
    if (panes.isEmpty) return;
    final saved = [for (final p in panes) p._visiblePosition()];
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (!mounted) return;
      for (var i = 0; i < panes.length && i < saved.length; i++) {
        final pos = saved[i];
        if (pos != null) {
          panes[i]._scrollToVerse(pos.verse, chapter: pos.chapter);
        }
      }
    });
  }

  /// Кнопка связи в шапке панели (B10 этап 2): переключает группу
  /// панели [index] между 'main' (связанная — ходит за навигацией
  /// других панелей группы) и '' (отвязанная — живёт своей позицией).
  /// Заменяет прежнее долгое нажатие кнопки «Две панели».
  /// Linking is a property of the pair: unlinking frees both panes, and
  /// linking makes pane [index] join its peer's visible place (the peer
  /// never jumps).
  void _togglePaneLink(int index) {
    if (!_split) return;
    _navigationSyncGen++;
    final join = !_linked;
    _syncGen++;
    _pendingScrollPane = null;
    setState(() {
      for (final p in panes) {
        p._cancelVerseSeek();
        p.linkGroup = join ? 'main' : '';
      }
    });
    if (join) _alignPane(index, index == 0 ? 1 : 0);
    _scheduleWorkspaceSave();
  }

  /// Both panes are in one sync group.
  bool get _linked =>
      _split &&
      panes[0].linkGroup.isNotEmpty &&
      panes[0].linkGroup == panes[1].linkGroup;

  void _applyFollowingVerse(
    ReaderPaneController pane,
    CvPoint target, {
    bool top = false,
  }) {
    _crossSyncing = true;
    try {
      pane.applySyncedVerse(
        pane._moduleId,
        target.book,
        target.chapter,
        top ? 0 : target.verse,
      );
    } finally {
      _crossSyncing = false;
    }
  }

  /// [book] [chapter]:[verse] of [src] in the module of [dst]; null when
  /// the versifications have no correspondence (or a module failed).
  Future<CvPoint?> _mapBetween(
    ReaderPaneController src,
    ReaderPaneController dst,
    String book,
    int chapter,
    int verse,
  ) async {
    if (dst._moduleId == src._moduleId) {
      return (book: book, chapter: chapter, verse: verse);
    }
    return dst._convFromPane(src, book, chapter, verse);
  }

  void _noCorrespondence() {
    if (!mounted) return;
    ScaffoldMessenger.of(context).showSnackBar(
      SnackBar(
        content: Text(
          tr(
            'В другом переводе нет соответствующего места',
            'No corresponding passage in the other translation',
          ),
        ),
        duration: const Duration(seconds: 2),
        behavior: SnackBarBehavior.floating,
      ),
    );
  }

  /// Move pane [joining] to the place pane [reference] shows.
  Future<void> _alignPane(int joining, int reference) async {
    if (!_split || joining >= panes.length || reference >= panes.length) {
      return;
    }
    final ref = panes[reference];
    final o = panes[joining];
    final position = ref._seekTarget ?? ref._visiblePosition();
    final v = position?.verse ?? ref._selectedVerse ?? 1;
    final gen = ++_syncGen;
    final t = await _mapBetween(
      ref,
      o,
      ref._code,
      position?.chapter ?? ref._ch,
      v > 0 ? v : 1,
    );
    if (!mounted ||
        gen != _syncGen ||
        !panes.contains(o) ||
        !panes.contains(ref)) {
      return;
    }
    if (t == null) return _noCorrespondence();
    _applyFollowingVerse(o, t);
    _scheduleWorkspaceSave();
  }

  /// Восстановить режим «две панели» из снимка позиции (B10 этап 2):
  /// кнопка, отношение сторон и позиция пассивной панели едут в
  /// снимке. Отсутствие ключа 'split' раскладку не меняет — старые
  /// записи стека поверх открытого сплита его не закрывают.
  void _restoreSplit(Location loc) {
    if (loc.pane['split'] != true || _split) return;
    var book = panes[0]._code;
    var ch = panes[0]._ch;
    var mod = panes[0]._moduleId;
    int? verse;
    final other = loc.pane['other'];
    if (other is Map) {
      mod = other['module'] as String? ?? mod;
      book = other['book'] as String? ?? book;
      ch = other['ch'] as int? ?? ch;
      final v = other['v'];
      if (v is int && v > 0) verse = v;
    }
    if (!installedModules.containsKey(mod)) mod = panes[0]._moduleId;
    final ratio = loc.pane['ratio'];
    if (ratio is num) splitRatio = ratio.toDouble().clamp(0.25, 0.75);
    _openSplit(bookCode: book, chapter: ch, moduleId: mod, verse: verse);
  }

  /// Тап в панели переводит фокус на неё (B10 этап 2): хром, клавиши
  /// и запись прогресса работают с активной панелью. В одной панели —
  /// нет операции.
  void _setActivePane(int i) {
    if (panes.length < 2 || activePane == i) return;
    setState(() => activePane = i);
    _scheduleWorkspaceSave();
  }

  /// Compact layout: show the other logical pane. A linked pane is first
  /// brought to the place of the pane being hidden.
  void _showCompactPane(int i) {
    if (panes.length < 2 || activePane == i) return;
    final hidden = activePane;
    panes[hidden]._visibleVerse();
    _setActivePane(i);
    if (_linked) {
      _alignPane(i, hidden);
    } else {
      final position = panes[i]._lastVisible;
      panes[i]._scrollToVerse(position?.verse, chapter: position?.chapter);
    }
  }

  @override
  void initState() {
    super.initState();
    // Шина записей пользователя (B8): мутации извещают — экран
    // перечитывает главу сам, без ручных перечиток у мест мутаций.
    userDataBus.addListener(_onUserDataChanged);
    // Рабочее место между запусками (B10 этап 2): раскладка из
    // настроек. Битый снимок или неустановленный перевод панели 0 —
    // прежнее поведение (одна панель от аргументов виджета).
    final saved = decodeWorkspace(settings.workspaceJson);
    // Проверяем только то, что восстановление реально потребляет
    // (ревью B10-2, находка 6): позиция панели 0 не используется
    // (аргументы перехода), а вот перевод второй панели обязан быть
    // установлен.
    // A missing second-pane module drops only that pane (checked when it
    // is opened), not the rest of the saved workspace.
    if (saved != null && saved.panes.isNotEmpty) _savedWs = saved;
    final ws0 = _savedWs?.panes.first;
    // Панель 0: хуки экранного уровня — TTS-сервис, стек рабочего
    // места и хром остаются на экране (B10 этап 1); переходы и тапы
    // замыкаются на индекс панели (B10 этап 2). Позиция панели 0 —
    // всегда от аргументов перехода (дом, закладка, ссылка — намерение
    // пользователя сейчас); снимок восстанавливает раскладку, связь
    // и вторую панель, но не перебивает явный переход.
    panes.add(
      _makePane(
        index: 0,
        bookCode: widget.bookCode,
        chapter: widget.chapter,
        moduleId: widget.moduleId,
        verse: widget.verse,
      ),
    );
    if (ws0 != null) {
      panes[0].linkGroup = ws0.linkGroup ?? '';
      _activePresetId = ws0.options['preset'] as String?;
      if (_savedWs!.layout.type == WorkspaceLayoutType.splitHorizontal) {
        splitRatio = _savedWs!.layout.ratio.clamp(0.25, 0.75).toDouble();
      }
    }
    // Проводка скролла панели 0 ко второй (работает только при
    // открытом split и связи «main» — проверяет сам обработчик).
    panes[0]._scroll.addListener(() => _onPaneScrolled(0));
    // Запись рабочего места: шаги стека и переходы коалицируются
    // в отложенную запись настроек (B10 этап 2).
    workspace.addListener(_onWorkspaceChanged);
    // Смена вёрстки пересоздаёт список прокрутки панелей (BUGS
    // 2026-11-19): следим за layoutMode, чтобы вернуть позицию чтения.
    _layoutWatch = settings.layoutMode;
    settings.addListener(_onLayoutChanged);
    _ttsService = ReaderTtsService(
      isActive: () => mounted,
      onChanged: () {
        if (mounted) setState(() {});
      },
      // Тик слова обновляет только активную строку через нотифаер
      // (ADR 0030); тик стиха остаётся на экране — с кэшем строк он
      // дёшев (перестраиваются одна-две строки).
      onWordChanged: () => _ttsWordN.value = _ttsService.word,
      // Прокрутка читаемого стиха — в панели-владельце очереди
      // (B10 этап 2), где бы ни был фокус.
      onVerse: (v) => panes[ttsOwnerPane]._scrollToVerse(v),
      onError: (message) {
        if (!mounted) return;
        ScaffoldMessenger.of(context)
            .showSnackBar(SnackBar(content: Text(message)));
      },
      titleOf: () {
        final o = panes[ttsOwnerPane];
        return '${o._titleOf(o._code)} ${o._ch}';
      },
    );
    // Грузим только нужные модули: текущий + перевод сравнения.
    // Загрузка всех модулей сразу (а с большими .sb
    // это сотни МБ JSON) давала пик памяти при каждом
    // переходе на экран чтения — Android убивал процесс
    // (симптом: белый экран и вылет на рабочий стол).
    pane._load(pane._moduleId);
    if (pane._compareModuleId != pane._moduleId) {
      pane._load(pane._compareModuleId);
    }
    pane._loadVerseEntries();
    // Позиция панели 0 — от аргументов; стих ссылки приоритетен.
    final bootVerse = widget.verse ?? 0;
    history.touch(pane._moduleId, pane._code, pane._ch, verse: bootVerse);
    // Входная позиция рабочего места (ADR 0019): стек единый,
    // внутренние переходы не создают новых экранов.
    workspace.go(
      Location.verse(
        moduleId: pane._moduleId,
        book: pane._code,
        chapter: pane._ch,
        verse: bootVerse,
        pane: pane._paneSnapshot(),
      ),
    );
    WidgetsBinding.instance.addPostFrameCallback((_) {
      progress.markRead(pane._code, pane._ch);
      progress.setPosition(pane._code, pane._ch);
      // Явно заданный стих или последний открытый — к нему и
      // прокручиваем. Восстановленной второй панели стих задаёт
      // initialVerse (её прокрутка — в _load).
      // «Лента книги»: без сохранённого стиха — начало запрошенной
      // главы, иначе лента открывается с 1-й главы книги (BUGS
      // 2026-11-19).
      pane._scrollToVerse(
        widget.verse ??
            progress.lastVerse['${pane._code}:${pane._ch}'] ??
            (pane._usesBookFeed ? 1 : null),
      );
    });
  }

  /// Вторая панель восстановленного рабочего места (B10 этап 2):
  /// открывается после первого кадра раскладки — ширина экрана известна
  /// только через MediaQuery, в initState его читать нельзя. Узкий экран
  /// остаётся одной панелью (ADR 0014) — позиция панели 0 уже
  /// восстановлена в initState.
  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    if (_wsRestored) return;
    _wsRestored = true;
    final saved = _savedWs;
    if (saved == null || saved.panes.length < 2) return;
    final s1 = saved.panes[1];
    if (!installedModules.containsKey(s1.source)) return;
    _openSplit(
      bookCode: s1.book,
      chapter: s1.chapter,
      moduleId: s1.source,
      verse: s1.verse > 0 ? s1.verse : null,
    );
    panes[1].linkGroup = s1.linkGroup ?? '';
    // Route arguments are the current intent, not the snapshot's old focus.
    activePane = 0;
    if (_linked) {
      final source = panes[0];
      _onPaneNavigated(
        0,
        source._moduleId,
        source._code,
        source._ch,
        widget.verse ??
            progress.lastVerse['${source._code}:${source._ch}'] ??
            0,
      );
    }
  }

  @override
  void dispose() {
    userDataBus.removeListener(_onUserDataChanged);
    workspace.removeListener(_onWorkspaceChanged);
    settings.removeListener(_onLayoutChanged);
    // Незакрытую отложенную запись рабочего места дописываем сразу —
    // контроллеры панелей ещё живы (B10 этап 2).
    _wsSaveTimer?.cancel();
    _flushWorkspaceSave();
    // Кэши рендера, распознаватели и скролл-контроллеры —
    // панечно-волатильные, их закрывает контроллер (B10 этап 1).
    for (final p in panes) {
      p.dispose();
    }
    panes.clear();
    _barVisN.dispose();
    _searchOpenN.dispose();
    _notesOpenN.dispose();
    _ttsWordN.dispose();
    _ttsDragN.dispose();
    _notesCtrl.dispose();
    _ttsService.dispose();
    _searchCtrl.dispose();
    _searchFocus.dispose();
    super.dispose();
  }

  /// Применить позицию рабочего места — единый переход для шагов
  /// «назад/вперёд» и переходов из встроенных экранов (B10 этап 2).
  /// Записи стека в split помечены панелью-владельцем ('paneIdx'):
  /// шаг применяется своей панели и возвращает ей фокус (ревью
  /// B10-2, находка 1); записи без метки — активной панели.
  /// Свайпы/ссылки идут напрямую в свою панель.
  void _applyLocation(Location loc, [String? banner]) {
    final owner = loc.pane['paneIdx'] as int?;
    final index = (owner != null && owner < panes.length) ? owner : activePane;
    if (owner != null) activePane = index;
    _applyLocationFor(index, loc, banner);
  }

  /// Применить позицию рабочего места к панели [index] — единый
  /// переход для свайпов, ссылок и шагов «назад/вперёд»: перевод,
  /// глава, снимок панели, прокрутка до стиха, журнал. Новых экранов
  /// не создаёт.
  void _applyLocationFor(int index, Location loc, [String? banner]) {
    // Внешний экран как позиция рабочего места: читалка остаётся
    // под ним, _overlayScreen() в build показывает нужный экран.
    if (loc.kind == 'screen') {
      // Чтение вслух не глушим: слушать главу, пока открыты
      // Поиск/История, — ожидаемый сценарий.
      setState(() {});
      return;
    }
    final p = panes[index];
    // Переход на стих не убивает чтение вслух: глушим текущую
    // очередь, но если оно шло — запоминаем стих возобновления;
    // как только новая глава догрузится (_load/_ensureChapter),
    // очередь перезапустится с этого места. Очередь принадлежит
    // панели-владельцу (ttsOwnerPane, B10 этап 2): навигация в
    // чужой панели чтение не глушит и не возобновляет.
    if (ttsOwnerPane == index) {
      final wasPlaying = _ttsPlaying;
      _stopTts();
      if (wasPlaying) {
        final target = loc.verse > 0
            ? loc.verse
            : (progress.lastVerse['${loc.book}:${loc.chapter}'] ?? 1);
        _ttsResumeChapter = (
          book: loc.book,
          chapter: loc.chapter,
          verse: target,
        );
      }
    }
    final cmp = loc.pane['cmp'] as String?;
    // Позиция панели — состояние контроллера (B10 этап 1): мутации
    // напрямую, одна нотификация на переход (бывший setState).
    p._moduleId = loc.moduleId;
    p._code = loc.book;
    p._ch = loc.chapter;
    p._selectedVerse = null;
    _notesOpen = false;
    p._interleaved = loc.pane['interleaved'] as bool? ?? p._interleaved;
    if (cmp != null && cmp != p._moduleId) p._compareModuleId = cmp;
    final cmps = loc.pane['cmps'] as String?;
    // Список сравнения — состояние панели позиции, не настройка:
    // навигация не должна переписывать глобальную (ADR 0030).
    if (cmps != null) p._interleavedOverride = cmps;
    // Пресет раскладки едет в снимке позиции (B10 этап 2): шаги
    // «назад/вперёд» возвращают и его; позиция без ключа — ручная
    // раскладка.
    _activePresetId = loc.pane['preset'] as String?;
    // Режим «две панели» и позиция пассивной панели едут в снимке
    // (B10 этап 2); отсутствие ключа раскладку не меняет.
    _restoreSplit(loc);
    // Пассивная панель восстанавливается из снимка «other» — своя
    // позиция у каждой панели (ревью B10-2, находка 1). Связанные
    // панели дальше доведёт взаимная синхронизация; отвязанная
    // остаётся на своём месте.
    if (_split) {
      final other = loc.pane['other'];
      if (other is Map && panes.length > 1) {
        final o = panes[index == 0 ? 1 : 0];
        // Программный прыжок: проводку скролла глушим.
        _crossSyncing = true;
        o.applySyncedVerse(
          other['module'] as String? ?? o._moduleId,
          other['book'] as String? ?? o._code,
          (other['ch'] as num?)?.toInt() ?? o._ch,
          (other['v'] as num?)?.toInt() ?? 0,
        );
        _crossSyncing = false;
      }
    }
    if (_split) {
      final link = loc.pane['link'];
      if (link is bool) {
        for (final q in panes) {
          q.linkGroup = link ? 'main' : '';
        }
      }
    }
    p._cancelVerseSeek();
    p._blockKeys.clear();
    p._bookVerseKeys.clear();
    p.rebuild();
    _crossSyncing = true;
    try {
      if (p._scroll.hasClients) p._scroll.jumpTo(0);
    } finally {
      _crossSyncing = false;
    }
    p._load(p._moduleId);
    p._loadVerseEntries();
    // Прогресс и журнал чтения — активной панели (B10 этап 2):
    // позиция пассивной панели в них не пишется.
    if (index == activePane) {
      progress.markRead(loc.book, loc.chapter);
      progress.setPosition(loc.book, loc.chapter);
      history.touch(loc.moduleId, loc.book, loc.chapter, verse: loc.verse);
    }
    // Главы соседних экранов .sb подгружаем по месту.
    for (final m in p._mods.values) {
      p._ensureChapter(m, loc.book, loc.chapter);
    }
    // Восстановление — до стиха, не до пикселя (ADR 0019).
    final target = loc.verse > 0
        ? loc.verse
        : progress.lastVerse['${loc.book}:${loc.chapter}'];
    p._scrollToVerse(target);
    // Взаимная синхронизация: переход панели ведёт связанные панели
    // за ней (B10 этап 2).
    _onPaneNavigated(index, loc.moduleId, loc.book, loc.chapter, loc.verse);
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

  /// Linked-pane navigation sync: a deliberate jump in pane [index] moves
  /// its peer to the mapped place (versification conversion, chapter
  /// entries anchored on verse 1). The peer writes no history entry. The
  /// latest request wins: results of an older await are dropped.
  Future<void> _onPaneNavigated(
    int index,
    String moduleId,
    String book,
    int chapter,
    int verse,
  ) async {
    if (!_linked || index >= panes.length) return;
    final src = panes[index];
    final o = panes[index == 0 ? 1 : 0];
    _pendingScrollPane = null;
    _syncGen++;
    final gen = ++_navigationSyncGen;
    final t = await _mapBetween(src, o, book, chapter, verse > 0 ? verse : 1);
    if (!mounted ||
        gen != _navigationSyncGen ||
        !_linked ||
        !panes.contains(src) ||
        !panes.contains(o) ||
        (src._moduleId, src._code, src._ch) != (moduleId, book, chapter)) {
      return;
    }
    if (t == null) {
      if (verse > 0) _noCorrespondence();
      return;
    }
    // A chapter entry keeps the peer at its chapter top when the mapping
    // stays in the same chapter (superscriptions remain visible).
    final top = verse == 0 && t.book == book && t.chapter == chapter;
    _applyFollowingVerse(o, t, top: top);
    _scheduleWorkspaceSave();
  }

  void _onPaneUserInput(int index, {bool scrolling = false}) {
    if (index >= panes.length) return;
    final changed = activePane != index;
    _setActivePane(index);
    if (scrolling || changed) panes[index]._cancelVerseSeek();
    _syncGen++;
    if (scrolling) _navigationSyncGen++;
    _pendingScrollPane = null;
  }

  /// Only the user-owned pane leads; follower layout/scroll notifications
  /// cannot take ownership or start a feedback loop.
  void _onPaneScrolled(int from) {
    if (!_linked ||
        _crossSyncing ||
        from != activePane ||
        from >= panes.length) {
      return;
    }
    final src = panes[from];
    if (src._seeking) return;
    _pendingScrollPane = from;
    _queueScrollFollow();
  }

  void _queueScrollFollow() {
    if (_scrollSyncFrame || _scrollSyncRunning) return;
    _scrollSyncFrame = true;
    WidgetsBinding.instance.addPostFrameCallback((_) async {
      _scrollSyncFrame = false;
      final from = _pendingScrollPane;
      _pendingScrollPane = null;
      if (!mounted || from == null) return;
      _scrollSyncRunning = true;
      try {
        await _followVisible(from);
      } finally {
        _scrollSyncRunning = false;
        if (mounted && _pendingScrollPane != null) _queueScrollFollow();
      }
    });
    WidgetsBinding.instance.ensureVisualUpdate();
  }

  Future<CvPoint?> _mapScrollVerse(
    ReaderPaneController src,
    ReaderPaneController dst,
    _VersePosition position,
  ) async {
    final key = (
      src._moduleId,
      dst._moduleId,
      src._code,
      position.chapter,
      position.verse,
    );
    final cached = _scrollMappings[key];
    if (cached != null) return cached;
    final mapped = await _mapBetween(
      src,
      dst,
      src._code,
      position.chapter,
      position.verse,
    );
    if (mapped != null) {
      if (_scrollMappings.length >= 256) _scrollMappings.clear();
      _scrollMappings[key] = mapped;
    }
    return mapped;
  }

  Future<void> _followVisible(int from) async {
    if (!mounted || !_linked || from != activePane || from >= panes.length) {
      return;
    }
    final src = panes[from];
    final o = panes[from == 0 ? 1 : 0];
    final anchor = src._scrollAnchor();
    if (anchor == null) return;
    final gen = _syncGen;
    final source = (src._moduleId, src._code, src._ch);
    final targetModule = o._moduleId;
    bool valid() =>
        mounted &&
        gen == _syncGen &&
        _linked &&
        from == activePane &&
        panes.contains(src) &&
        panes.contains(o) &&
        source == (src._moduleId, src._code, src._ch) &&
        targetModule == o._moduleId;
    final t = await _mapScrollVerse(src, o, anchor.start);
    if (!valid()) return;
    if (t == null) return;
    final end = anchor.next == null
        ? null
        : await _mapScrollVerse(src, o, anchor.next!);
    if (!valid()) return;
    if (t.book != o._code || (!o._usesBookFeed && t.chapter != o._ch)) {
      _applyFollowingVerse(o, t);
      await o._module?.ensureChapter(t.book, t.chapter);
      if (!valid()) return;
    }
    o._lastVisible = (chapter: t.chapter, verse: t.verse);
    if (!o._scroll.hasClients) return; // compact: retained as a logical anchor
    if (o._verseScrollOffset(t.verse, chapter: t.chapter) == null) {
      if (o._usesBookFeed) {
        await o._module?.ensureChapter(t.book, t.chapter);
        if (!valid()) return;
        o.rebuild();
        await o._seekVerseBook(t.book, t.chapter, t.verse);
      } else {
        await o._seekVerseChapter(t.verse);
      }
      if (!valid()) return;
    }
    // Mapping may have awaited native work. Use the newest fraction, not
    // the pixel position captured before that await.
    final latest = src._scrollAnchor();
    if (latest == null) return;
    if (latest.start != anchor.start ||
        latest.next != anchor.next ||
        latest.tail != anchor.tail) {
      _pendingScrollPane = from;
      return;
    }
    final start = o._verseScrollOffset(t.verse, chapter: t.chapter);
    if (start == null || o._scroll.positions.length != 1) return;
    var offset = start;
    if (end != null &&
        end.book == t.book &&
        (o._usesBookFeed || end.chapter == t.chapter) &&
        (end.chapter > t.chapter || end.verse > t.verse)) {
      final finish = o._verseScrollOffset(end.verse, chapter: end.chapter);
      if (finish != null && finish > start) {
        offset += latest.fraction * (finish - start);
      }
    }
    final position = o._scroll.position;
    if (latest.tail && o._isTail((chapter: t.chapter, verse: t.verse))) {
      final finish = position.maxScrollExtent + o._readingLine;
      if (finish > start) offset += latest.fraction * (finish - start);
    }
    offset = (offset - o._readingLine)
        .clamp(position.minScrollExtent, position.maxScrollExtent)
        .toDouble();
    if ((position.pixels - offset).abs() < 0.25) return;
    _crossSyncing = true;
    try {
      position.jumpTo(offset);
    } finally {
      _crossSyncing = false;
    }
  }

  /// Лента панелей чтения (B10 этап 2): одна колонка — прежняя
  /// раскладка; две — с перетаскиваемой границей [splitRatio].
  Widget _panesRow(Palette p, bool wide) {
    // Compact: one visible logical pane; the hidden one keeps its state.
    if (_split && !wide) {
      return Row(children: [_paneColumn(activePane, p, wide)]);
    }
    return LayoutBuilder(
      builder: (context, cons) => Row(
        children: [
          _paneColumn(0, p, wide),
          if (_split) ...[
            _splitDivider(p, cons.maxWidth),
            _paneColumn(1, p, wide),
          ],
        ],
      ),
    );
  }

  /// Доля ширины панели в ленте, промилле (граница 0.25–0.75).
  int _splitFlex(int index) {
    if (!_split) return 1;
    final w = (splitRatio * 1000).round().clamp(250, 750);
    return index == 0 ? w : 1000 - w;
  }

  /// Колонка панели: свайп-листание + тело главы + (широкий экран)
  /// колонка сравнения. Тап в любой точке фокусирует панель; в
  /// режиме «две панели» активная помечена тонкой акцентной кромкой
  /// сверху, а шапка колонки несёт кнопку связи ([_paneLinkHeader]).
  /// У каждой колонки свой ReaderPageSwipe и свой скролл.
  Widget _paneColumn(int index, Palette p, bool wide) {
    final c = panes[index];
    c._hasPaneHeader = _split;
    final ch = c._module?.chapter(c._code, c._ch);
    final active = _split && index == activePane;
    return Expanded(
      flex: _splitFlex(index),
      child: Container(
        decoration: BoxDecoration(
          border: Border(
            top: BorderSide(
              width: 2,
              color: active ? p.accent : Colors.transparent,
            ),
          ),
        ),
        child: Column(
          children: [
            // Шапка колонки — только в режиме «две панели» (B10
            // этап 2): зазор под верхней панелью + кнопка связи.
            // В одной панели надстройки нет — раскладка прежняя.
            if (_split) ...[
              SizedBox(height: MediaQuery.of(context).padding.top + 56),
              _paneLinkHeader(index, p, compact: !wide),
            ],
            Expanded(
              child: Listener(
                // Фокус панели: любая касательная (тап, прокрутка, свайп)
                // делает колонку активной (B10 этап 2).
                behavior: HitTestBehavior.translucent,
                onPointerDown: (_) => _onPaneUserInput(index),
                onPointerSignal: (event) {
                  if (event is PointerScrollEvent) {
                    _onPaneUserInput(index, scrolling: true);
                  }
                },
                child: NotificationListener<ScrollNotification>(
                  // Прокрутка текста прячет панель управления — только
                  // нотифаер хрома, текст главы не перестраивается (ADR 0030).
                  onNotification: (n) {
                    if (n is ScrollStartNotification && n.dragDetails != null) {
                      _onPaneUserInput(index, scrolling: true);
                    }
                    if (n is UserScrollNotification &&
                        n.direction != ScrollDirection.idle &&
                        activePane != index) {
                      _onPaneUserInput(index, scrolling: true);
                    }
                    if (n is ScrollUpdateNotification && _barVisN.value) {
                      _barVisN.value = false;
                    }
                    if (n is ScrollEndNotification && !c._seeking) {
                      if (activePane == index) _scheduleWorkspaceSave();
                      // «Лента книги»: видимая глава меняется прокруткой
                      // без смены _ch — догоняем метку колонки (BUGS
                      // 2026-11-19). Пересборка только на границе глав.
                      if (c._usesBookFeed) {
                        final vis = c._visiblePosition()?.chapter;
                        if (vis != null && vis != _labelChapter[index]) {
                          setState(() {});
                        }
                      }
                    }
                    return false;
                  },
                  child: ReaderPageSwipe<(String, int, String?)>(
                    targetFor: c._goTarget,
                    prepareTarget: (t) {
                      final m = c._module;
                      if (m != null) c._ensureChapter(m, t.$1, t.$2);
                    },
                    peekBuilder: (t) =>
                        c._peekPage(context, p, wide, t.$1, t.$2),
                    canStart: () =>
                        c._selectedText == null || c._selectedText!.isEmpty,
                    onTap: () {
                      if (!_barVisible) {
                        setState(() => _barVisible = true);
                      }
                    },
                    onCommit: c._go,
                    onSettle: c._clearPeekCache,
                    child: Row(
                      children: [
                        Expanded(
                          child: Directionality(
                            textDirection: c._isRtl
                                ? TextDirection.rtl
                                : TextDirection.ltr,
                            child: c._readingBody(context, ch, p, wide),
                          ),
                        ),
                      ],
                    ),
                  ),
                ),
              ),
            ),
          ],
        ),
      ),
    );
  }

  /// Шапка колонки панели в режиме «две панели» (B10 этап 2): кнопка
  /// связи — привязать панель к основной группе ('main') или отвязать
  /// (''). У левой колонки кнопка у разделителя (справа), у правой —
  /// тоже у разделителя (слева).
  Widget _paneLinkHeader(int index, Palette p, {bool compact = false}) {
    final linked = _linked;
    final btn = IconButton(
      tooltip: linked
          ? tr('Отвязать панель', 'Unlink pane')
          : tr('Связать с основной', 'Link to main'),
      icon: Icon(
        linked ? Icons.link : Icons.link_off,
        size: 18,
        color: linked ? p.accent : p.muted,
      ),
      onPressed: () => _togglePaneLink(index),
    );
    if (compact) {
      return Padding(
        padding: const EdgeInsets.symmetric(horizontal: 8),
        child: Row(
          children: [
            Expanded(
              child: SegmentedButton<int>(
                showSelectedIcon: false,
                segments: [
                  for (var i = 0; i < 2; i++)
                    ButtonSegment(
                      value: i,
                      label: _paneLabel(i, p, center: true),
                    ),
                ],
                selected: {index},
                onSelectionChanged: (s) => _showCompactPane(s.first),
              ),
            ),
            btn,
          ],
        ),
      );
    }
    final label = Expanded(child: _paneLabel(index, p));
    return ConstrainedBox(
      constraints: const BoxConstraints(minHeight: 44),
      child: Row(
        children: index == 0
            ? [const SizedBox(width: 12), label, btn, const SizedBox(width: 6)]
            : [const SizedBox(width: 6), btn, label, const SizedBox(width: 12)],
      ),
    );
  }

  /// Translation and passage on separate lines: a long module name may be
  /// shortened, the passage must stay visible (the user compares places).
  Widget _paneLabel(int i, Palette p, {bool center = false}) {
    final c = panes[i];
    // «Лента книги»: глава под линией чтения, а не позиция последнего
    // перехода (_ch) — прокрутка ленты меняет главу без навигации
    // (BUGS 2026-11-19). Скрытой панели (нет клиентов) отвечает _ch.
    final chNum =
        (c._usesBookFeed ? c._visiblePosition()?.chapter : null) ?? c._ch;
    _labelChapter[i] = chNum;
    final passage = '${bookShort(c._code, c._titleOf(c._code))} $chNum';
    return Semantics(
      label: '${moduleName(c._moduleId)} · ${c._titleOf(c._code)} $chNum',
      excludeSemantics: true,
      child: Column(
        key: ValueKey('pane-label-$i'),
        mainAxisSize: MainAxisSize.min,
        crossAxisAlignment: center
            ? CrossAxisAlignment.center
            : CrossAxisAlignment.start,
        children: [
          Text(
            c._shortModuleName(c._moduleId),
            maxLines: 1,
            overflow: TextOverflow.ellipsis,
            style: TextStyle(fontSize: 12, color: p.muted),
          ),
          Text(
            passage,
            softWrap: true,
            textAlign: center ? TextAlign.center : TextAlign.start,
            style: TextStyle(
              fontSize: 14,
              fontWeight: FontWeight.w600,
              color: p.ink,
            ),
          ),
        ],
      ),
    );
  }

  /// Перетаскиваемая граница панелей (B10 этап 2): ручка 8px, драг
  /// ведёт [splitRatio] в пределах 0.25–0.75. По концу драга —
  /// отложенная запись рабочего места.
  Widget _splitDivider(Palette p, double rowWidth) {
    return SizedBox(
      width: 8,
      child: GestureDetector(
        key: const ValueKey('split-divider'),
        behavior: HitTestBehavior.opaque,
        onHorizontalDragUpdate: (d) {
          if (rowWidth <= 0) return;
          setState(() {
            splitRatio = ((splitRatio * rowWidth + d.delta.dx) / rowWidth)
                .clamp(0.25, 0.75)
                .toDouble();
          });
        },
        onHorizontalDragEnd: (_) {
          // Пользователь выбирал отношение сам — пресеты его не трогают.
          _ratioTouched = true;
          _scheduleWorkspaceSave();
        },
        child: MouseRegion(
          cursor: SystemMouseCursors.resizeLeftRight,
          child: Center(child: Container(width: 1.5, color: p.edge)),
        ),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    return CallbackShortcuts(
      // ← → на клавиатуре листают главы (как свайпы на телефоне).
      bindings: {
        const SingleActivator(LogicalKeyboardKey.arrowRight): () => pane._go(1),
        const SingleActivator(LogicalKeyboardKey.arrowLeft): () => pane._go(-1),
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
            // Панечно-волатильное состояние — в контроллерах (B10
            // этап 1): текст главы и хром перестраиваются их
            // нотификацией; экранное setState остаётся хрому и стеку.
            // В режиме «две панели» перестройка любой панели (в т.ч.
            // пассивной — синхронизацией или догрузкой главы) тоже
            // обновляет экран.
            child: ListenableBuilder(
              listenable: Listenable.merge(panes),
              builder: (context, _) {
                final p = context.palette;
                final wide = MediaQuery.of(context).size.width >= 700;
                final group = kBookGroup[pane._code] ?? BookGroup.torah;
                final color = groupColor(group, appThemeOf(context));
                final ch = pane._module?.chapter(pane._code, pane._ch);
                final notes = ch == null
                    ? <({int verse, NoteSpanDoc note})>[]
                    : pane._notesOf(ch);

                return _overlayScreen() ??
                    Scaffold(
                      // Боковая панель сносок — снаружи Stack: верхний бар
                      // перекрывает только колонку текста, заголовок панели
                      // виден всегда (десктоп/веб).
                      body: Row(
                        children: [
                          Expanded(
                            child: Stack(
                              children: [
                                // Лента панелей: одна — прежняя раскладка,
                                // две — с границей [splitRatio] (B10 этап 2).
                                _panesRow(p, wide),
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
                                      duration: const Duration(
                                        milliseconds: 250,
                                      ),
                                      curve: Curves.easeOut,
                                      child: AnimatedOpacity(
                                        opacity: _barVisN.value ? 1.0 : 0.0,
                                        duration: const Duration(
                                          milliseconds: 250,
                                        ),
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
                                        duration: const Duration(
                                          milliseconds: 250,
                                        ),
                                        curve: Curves.easeOut,
                                        child: AnimatedOpacity(
                                          opacity: _barVisN.value ? 1.0 : 0.0,
                                          duration: const Duration(
                                            milliseconds: 250,
                                          ),
                                          child: _controlBar(
                                            p,
                                            color,
                                            wide: wide,
                                          ),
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
                                              opacity: _barVisN.value
                                                  ? 1.0
                                                  : 0.0,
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
                                              opacity: _barVisN.value
                                                  ? 1.0
                                                  : 0.0,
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
                                    builder: (_, visible, _) =>
                                        AnimatedPositioned(
                                          duration: const Duration(
                                            milliseconds: 200,
                                          ),
                                          curve: Curves.easeOut,
                                          left: 12,
                                          right: 12,
                                          bottom: (visible && !wide)
                                              ? MediaQuery.of(context)
                                                        .padding
                                                        .bottom +
                                                    64
                                              : MediaQuery.of(context)
                                                        .padding
                                                        .bottom +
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
                                              selectedVerse:
                                                  pane._selectedVerse,
                                              // Контроллер — поле состояния:
                                              // создание здесь сбрасывало
                                              // скролл панели при каждой
                                              // пересборке (BUGS 18.10.2026).
                                              controller: _notesCtrl,
                                              onRef: pane._goToRef,
                                              variants:
                                                  ch?.variants ?? const [],
                                              openModule: pane._moduleId,
                                              fromVrs:
                                                  pane._module?.versification ??
                                                  '',
                                              onOpenModule: pane._goToRefModule,
                                              panelLoader: pane._panelLoader(
                                                pane._ch,
                                              ),
                                              metaLoader: pane._metaLoader(
                                                pane._ch,
                                              ),
                                            ),
                                          ),
                                        ],
                                      ),
                                    )
                                  : const SizedBox.shrink(),
                            ),
                        ],
                      ),
                    );
              },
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
        moduleId: pane._moduleId,
        book: pane._code,
        chapter: pane._ch,
        pane: {'screen': name, ...extra},
      ),
    );
    // Чтение вслух не глушим: поиск/история при звучащей главе —
    // нормальный сценарий (экран — не смена места чтения).
    setState(() {});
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
        pane: pane._paneSnapshot(),
      );
      workspace.go(l);
      _applyLocation(l);
    }

    return switch (loc.pane['screen']) {
      'history' => HistoryScreen(
        onBack: _stackBack,
        onOpenVerse: openVerse,
        // «Все вхождения» из карточки Стронга: на экран поиска —
        // обратный поиск по тонкому индексу (ADR 0032; 18.10.2026).
        onFindStrongVerses: (s) => _openScreen('search', {
          'module': pane._moduleId,
          'q': s,
          'origField': 'strong',
          'origValue': s,
        }),
      ),
      'search' => SearchScreen(
        moduleId: loc.pane['module'] as String? ?? pane._moduleId,
        initialBook: loc.pane['book'] as String? ?? pane._code,
        initialQuery: loc.pane['q'] as String?,
        initialOrigField: loc.pane['origField'] as String?,
        initialOrigValue: loc.pane['origValue'] as String?,
        onBack: _stackBack,
        onOpenVerse: openVerse,
      ),
      'compare' => VerseCompareScreen(
        bookCode: loc.pane['book'] as String? ?? pane._code,
        chapter: loc.pane['ch'] as int? ?? pane._ch,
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
    if (widget.openedFromGrid && pane._code == widget.bookCode) {
      Navigator.of(context).maybePop();
    } else {
      Navigator.of(context)
          .pushReplacement(fastRoute(ChapterGridScreen(bookCode: pane._code)));
    }
  });
}
