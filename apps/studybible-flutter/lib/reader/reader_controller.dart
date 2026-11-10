part of '../screens/reading_screen.dart';

/// Действия панели чтения с записями пользователя. После B10 этап 1
/// (ADR 0014) методы работают с [ReaderPaneController]; `BuildContext`
/// у методов с диалогами приходит параметром, вместо `mounted` —
/// проверка `_alive`.
extension _ReaderController on ReaderPaneController {
  String _verseText(int v) => _verseRaw(v).trim();

  /// Плоский текст стиха без тримма — к нему привязаны смещения
  /// частичных выделений (frag-селекторы, схема 4).
  String _verseRaw(int v) {
    final ch = _module?.chapter(_code, _ch);
    if (ch == null) return '';
    final buf = StringBuffer();
    var inside = false;
    for (final b in ch.blocks) {
      for (final s in b.spans) {
        if (s is VerseSpanDoc) {
          inside = s.verse == v;
        } else if (inside && s is TextSpanDoc) {
          buf.write(s.text);
        }
      }
    }
    return buf.toString();
  }

  /// Запись целостишового выделения стиха (frag пуст), если есть.
  UserEntry? _wholeHl(int v) {
    for (final e in _highlights[v] ?? const <UserEntry>[]) {
      if (e.frag.isEmpty) return e;
    }
    return null;
  }

  String _refOf(int v) => '${_titleOf(_code)} $_ch:$v';

  /// Закладка на стих (kind=mark в UserData): ставится и снимается
  /// повторным действием.
  Future<void> _toggleMark(int v) async {
    final existing = _verseMarks[v];
    if (existing != null) {
      await bridgeEntryRemove(existing.id);
    } else {
      final txt = _verseText(v);
      await bridgeEntryAdd(
        kind: 'mark',
        module: _moduleId,
        book: _code,
        chapter: _ch,
        verse: v,
        text: '',
        context: txt.substring(0, txt.length.clamp(0, 40)),
      );
    }
    // Мутация извещает шину (B8): перечитку делает подписчик-ридер.
    userDataBus.changed(module: _moduleId, book: _code, chapter: _ch);
  }

  /// Диалог тегов стиха (kind=tag, text — имена через запятую,
  /// одна запись на стих; пустой список — записи нет).
  Future<void> _editTags(BuildContext context, int v) async {
    final existing = _tagEntries[v];
    final text = await showDialog<String>(
      context: context,
      builder: (_) =>
          TagsDialog(ref: _refOf(v), initial: _tagsOf(v).join(', ')),
    );
    if (text == null) return;
    final cleaned = [
      for (final t in text.split(','))
        if (t.trim().isNotEmpty) t.trim(),
    ].join(',');
    if (existing != null) {
      if (cleaned.isEmpty) {
        await bridgeEntryRemove(existing.id);
      } else {
        await bridgeEntryUpdate(existing.id, cleaned);
      }
    } else if (cleaned.isNotEmpty) {
      final txt = _verseText(v);
      await bridgeEntryAdd(
        kind: 'tag',
        module: _moduleId,
        book: _code,
        chapter: _ch,
        verse: v,
        text: cleaned,
        context: txt.substring(0, txt.length.clamp(0, 40)),
      );
    }
    // Мутация извещает шину (B8).
    userDataBus.changed(module: _moduleId, book: _code, chapter: _ch);
  }

  /// Выделить/снять выделение стиха (kind=hl в UserData);
  /// имя цвета хранится в `text` записи ('yellow' — старые записи).
  /// Выбор цвета на стихе — целостишовое выделение: все его
  /// записи hl (в т.ч. куски) заменяются одной целой.
  Future<void> _setHighlight(int v, String color) async {
    for (final existing in _highlights[v] ?? const <UserEntry>[]) {
      await bridgeEntryRemove(existing.id);
    }
    if (color != 'remove') {
      await bridgeEntryAdd(
        kind: 'hl',
        module: _moduleId,
        book: _code,
        chapter: _ch,
        verse: v,
        text: color,
        context: _verseText(v).substring(0, _verseText(v).length.clamp(0, 40)),
      );
    }
    // Мутация извещает шину (B8).
    userDataBus.changed(module: _moduleId, book: _code, chapter: _ch);
  }

  /// Меню цвета выделения стиха: тап по «Выделить» открывает выбор
  /// цвета; у уже выделенного стиха — галочка на текущем цвете и
  /// пункт «Убрать».
  Future<void> _chooseHighlight(BuildContext context, int v) async {
    final c = await _pickHighlightColor(
      context,
      current: _wholeHl(v)?.text ?? _highlights[v]?.firstOrNull?.text,
      removable: _highlights.containsKey(v),
    );
    if (c != null) await _setHighlight(v, c);
  }

