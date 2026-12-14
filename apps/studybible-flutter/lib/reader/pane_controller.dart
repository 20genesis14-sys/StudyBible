part of '../screens/reading_screen.dart';

typedef _VersePosition = ({int chapter, int verse});

/// Контроллер панели чтения (B10 этап 1, ADR 0014): панечно-волатильное
/// состояние — позиция, записи пользователя, кэши рендера, скролл —
/// покидает `_ReadingScreenState`; рендер следует за контроллером.
///
/// Живёт в одной библиотеке с экраном (part): приватные имена частей
/// доступны как раньше,ownership меняется, имена сохраняются.
/// Экранное (не панечное) состояние — TTS-сервис, хром на нотифаерах,
/// стек рабочего места — остаётся на `_ReadingScreenState`; что нужно
/// контроллеру из экранного, входит через хуки конструктора
/// (`applyLocation`, `ttsVerseOf`, `onSelectVerse`…).
class ReaderPaneController extends ChangeNotifier {
  ReaderPaneController({
    required this.index,
    required this.isAlive,
    required int? initialVerse,
    required String bookCode,
    required int chapter,
    String? moduleId,
    required this.applyLocation,
    required this.openScreen,
    required this.ttsVerseOf,
    required this.ttsWordOf,
    required this.ttsWordN,
    required this.cancelTtsResume,
    required this.resumeTtsAfterNavigation,
    required this.onSelectVerse,
    required this.onOpenNotes,
    this.linkGroup = 'main',
    this.snapshotExtra = _noSnapshotExtra,
  }) : _code = bookCode,
       _ch = chapter,
       _moduleId = moduleId ?? mainModuleId(),
       _seekTarget = initialVerse == null
           ? null
           : (chapter: chapter, verse: initialVerse);

  /// Пустая надстройка снимка — значение по умолчанию: снимок остаётся
  /// прежним в одной панели.
  static Map<String, Object?> _noSnapshotExtra() => const {};

  /// Индекс панели на экране: 0 — единственная/левая, 1 — правая в
  /// режиме «две панели» (B10 этап 2). Замыкается фабрикой экрана
  /// в хуки, чтобы переходы и тапы приходили в свою панель.
  final int index;

  /// Группа связи панелей (B10 этап 2): 'main' — связанные панели
  /// ходят за навигацией друг друга (взаимная синхронизация); ''
  /// — отвязанная панель живёт своей позицией.
  String linkGroup;

  /// Экранная надстройка снимка панели (B10 этап 2): режим «две
  /// панели» ('split'), отношение сторон ('ratio') и позиция
  /// пассивной панели ('other') едут в снимке стека вместе с
  /// панечными ключами. Пишет экран, контроллер только подмешивает.
  final Map<String, Object?> Function() snapshotExtra;

  /// Проверка «экран жив» вместо `mounted`: контроллер о виджете не
  /// знает, асинхронные продолжения спрашивают хук (экран передаёт
  /// `() => mounted`).
  final bool Function() isAlive;

  /// Панель удалена (закрытие split): экран жив, а контроллеру
  /// уведомлять больше нельзя — находка 4 ревью B10-2.
  bool _disposed = false;

  bool get _alive => isAlive() && !_disposed;

  /// Current destination. Loading may resume it, never restore an older seed.
  _VersePosition? _seekTarget;

  /// Хук экранного уровня: единый переход на позицию стека
  /// (`_applyLocation`) — стек рабочего места остаётся на экране.
  final void Function(Location loc, [String? banner]) applyLocation;

  /// Хук экранного уровня: открыть встроенный экран рабочего места
  /// (Поиск/История/«Все переводы»).
  final void Function(String name, [Map<String, Object?> extra]) openScreen;

  /// Хук: читаемый вслух стих — TTS-сервис остаётся на экране.
  final int? Function() ttsVerseOf;

  /// Хук: текущее слово чтения вслух — TTS-сервис остаётся на экране.
  final WordMark? Function() ttsWordOf;

  /// Нотифаер слова чтения вслух (ADR 0030): им владеет экран,
  /// динамические строки панели на него подписываются.
  final ValueNotifier<WordMark?> ttsWordN;

  /// Хук: погасить отложенное возобновление чтения вслух.
  final void Function() cancelTtsResume;

  /// Хук: возобновить чтение вслух после догрузки главы.
  final void Function([ModuleDoc? doc]) resumeTtsAfterNavigation;