  /// Заметка, привязанная к тому же frag-селектору, что и запись.
  UserEntry? _fragNoteOf(UserEntry hl) {
    for (final n in _fragNotes[hl.verse] ?? const <UserEntry>[]) {
      if (n.frag == hl.frag) return n;
    }
    return null;
  }

  /// Меню частичного выделения (тап по подсвеченным словам):
  /// цвет/заметка/снятие — только этой записи, стих не трогаем.
  Future<void> _fragMenu(BuildContext context, UserEntry entry) async {
    final note = _fragNoteOf(entry);
    final c = await _pickHighlightColor(
      context,
      current: entry.text,
      removable: true,
      note: true,
      hasNote: note != null,
    );
    if (c == null) return;
    if (c == 'note') {
      final v = entry.verse;
      if (!context.mounted) return;
      final action = await showDialog<String>(
        context: context,
        builder: (_) => NoteDialog(
          ref: _refOf(v),
          entry: note,
          tagEntry: _tagEntries[v],
          moduleId: _moduleId,
          book: _code,
          chapter: _ch,
          verse: v,
          contextText: _verseText(v)
              .substring(0, _verseText(v).length.clamp(0, 40)),
          frag: entry.frag,
          foreignCount: () async =>
              (await bridgeEntriesForeign(_moduleId, _code, _ch, v)).length,
        ),
      );
      if (action == 'foreign') {
        // Контекст жив, пока жив экран: после диалога страхуемся
        // mounted-проверкой (см. _copySelection — то же правило).
        if (context.mounted) unawaited(_showForeignEntries(context, v));
      }
      // save/delete: записи мутирует сам NoteDialog — извещение шине
      // (B8) отправляет он, ручная перечитка здесь не нужна.
      return;
    }
    if (c == 'remove') {
      // Пачка одного жеста (общий created + цвет) снимается целиком:
      // выделил 4–8 — убрал 4–8, а не по стиху.
      final batch = <UserEntry>[
        for (final l in _highlights.values)
          ...l.where(
            (e) =>
                e.created == entry.created &&
                e.text == entry.text &&
                e.module == entry.module,
          ),
      ];
      for (final e in batch.isEmpty ? [entry] : batch) {
        await bridgeEntryRemove(e.id);
      }
    } else {
      // Перекраска: имя цвета живёт в `text` записи.
      await bridgeEntryUpdate(entry.id, c);
    }
    // Пачка снятий/перекраска — одно извещение шины (B8).
    userDataBus.changed(module: _moduleId, book: _code, chapter: _ch);
  }

  /// Диалог заметки к стиху: текст + вложения (картинки, аудио).
  /// Записью заведует сам диалог (вложениям нужен id записи
  /// сразу при добавлении файла, до «Сохранить»).
  Future<void> _editNote(BuildContext context, int v) async {
    final existing = _verseNotes[v];
    final action = await showDialog<String>(
      context: context,
      builder: (_) => NoteDialog(
        ref: _refOf(v),
        entry: existing,
        tagEntry: _tagEntries[v],
        moduleId: _moduleId,
        book: _code,
        chapter: _ch,
        verse: v,
        contextText: _verseText(v)
            .substring(0, _verseText(v).length.clamp(0, 40)),
        foreignCount: () async =>
            (await bridgeEntriesForeign(_moduleId, _code, _ch, v)).length,
      ),
    );
    if (action == 'foreign') {
      if (context.mounted) unawaited(_showForeignEntries(context, v));
    }
    // save/delete: записи мутирует сам NoteDialog — извещение шине
    // (B8) отправляет он, ручная перечитка здесь не нужна.
  }

  /// Список записей других переводов к стиху (в.12, этап А):
  /// тап открывает её стих в её модуле, для заметки — сразу окно записи.
  /// «Чужие» только по установленным модулям — фильтр внутри моста.
  Future<void> _showForeignEntries(BuildContext context, int v) async {
    final list = await bridgeEntriesForeign(_moduleId, _code, _ch, v);
    if (!context.mounted || list.isEmpty) return;
    final p = context.palette;
    final e = await showDialog<UserEntry>(
      context: context,
      builder: (ctx) => AlertDialog(
        title: Text(
          tr('Записи в других переводах', 'Entries in other translations'),
        ),
        content: SizedBox(
          width: 420,
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              for (final x in list)
                ListTile(
                  dense: true,
                  leading: Icon(
                    x.kind == 'note'
                        ? Icons.sticky_note_2_outlined
                        : (x.kind == 'mark'
                              ? Icons.bookmark_outline
                              : Icons.highlight_outlined),
                    size: 18,
                    color: p.accent,
                  ),
                  title: Text(
                    '${bookShort(x.book)} ${x.chapter}:${x.verse}'
                    ' — ${moduleName(x.module)}',
                    style: TextStyle(color: p.ink, fontSize: 14),
                  ),
                  subtitle: x.context.isEmpty
                      ? null
                      : Text(
                          x.context,
                          maxLines: 2,
                          overflow: TextOverflow.ellipsis,
                          style: TextStyle(color: p.muted, fontSize: 12),
                        ),
                  onTap: () => Navigator.of(ctx).pop(x),
                ),
            ],
          ),
        ),
        actions: [
          TextButton(
            onPressed: () => Navigator.of(ctx).pop(),
            child: Text(tr('Закрыть', 'Close')),
          ),
        ],
      ),
    );
    if (e == null || !context.mounted) return;
    // Переход на стих в её переводе — шаг стека рабочего места,
    // а не новый маршрут; «назад» вернёт сюда.
    final loc = Location.verse(
      moduleId: e.module,
      book: e.book,
      chapter: e.chapter,
      verse: e.verse,
      pane: _paneSnapshot(),
    );
    workspace.go(loc);
    applyLocation(loc);
    if (e.kind == 'note') {
      // Окно заметки поверх нового экрана — сама запись её редактирует.
      final tag = (await bridgeEntriesList('tag', module: e.module))
          .where(
            (t) =>
                t.book == e.book &&
                t.chapter == e.chapter &&
                t.verse == e.verse,
          )
          .firstOrNull;
      if (!context.mounted) return;
      await showDialog<String>(
        context: context,
        builder: (_) => NoteDialog(
          ref: '${bookShort(e.book)} ${e.chapter}:${e.verse}',
          entry: e,
          tagEntry: tag,
          moduleId: e.module,
          book: e.book,
          chapter: e.chapter,
          verse: e.verse,
          contextText: '',
        ),
      );
    }
  }

  Future<void> _copyVerse(BuildContext context, int v) async {
    await Clipboard.setData(
      ClipboardData(text: '${_refOf(v)} — ${_verseText(v)}'),
    );
    if (context.mounted) {
      ScaffoldMessenger.of(context).showSnackBar(
        SnackBar(content: Text(tr('Стих скопирован', 'Verse copied'))),
      );
    }
  }

  Future<void> _shareVerse(BuildContext context, int v) async {
    await Clipboard.setData(
      ClipboardData(
        text: '${_refOf(v)}\n${_verseText(v)}\n(${moduleName(_moduleId)})',
      ),
    );
    if (context.mounted) {
      ScaffoldMessenger.of(context).showSnackBar(
        SnackBar(
          content: Text(
            tr('Текст скопирован для отправки', 'Text copied for sharing'),
          ),
        ),
      );
    }
  }

  /// Прокрутить follower пропорционально leader (оба направления
  /// прикрыты флагом от зацикливания). Синхронизация плавная:
  /// короткая анимация вместо jumpTo — вторая колонка «тянется»
  /// за первой, а не дёргается рывками.
  void _syncScroll(ScrollController leader, ScrollController follower) {
    if (!_compare || _syncingScroll) return;
    if (!leader.hasClients || !follower.hasClients) return;
    // Кадр перестройки режима: контроллер может быть у двух Scrollable.
    if (leader.positions.length != 1 || follower.positions.length != 1) return;
    final max = leader.position.maxScrollExtent;
    final fmax = follower.position.maxScrollExtent;
    if (max <= 0 || fmax <= 0) return;
    final target = (leader.offset / max * fmax).clamp(0.0, fmax);
    if ((follower.offset - target).abs() < 2) return;
    _syncingScroll = true;
    follower
        .animateTo(
          target,
          duration: const Duration(milliseconds: 90),
          curve: Curves.linear,
        )
        .whenComplete(() => _syncingScroll = false);
  }

  /// Перечитать выделения и заметки текущей главы из userdata.db
  /// одним индексным запросом `entries_chapter`.
  Future<void> _loadVerseEntries() async {
    final all = await bridgeEntriesChapter(_moduleId, _code, _ch);
    if (!_alive) return;
    // Записи пользователя запечены в строки главы — кэш больше не
    // актуален (ADR 0030).
    _chapterCache.clear();
    _highlights.clear();
    _verseNotes.clear();
    _fragNotes.clear();
    _verseMarks.clear();
    _tagEntries.clear();
    for (final e in all) {
      switch (e.kind) {
        case 'hl':
          _highlights.putIfAbsent(e.verse, () => []).add(e);
        case 'note':
          if (e.frag.isEmpty) {
            _verseNotes[e.verse] = e;
          } else {
            _fragNotes.putIfAbsent(e.verse, () => []).add(e);
          }
        case 'mark':
          if (!e.text.startsWith('hist')) {
            _verseMarks[e.verse] = e;
          }
        case 'tag':
          _tagEntries[e.verse] = e;
      }
    }
    rebuild();
    // Частичные выделения: разрешаем frag-селекторы в смещения
    // плоского текста стиха (ядро, find_frag); смещения — в
    // не-trimmed тексте, frag строился по trimmed — поэтому
    // прибавляем ведущие пробелы.
    _hlFrags.clear();
    for (final e in _highlights.entries) {
      for (final rec in e.value) {
        if (rec.frag.isEmpty) continue;
        final raw = _verseRaw(e.key);
        final lead = raw.length - raw.trimLeft().length;
        final ranges = await bridgeFragRanges(raw.trim(), rec.frag);
        if (ranges.isEmpty) continue;
        _hlFrags
            .putIfAbsent(e.key, () => [])
            .addAll(
              ranges.map((r) => (rec: rec, s: r.s + lead, e: r.e + lead)),
            );
      }
    }
    if (_alive) rebuild();
  }

  /// Теги стиха (список по запятой из одной tag-записи).
  List<String> _tagsOf(int v) {
    final e = _tagEntries[v];
    if (e == null) return const [];
    return [
      for (final t in e.text.split(','))
        if (t.trim().isNotEmpty) t.trim(),
    ];
  }

  Future<void> _load(String id) async {
    final code = _code;
    final chapter = _ch;
    ModuleDoc m;
    try {
      m = await loadModule(id);
    } catch (e, st) {
      // Модуль в списке, но недоступен (на web — нет .sb в бандле):
      // строки сравнения остаются «…», приложение живёт; провал —
      // в журнале («Диагностика» в настройках).
      errorLog.logError('reader.module.$id', e, st);
      // Основной модуль не загрузился — зависшее возобновление
      // чтения вслух гасим, иначе мини-плеер останется висеть.
      if (id == _moduleId) cancelTtsResume();
      return;
    }
    if (!_alive) return;
    // Для .sb-модулей глава подгружается лениво через мост.
    await m.ensureChapter(code, chapter);
    // Возобновление чтения вслух — до кадра с новым модулем: если
    // поле погасилось (очередь пуста), плеер скроется этим же кадром,
    // без зависшего пустого мини-плеера.
    final current = id == _moduleId && code == _code && chapter == _ch;
    if (current && _alive) resumeTtsAfterNavigation(m);
    if (_alive) {
      _mods[id] = m;
      rebuild();
    }
    _prefetchNotes(m);
    if (current && _alive) _resumeVerseSeek();
  }

  /// Подгрузить текущую главу для модуля и перерисоваться.
  void _ensureChapter(ModuleDoc m, String code, int ch) {
    m.ensureChapter(code, ch).then((_) {
      if (_alive) rebuild();
      if (code == _code && ch == _ch) _prefetchNotes(m);
      // Глава основного модуля догрузилась — возможно, ждёт
      // возобновление чтения вслух (переход при игре).
      if (m.id == _moduleId && code == _code && ch == _ch) {
        resumeTtsAfterNavigation(m);
        _resumeVerseSeek();
      }
    });
  }

  /// Фоновый прогрев сносок открытой главы (только основного
  /// модуля): пока пользователь читает, тексты параллельных мест
  /// уже лежат в кэше — карточка открывается без лага.
  void _prefetchNotes(ModuleDoc m) {
    if (m.id != _moduleId) return;
    final ch = m.chapter(_code, _ch);
    if (ch != null) {
      prefetchChapterNotes(ch, fromVrs: m.versification, openModule: m.id);
    }
  }

  // ---------- прокрутка к стиху ----------

  void _scrollToVerse(int? v, {int? chapter}) {
    _cancelVerseSeek();
    _seekTarget = v == null ? null : (chapter: chapter ?? _ch, verse: v);
    _resumeVerseSeek();
  }

  void _resumeVerseSeek() {
    final v = _seekTarget;
    if (v == null) return;
    final gen = _seekGen;
    final location = (_moduleId, _code, _ch);
    WidgetsBinding.instance.addPostFrameCallback((_) {
      if (!_alive ||
          gen != _seekGen ||
          _seeking ||
          location != (_moduleId, _code, _ch)) {
        return;
      }
      if (_usesBookFeed) {
        // Лента книги ленивая — всегда через итеративный поиск,
        // даже если якорь уже построен (главы-заглушки сдвигают его).
        _seekVerseBook(_code, v.chapter, v.verse, generation: gen);
        return;
      }
      // Лента главы ленивая (вариант 1): якоря стихов вне экрана
      // не построены — ищем итеративно по индексу элемента.
      _seekVerseChapter(v.verse, generation: gen);
    });
  }

  /// Итеративная прокрутка к стиху в ленивой ленте главы.
  /// До построения якоря прыгаем по оценке: доля ленты по индексу
  /// строки, затем шаги на «стихов-на-экране» от ближайшего живого
  /// якоря. Когда якорь появился — точный jumpTo к его позиции.
  Future<void> _seekVerseChapter(int v, {int? generation}) async {
    final gen = generation ?? ++_seekGen;
    _seeking = true;
    try {
      var lastTarget = -1.0;
      var sameTarget = 0;
      for (var i = 0; i < 40 && _alive && gen == _seekGen; i++) {
        // Кадр заказываем сами — на статичном экране кадров нет,
        // а нам нужно, чтобы лента достроила элементы (см.
        // _seekVerseBook — та же причина).
        final frame = Completer<void>();
        WidgetsBinding.instance.scheduleFrameCallback((_) {
          WidgetsBinding.instance.addPostFrameCallback((_) => frame.complete());
        });
        await frame.future.timeout(
          const Duration(milliseconds: 400),
          onTimeout: () {},
        );
        if (!_alive || gen != _seekGen || !_scroll.hasClients) return;
        final pos = _scroll.position;
        final ctx = _blockKeys[v]?.currentContext;
        if (ctx != null && ctx.mounted) {
          final y = _localMarkerY(ctx);
          if (y == null) return;
          // Комфортная зона 10–60% высоты — как в _seekVerseBook.
          final band = _readingBand;
          if (y >= band.top + band.height * 0.10 &&
              y <= band.top + band.height * 0.6) {
            if (gen == _seekGen) _seekTarget = null;
            return;
          }
          final target = (pos.pixels + y - _readingLine).clamp(
            0.0,
            pos.maxScrollExtent,
          );
          // Near a chapter edge the clamped jump cannot move further.
          if ((target - pos.pixels).abs() < 1) {
            if (gen == _seekGen) _seekTarget = null;
            return;
          }
          pos.jumpTo(target);
          continue;
        }
        // Якоря нет: находим край построенного диапазона стихов.
        var lo = 1 << 30;
        var hi = -1;
        for (final e in _blockKeys.entries) {
          final k = e.key;
          if (e.value.currentContext == null) continue;
          if (k < lo) lo = k;
          if (k > hi) hi = k;
        }
        final idx = _verseItemIndex[v];
        if (idx == null) return;
        double target;
        if (hi < 0) {
          // Живых якорей нет — прыжок к доле ленты по индексу
          // (+1 — заголовок главы первым элементом).
          target =
              pos.maxScrollExtent *
              (idx + 1) /
              (_itemsTotal <= 0 ? 1 : _itemsTotal);
        } else {
          // Стихов на экране ≈ размах построенных якорей.
          final perScreen = hi - lo + 1;
          if (v > hi) {
            target =
                pos.pixels +
                pos.viewportDimension * ((v - hi) / perScreen + 0.5);
          } else if (v < lo) {
            target =
                pos.pixels -
                pos.viewportDimension * ((lo - v) / perScreen + 0.5);
          } else {
            // Якорь в построенном диапазоне, но контекста нет —
            // дальше некуда (стих без маркера не кликабелен).
            return;
          }
        }
        target = target.clamp(0.0, pos.maxScrollExtent);
        if ((target - lastTarget).abs() < 1) {
          if (++sameTarget >= 4) return;
        } else {
          sameTarget = 0;
        }
        lastTarget = target;
        pos.jumpTo(target);
      }
    } finally {
      if (gen == _seekGen) _seeking = false;
    }
  }

  /// Итеративная прокрутка к стиху в ленте книги. Главы строятся
  /// лениво и сначала висят низкими заглушками: якорь целевого стиха
  /// может появиться рано, но «уплыть» вниз, когда главы выше
  /// подгрузятся и раздвинут ленту. Поэтому цикл: пока якоря нет —
  /// прыгаем по оценке высоты главы; когда появился — следим за
  /// стабильностью его экранной позиции и докручиваем, пока лента
  /// не устоится (пара кадров без сдвига).
  Future<void> _seekVerseBook(
    String code,
    int ch,
    int v, {
    int? generation,
  }) async {
    final gen = generation ?? ++_seekGen;
    _seeking = true;
    try {
      double? anchorY;
      var stable = 0;
      var lastEst = -1.0;
      var sameEst = 0;
      for (var i = 0; i < 40 && _alive && gen == _seekGen; i++) {
        // endOfFrame на статичном экране висит: кадр ждут, но
        // никто его не заказывает — прыжки меняют pixels в памяти,
        // а ListView не переразвёрстывается и главы не строятся.
        // Поэтому кадр заказываем сами — видимые главы достроятся,
        // ключи якорей оживут. Ждём дольше кадра: развёрстка ленты
        // тяжёлая и может не успеть к обычному таймауту.
        final frame = Completer<void>();
        WidgetsBinding.instance.scheduleFrameCallback((_) {
          WidgetsBinding.instance.addPostFrameCallback((_) => frame.complete());
        });
        await frame.future.timeout(
          const Duration(milliseconds: 400),
          onTimeout: () {},
        );
        if (!_alive || gen != _seekGen || !_scroll.hasClients) return;
        if (_code != code) return;
        final pos = _scroll.position;
        final ctx = _bookVerseKeys['$ch:$v']?.currentContext;
        if (ctx != null && ctx.mounted) {
          // Якорь построен и развёрнут. Его позиция ещё может плыть:
          // главы выше догружаются и раздвигают ленту — докручиваем,
          // пока экранная позиция не устоится (пара кадров без сдвига).
          final y = _localMarkerY(ctx);
          final band = _readingBand;
          // Комфортная зона 10–60% высоты: выше — якорь уплывает
          // под стеклянную панель, ниже — за нижнюю панель/экран.
          if (y == null ||
              y < band.top + band.height * 0.10 ||
              y > band.top + band.height * 0.6) {
            // ensureVisible здесь не срабатывает: его анимация
            // тикает по кадрам, а кадры во время догрузки ленты
            // редкие (~2 fps) — анимация замирает на старте.
            // Докручиваем напрямую: позиция якоря известна точно.
            final target = (pos.pixels + (y ?? 0) - _readingLine).clamp(
              0.0,
              pos.maxScrollExtent,
            );
            if (y != null && (target - pos.pixels).abs() < 1) {
              if (gen == _seekGen) _seekTarget = null;
              return;
            }
            pos.jumpTo(target);
          }
          if (y != null && anchorY != null && (y - anchorY).abs() < 1) {
            stable++;
            if (stable >= 2) {
              if (gen == _seekGen) _seekTarget = null;
              return; // позиция устоялась
            }
          } else {
            stable = 0;
          }
          anchorY = y;
          continue;
        }
        // Якоря нет: целевая глава не развёрнута (или не видна).
        // Прыгаем к её оценочной позиции: доля ленты по индексу главы.
        // Оценка абсолютная и сама точнеет по мере загрузки глав —
        // не накапливает ошибку как относительный шаг.
        var nearest = 0;
        for (final e in _bookVerseKeys.entries) {
          if (e.value.currentContext == null) continue;
          final c = int.tryParse(e.key.split(':').first) ?? 0;
          if (nearest == 0 || (c - ch).abs() < (nearest - ch).abs()) {
            nearest = c;
          }
        }
        if (nearest == ch) {
          // Глава развёрнута, а якоря стиха нет — дальше некуда.
          return;
        }
        final total = _module?.bookByCode(code)?.chapters ?? ch;
        double target;
        if (nearest != 0 && (ch - nearest).abs() <= 2) {
          // Целевая глава рядом: индексная оценка уже врёт
          // (главы неравномерны и пинг-понгят прыжки) — идём
          // экран за экраном, пока её якоря не оживут.
          // Jump past the measured edge of the live neighbouring chapter:
          // a long chapter otherwise costs one frame per viewport.
          final edges = <double>[
            for (final e in _bookVerseKeys.entries)
              if (e.value.currentContext != null &&
                  ((int.tryParse(e.key.split(':').first) ?? 0) - ch).sign ==
                      (nearest - ch).sign)
                ?_keyScrollOffset(e.value),
          ];
          if (ch > nearest) {
            target = math.max(
              pos.pixels + pos.viewportDimension,
              edges.isEmpty ? 0.0 : edges.reduce(math.max),
            );
          } else {
            target = math.min(
              pos.pixels - pos.viewportDimension,
              edges.isEmpty
                  ? double.infinity
                  : edges.reduce(math.min) - pos.viewportDimension,
            );
          }
        } else {
          // Далеко или живых глав нет: прыжок к оценочной
          // позиции — доля ленты по индексу главы. Оценка
          // абсолютная и точнеет по мере догрузки глав.
          target = pos.maxScrollExtent * (ch - 1) / (total <= 0 ? 1 : total);
        }
        target = target.clamp(0.0, pos.maxScrollExtent);
        if ((target - lastEst).abs() < 1) {
          sameEst++;
          if (sameEst >= 4) {
            return; // цель устоялась, якорь так и не появился
          }
        } else {
          sameEst = 0;
        }
        lastEst = target;
        // Шаг ограничен ~12 экранами за раз.
        final step = (target - pos.pixels).clamp(
          -pos.viewportDimension * 12,
          pos.viewportDimension * 12,
        );
        _scroll.jumpTo(pos.pixels + step);
      }
    } finally {
      if (gen == _seekGen) _seeking = false;
    }
  }

  // ---------- навигация по главам/книгам ----------

  String _titleOf(String code) =>
      _module?.bookByCode(code)?.title ?? bookShort(code);

  /// Название книги для верхней панели: полное имя, реальное
  /// переполнение обрабатывает Flexible + TextOverflow.ellipsis
  /// (искусственный лимит ~12 знаков был защитой от пилюли
  /// поиска — её давно нет).
  String _titleCapped() => _titleOf(_code);

  /// Цель перехода _go без побочек: (код книги, глава, баннер края
  /// книги) — null на краю канона. Та же цель у листания-подгляда.
  (String, int, String?)? _goTarget(int dir) {
    var code = _code;
    var ch = _ch + dir;
    // Порядок книг берём из модуля — так работают и неканонические,
    // которых нет в каталоге 66.
    final books = _module?.books ?? const <BookDoc>[];
    final midx = books.indexWhere((b) => b.code == code);
    // Режим «книга»: лента охватывает всю книгу — свайпы листают книги.
    if (settings.layoutMode == LayoutMode.book) {
      if (midx >= 0) {
        final bi = midx + dir;
        if (bi < 0 || bi >= books.length) return null;
        return (books[bi].code, 1, null);
      }
      final bi = bookIndexOf(code) + dir;
      if (bi < 0 || bi >= kCatalog.length) return null;
      return (kCatalog[bi].$1, 1, null);
    }
    final count = _module?.bookByCode(code)?.chapters ?? _ch;
    if (ch > count && midx >= 0 && midx < books.length - 1) {
      final next = books[midx + 1];
      return (
        next.code,
        1,
        tr(
          'Конец «${_titleOf(code)}» → «${_titleOf(next.code)}»',
          'End of "${_titleOf(code)}" → "${_titleOf(next.code)}"',
        ),
      );
    }
    if (ch < 1 && midx > 0) {
      final prev = books[midx - 1];
      return (
        prev.code,
        prev.chapters,
        tr(
          'Конец «${_titleOf(prev.code)}» → «${_titleOf(code)}»',
          'End of "${_titleOf(prev.code)}" → "${_titleOf(code)}"',
        ),
      );
    }
    if (ch > count || ch < 1) return null;
    return (code, ch, null);
  }

  void _go(int dir) {
    final t = _goTarget(dir);
    if (t == null) return;
    final (code, ch, banner) = t;
    // Свайп — переход в стеке рабочего места (ADR 0019).
    final loc = Location.verse(
      moduleId: _moduleId,
      book: code,
      chapter: ch,
      pane: _paneSnapshot(),
    );
    workspace.go(loc);
    applyLocation(loc, banner);
  }

  /// Координата стиха (book, chapter, verse) исходной панели [src] в
  /// версификации модуля этой панели — взаимная синхронизация панелей
  /// (B10 этап 2). Точечный вызов того же моста convertVerse, на
  /// котором стоит кэш конверсий сравнения [_convs]; null — модуль
  /// одной из панелей ещё не загружен.
  Future<CvPoint?> _convFromPane(
    ReaderPaneController src,
    String book,
    int chapter,
    int verse,
  ) async {
    // A freshly opened pane may still be loading its module: wait for it
    // instead of reporting "no correspondence".
    ModuleDoc? from = src._module;
    ModuleDoc? to = _module;
    try {
      from ??= await loadModule(src._moduleId);
      to ??= await loadModule(_moduleId);
    } catch (_) {
      return null;
    }
    final fv = from.versification;
    final tv = to.versification;
    // Версификация неизвестна или та же — тот же номер без моста.
    if (fv.isEmpty || tv.isEmpty || fv == tv) {
      return (book: book, chapter: chapter, verse: verse);
    }
    final pts = await convertVerse(book, chapter, verse, fv, tv);
    return pts.firstOrNull;
  }

  /// Применить позицию, пришедшую от связанной панели (B10 этап 2,
  /// взаимная синхронизация): стек рабочего места и журнал не
  /// трогаем — запись делает панель, где пользователь навиговал;
  /// эта следует за ней. Глава догружается, прокрутка — до стиха
  /// (jump-механика [_scrollToVerse]).
  void applySyncedVerse(String moduleId, String book, int chapter, int verse) {
    _cancelVerseSeek();
    _moduleId = moduleId;
    _code = book;
    _ch = chapter;
    _selectedVerse = null;
    _lastVisible = verse > 0 ? (chapter: chapter, verse: verse) : null;
    _blockKeys.clear();
    _bookVerseKeys.clear();
    rebuild();
    if (_scroll.hasClients) _scroll.jumpTo(0);
    _load(moduleId);
    _loadVerseEntries();
    for (final m in _mods.values) {
      _ensureChapter(m, book, chapter);
    }
    _scrollToVerse(verse > 0 ? verse : null);
  }
}