  /// Хук: тап по стиху (меню действий — экранное, панель сносок —
  /// хром на нотифаере экрана).
  final void Function(int v, [int? chCtx]) onSelectVerse;

  /// Хук: открыть панель сносок (владелец — экран).
  final void Function() onOpenNotes;

  /// Текущая раскладка ADR 0014: одна панель чтения.
  /// Дальнейшие шаги рефакторинга передают её в ReaderPane.
  /// Имя не `workspace` — не затеняет глобальный синглтон позиций.
  final WorkspaceConfig layout = WorkspaceConfig.singleReader();

  final Map<String, ModuleDoc> _mods = {};
  String _moduleId;
  String _code;
  int _ch;

  /// Строчное сравнение: под каждым стихом основного перевода —
  /// тот же стих второго перевода (макет будущего подстрочника).
  bool _interleaved = false;
  int? _selectedVerse;

  /// Позиция последнего тапа по тексту — якорь всплывающего
  /// меню стиха (меню открывается рядом с местом нажатия).
  Offset _lastTapPos = Offset.zero;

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
    if (explicit != null &&
        explicit != _moduleId &&
        installedBibleModules.containsKey(explicit)) {
      return explicit;
    }
    for (final id in installedBibleModules.keys) {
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

  /// Кэши конверсии версификаций по каждому модулю сравнения:
  /// targetId -> карта «стих основного -> координаты в target»
  /// (вопрос 8). null-значение — одинаковые версификации или ещё
  /// не посчитано (тогда используется тот же номер — короткий путь).
  final Map<String, Map<int, List<CvPoint>>?> _convs = {};

  /// Ключи кэшей конверсии: targetId -> 'книга:глава:основной->target'.
  final Map<String, String> _convKeys = {};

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

  /// Текст последнего выделения в SelectionArea — для меню действий
  /// со стихами (копируется текстом с номерами стихов).
  String? _selectedText;

  /// Приёмник recognizer'ов текущей строящейся строки (ReaderLine):
  /// `_tap`/`_longPress` кладут их только сюда — владение строковое,
  /// никаких покадровых ротаций и наборов панели (редизайн ADR 0030).
  /// Вне строки — null: assert в `_tap` показывает в debug каждое
  /// пропущенное место построения спанов.
  _ReaderLineState? _recSink;

  Map<String, LexiconEntry>? _lex;

  /// Кэш построенных строк главы (ADR 0030): строки стихов (`L:`),
  /// блоки абзацев (`B:`), строки сравнения (`I:`), вторые строки
  /// (`S:`) и подстрочник (`P:`). Инвалидируется сменой сигнатуры
  /// `_lineSig` (глава, модули, настройки отображения, палитра,
  /// словарь, конверсии) и перечиткой записей пользователя.
  final ChapterLineCache _chapterCache = ChapterLineCache();
  String _lineSig = '';

  /// Отдельный кэш рецептов peek-страниц листания: старт свайпа не
  /// сбрасывает кэш основной панели (защита от рывка), записи peek
  /// не вытесняют строки живой главы. Очищается при завершении
  /// свайпа и смене своей сигнатуры.
  final ChapterLineCache _peekCache = ChapterLineCache(128);
  String _peekSig = '';

  /// Сигнатура peek-кэша: как у основного, но книга/глава — цели
  /// свайпа (не текущей панели). Peek недолговечен, сигнатура —
  /// страховка от смешения рецептов при смене направления drag.
  void _syncPeekCache(Palette p, String code, int chapter) {
      final sig = [
      code,
        chapter,
        _moduleId,
        settings.fontScale,
        settings.fontWeightStep,
        _study,
        settings.layoutMode.index,
        settings.interlinearMode.index,
        settings.layerStrongs,
        settings.layerFootnotes,
      settings.layerXrefs,
        settings.readingFont.index,
        _lex != null,
        Object.hash(p.ink, p.muted, p.accent, p.jesus),
      ].join('|');
      if (sig != _peekSig) {
        _peekCache.clear();
        _peekSig = sig;
    }
    }

    /// Свайп завершён: peek-страница размонтирована, её рецепты
    /// больше не нужны (следующий свайп — другая цель).
    void _clearPeekCache() {
      _peekCache.clear();
      _peekSig = '';
    }

  /// Список модулей строчного сравнения из снимка позиции стека
  /// (ADR 0019): перекрывает настройку на время позиции и не пишет её
  /// (раньше навигация переписывала глобальную настройку).
  String? _interleavedOverride;

  /// Поиск стиха в ленте книги уже идёт (ленивый ListView).
  bool _seeking = false;

  /// New navigation or a user gesture cancels older lazy-layout seeks.
  int _seekGen = 0;

  void _cancelVerseSeek() {
    _seekGen++;
    _seeking = false;
    _seekTarget = null;
  }

  /// Last known top verse: kept while the pane is hidden (compact layout)
  /// or its chapter is still loading, so restore and rejoin have an anchor.
  _VersePosition? _lastVisible;
  bool _hasPaneHeader = false;

  bool get _usesBookFeed =>
      settings.layoutMode == LayoutMode.book && !_interleaved && !_study;

  RenderBox? get _scrollViewport {
    if (!_scroll.hasClients || _scroll.positions.length != 1) return null;
    final view = _scroll.position.context.storageContext.findRenderObject();
    return view is RenderBox && view.hasSize && view.attached ? view : null;
  }

  /// Exact, measured content offset, never an estimate from chapter length.
  double? _keyScrollOffset(GlobalKey? key) {
    final view = _scrollViewport;
    final ro = key?.currentContext?.findRenderObject();
    if (view == null || ro is! RenderBox || !ro.attached || !ro.hasSize) {
      return null;
    }
    return _scroll.offset +
        view.globalToLocal(ro.localToGlobal(Offset.zero)).dy;
  }

  double? _verseScrollOffset(int verse, {int? chapter}) => _keyScrollOffset(
    _usesBookFeed
        ? _bookVerseKeys['${chapter ?? _ch}:$verse']
        : (chapter == null || chapter == _ch ? _blockKeys[verse] : null),
  );

  Iterable<(_VersePosition, GlobalKey)> get _anchors sync* {
    if (_usesBookFeed) {
      for (final e in _bookVerseKeys.entries) {
        final parts = e.key.split(':');
        yield (
          (chapter: int.parse(parts[0]), verse: int.parse(parts[1])),
          e.value,
        );
      }
    } else {
      for (final e in _blockKeys.entries) {
        yield ((chapter: _ch, verse: e.key), e.value);
      }
    }
  }

  bool _isTail(_VersePosition position) =>
      (!_usesBookFeed ||
          position.chapter == (_module?.bookByCode(_code)?.chapters ?? _ch)) &&
      !_anchors.any(
        (e) =>
            e.$1.chapter > position.chapter ||
            (e.$1.chapter == position.chapter && e.$1.verse > position.verse),
      );

  ({double top, double height}) get _readingBand {
    final view = _scrollViewport;
    if (view == null) return (top: 0, height: 0);
    final context = _scroll.position.context.storageContext;
    final media = MediaQuery.of(context);
    final height = _scroll.position.viewportDimension;
    final top = (media.padding.top + 56 - view.localToGlobal(Offset.zero).dy)
        .clamp(0.0, height)
        .toDouble();
    final bottom = media.size.width < 700 ? _bottomClear(context) : 0.0;
    return (
      top: top,
      height: (height - top - bottom).clamp(0.0, height).toDouble(),
    );
  }

  double get _readingLine {
    final band = _readingBand;
    return band.top + band.height * 0.15;
  }

  double? _localMarkerY(BuildContext context) {
    final view = _scrollViewport;
    final ro = context.findRenderObject();
    if (view == null || ro is! RenderBox || !ro.attached || !ro.hasSize) {
      return null;
    }
    return view.globalToLocal(ro.localToGlobal(Offset.zero)).dy;
  }

  /// Progress between the rendered verse markers around the reading line.
  /// Several verse numbers can share one text line: skip zero-height spans.
  ({_VersePosition start, _VersePosition? next, double fraction, bool tail})?
  _scrollAnchor() {
    if (_scrollViewport == null) return null;
    final offsets = <({_VersePosition position, double offset})>[];
    for (final (position, key) in _anchors) {
      final offset = _keyScrollOffset(key);
      if (offset != null) offsets.add((position: position, offset: offset));
    }
    if (offsets.isEmpty) return null;
    offsets.sort((a, b) {
      final order = a.offset.compareTo(b.offset);
      if (order != 0) return order;
      final chapter = a.position.chapter.compareTo(b.position.chapter);
      return chapter != 0
          ? chapter
          : a.position.verse.compareTo(b.position.verse);
    });
    final probe = _scroll.offset + _readingLine;
    var start = offsets.first;
    for (final anchor in offsets) {
      if (anchor.offset > probe) break;
      start = anchor;
    }
    ({_VersePosition position, double offset})? end;
    for (final anchor in offsets) {
      if ((anchor.position.chapter > start.position.chapter ||
              (anchor.position.chapter == start.position.chapter &&
                  anchor.position.verse > start.position.verse)) &&
          anchor.offset > start.offset + 0.5) {
        end = anchor;
        break;
      }
    }
    final tail = end == null && _isTail(start.position);
    final finish =
        end?.offset ??
        (tail ? _scroll.position.maxScrollExtent + _readingLine : start.offset);
    return (
      start: start.position,
      next: end?.position,
      fraction: finish <= start.offset
          ? 0.0
          : (probe - start.offset) / (finish - start.offset),
      tail: tail,
    );
  }

  /// Verse at the reading line, or the saved anchor while hidden/loading.
  int? _visibleVerse() {
    return _visiblePosition()?.verse;
  }

  _VersePosition? _visiblePosition() {
    final anchor = _scrollAnchor();
    if (anchor != null) _lastVisible = anchor.start;
    return _lastVisible;
  }

  /// Pinch-zoom основного текста (fontScale): отслеживаемые пальцы,
  /// дистанция и масштаб на старте щипка; _pinching — жест двумя
  /// пальцами реально начался (сохранять настройку по концу).
  final Map<int, Offset> _pinchPtrs = {};
  double _pinchDist0 = 0;
  double _pinchFont = 1.0;
  bool _pinching = false;

  ModuleDoc? get _module => _mods[_moduleId];

  /// Снимок состояния панели для записи стека (ADR 0019):
  /// «назад» восстанавливает строчное сравнение и его перевод;
  /// поверх — экранная надстройка режима «две панели» (B10 этап 2).
  Map<String, Object?> _paneSnapshot() => {
    'interleaved': _interleaved,
    'cmp': _compareModuleId,
    'cmps': _interleavedOverride ?? settings.interleavedModules,
    ...snapshotExtra(),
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

  /// Перестроение панели: панечно-волатильные поля меняют напрямую,
  /// затем зовут [rebuild] (бывший `_rebuild(fn)` — мутации в замыкании
  /// упразднены). [fn] оставлен для совместимости сигнатуры и
  /// выполняется перед нотификацией.
  void rebuild([VoidCallback? fn]) {
    if (fn != null) fn();
    _syncChapterPin();
    notifyListeners();
  }

  /// Закреплённая активная глава: (модуль, книга, глава) — то, что
  /// панель показывает прямо сейчас. Вытеснение LRU глав такие ключи
  /// не трогает (живая блокировка вытеснения, DECISIONS 14.12.2026);
  /// поддержка — здесь, в точке-воротах всех пересборок: смена
  /// позиции, догрузка модуля, смена перевода проходят через rebuild.
  (ModuleDoc, String, int)? _chapterPin;

  void _syncChapterPin() {
    final prev = _chapterPin;
    final curMod = _mods[_moduleId];
    if (prev != null &&
        (curMod == null || prev.$1 != curMod || prev.$2 != _code || prev.$3 != _ch)) {
      // Модуль храним в самой записи: при смене перевода старый
      // экземпляр может уйти из _mods раньше снятия закрепления.
      prev.$1.unpinChapter(prev.$2, prev.$3);
      _chapterPin = null;
    }
    if (_chapterPin == null && curMod != null) {
      curMod.pinChapter(_code, _ch);
      _chapterPin = (curMod, _code, _ch);
    }
  }

  /// Единый отступ контента под плавающей верхней панелью:
  /// строка состояния + прогресс (2) + ряд кнопок (~48) + зазор.
  double _topClear(BuildContext context) =>
      _hasPaneHeader ? 0 : MediaQuery.of(context).padding.top + 56;

  /// Отступ контента над нижней панелью кнопок (узкий экран).
  double _bottomClear(BuildContext context) =>
      MediaQuery.of(context).padding.bottom + 62;

  @override
  void dispose() {
    _disposed = true;
    _scroll.dispose();
      final pin = _chapterPin;
      if (pin != null) {
        pin.$1.unpinChapter(pin.$2, pin.$3);
        _chapterPin = null;
      }
      super.dispose();
    }
}