/// Чтение вслух: TTS-сервис остаётся на экране (STAYS списка B10
/// этап 1) — очередь, плеер и отложенное возобновление ведутся им;
/// тексты стихов берутся у панели-владельца очереди (ttsOwnerPane,
/// B10 этап 2): очередь принадлежит панели, где её запустили.
extension _ReaderTts on _ReadingScreenState {
  String get _ttsLang => switch (panes[ttsOwnerPane]._module?.language) {
    'he' || 'hbo' || 'arc' => 'he-IL',
    'grc' || 'el' => 'el-GR',
    'en' => 'en-US',
    _ => 'ru-RU',
  };

  Future<void> _toggleTts() async {
    // Ручной запуск/останов — отложенное возобновление не нужно.
    _ttsResumeChapter = null;
    if (_ttsPlaying) {
      _stopTts();
      return;
    }
    // Очередь принадлежит панели, где чтение запущено (B10 этап 2):
    // дальнейшие смены фокуса её не двигают и не глушат.
    ttsOwnerPane = activePane;
    final owner = panes[ttsOwnerPane];
    final ch = owner._module?.chapter(owner._code, owner._ch);
    if (ch == null) return;
    final verses = owner._plainVerses(ch);
    if (verses.isEmpty) return;
    await _ttsService.start(
      language: _ttsLang,
      verses: verses.entries.toList(),
    );
  }

  void _pauseTts() {
    _ttsResumeChapter = null;
    _ttsService.pause();
  }

  void _resumeTts() {
    _ttsResumeChapter = null;
    _ttsService.resume();
  }

  /// Переход ползунком плеера на стих с индексом [i]: на паузе
  /// только сдвигает позицию, при игре — сразу озвучивает его.
  void _slideTts(int i) {
    _ttsResumeChapter = null;
    _ttsService.slide(i);
  }

  /// Перемотка на [dir] стихов. На паузе — просто сдвигает
  /// позицию, при игре — сразу озвучивает новый стих.
  void _seekTts(int dir) {
    _ttsResumeChapter = null;
    _ttsService.seek(dir);
  }

  void _stopTts() {
    // Ручной стоп и стоп перед переходом гасят и отложенное
    // возобновление: [_applyLocation] ставит его уже ПОСЛЕ [_stopTts].
    _ttsResumeChapter = null;
    _ttsService.stop();
  }

  /// Возобновить чтение вслух после перехода ([_applyLocationFor]):
  /// глава догрузилась — перезапускаем очередь с целевого стиха.
  /// Поле [_ttsResumeChapter] потребляется один раз: кто первым
  /// увидел главу готовой ([_load] или [_ensureChapter]), тот и
  /// запустил, повторный вызов — no-op. Если очередь пуста, поле
  /// всё равно гасится — мини-плеер не зависает.
  void _ttsResumeAfterNavigation([ModuleDoc? doc]) {
    final r = _ttsResumeChapter;
    if (r == null) return;
    _ttsResumeChapter = null;
    final owner = panes[ttsOwnerPane];
    if (owner._code != r.book || owner._ch != r.chapter) return;
    final ch = (doc ?? owner._module)?.chapter(r.book, r.chapter);
    if (ch == null) return;
    final entries = owner._plainVerses(ch).entries.toList();
    if (entries.isEmpty) return;
    // Целевого стиха может не быть в очереди (неканонический номер,
    // надписание) — тогда начинаем с первого стиха главы.
    final idx = entries.indexWhere((e) => e.key == r.verse);
    unawaited(
      _ttsService.start(
        language: _ttsLang,
        verses: entries,
        from: idx < 0 ? 0 : idx,
      ),
    );
  }
}
