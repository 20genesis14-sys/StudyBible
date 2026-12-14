part of '../screens/reading_screen.dart';

/// Одна панель чтения и сравнение переводов. После B10 этап 1 (ADR 0014)
/// методы работают с [ReaderPaneController]; `BuildContext` у методов,
/// которым нужен диалог/окружение, приходит параметром.
extension _ReaderPane on ReaderPaneController {
  /// Заголовок в начале главы: «Книга» крупной строкой, под ней —
  /// «Глава N» мелкой (прототип дизайна: название главы под книгой).
  Widget _chapterHeader(String code, int chapter, Palette p) => Padding(
    padding: const EdgeInsets.only(top: 4, bottom: 12),
    child: Column(
      children: [
        Text(
          _titleOf(code),
          textAlign: TextAlign.center,
          style: TextStyle(
            fontFamily: readingFontFamily(settings.readingFont),
            fontSize: 19 * settings.fontScale,
            fontWeight: FontWeight.w800,
            color: _verseColor(p),
          ),
        ),
        const SizedBox(height: 2),
        Text(
          tr('Глава $chapter', 'Chapter $chapter'),
          textAlign: TextAlign.center,
          style: TextStyle(
            fontFamily: readingFontFamily(settings.readingFont),
            fontSize: 13 * settings.fontScale,
            fontWeight: FontWeight.w600,
            color: p.muted,
          ),
        ),
      ],
    ),
  );

  Widget _readingBody(
    BuildContext context,
    ChapterDoc? ch,
    Palette p,
    bool wide,
  ) {
    // Ротация recognizer'ов — ровно один раз за полную пересборку панели,
    // до любого построения строк (включая book-ленту, которая минует
    // _buildChapter). Безопасность: при пересборке панели sliver с новым
    // делегатом перестраивает каждый живой элемент в cacheExtent
    // (SliverMultiBoxAdaptorElement.performRebuild вызывает itemBuilder
    // заново), поэтому все живые динамические строки получают свежие
    // recognizer'ы до пост-кадрового dispose прежнего поколения.
    _rotateTapRecognizers();
    final maxW = settings.columnWidth == ColumnWidth.reading && wide
        ? 720.0
        : double.infinity;
    Widget content;
    if (_usesBookFeed) {
      // «Бесконечная книга»: вся книга одной лентой. В режиме
      // «Изучение» лента уступает построчной вёрстке главы.
      return _bookFeed(context, p, wide);
    }
    if (ch == null) {
      // Главы нет: модуль ещё загружается, либо книги/главы нет в этом
      // переводе, либо глава существующая и просто ещё не выгружена.
      final book = _module?.bookByCode(_code);
      final absent =
          _module != null && (book == null || _ch < 1 || _ch > book.chapters);
      content = Center(
        child: absent
            ? Column(
                mainAxisSize: MainAxisSize.min,
                children: [
                  Text(
                    tr(
                      'Главы нет в этом переводе',
                      'Chapter not available in this translation',
                    ),
                    textAlign: TextAlign.center,
                    style: TextStyle(color: p.muted),
                  ),
                  const SizedBox(height: 6),
                  Text(
                    tr(
                      'Выберите другую книгу или перевод',
                      'Choose another book or translation',
                    ),
                    textAlign: TextAlign.center,
                    style: TextStyle(fontSize: 13, color: p.muted),
                  ),
                ],
              )
            : SizedBox(
                width: 26,
                height: 26,
                child: CircularProgressIndicator(
                  strokeWidth: 2,
                  color: p.muted,
                ),
              ),
      );
    } else {
      // Ленивая лента главы (08.10.2026, вариант 1): строки стихов
      // строятся только в видимой области — длинные главы в режиме
      // изучения/сравнения не создают ~20 тыс. рендер-объектов.
      // Якоря стихов — индекс элемента (_verseItemIndex), прокрутка —
      // _seekVerseChapter. Список виджетов собирается целиком
      // (объекты дешёвые), ленивыми остаются Element/RenderObject.
      _verseItemIndex.clear();
      final items = <Widget>[
        // Заголовок «Книга» над «Глава N» в начале главы —
        // тот же, что на peek-странице листания.
        _chapterHeader(_code, _ch, p),
        ..._interleaved
            ? _buildInterleaved(context, ch, p)
            : _buildChapter(context, ch, p),
      ];
      _itemsTotal = items.length;
      content = Listener(
        // Ctrl + колёсико — масштаб шрифта.
        onPointerSignal: (e) {
          if (e is PointerScrollEvent &&
              HardwareKeyboard.instance.isControlPressed) {
            final next = (settings.fontScale - e.scrollDelta.dy / 600).clamp(
              0.8,
              1.6,
            );
            settings.update(() => settings.fontScale = next);
          }
        },
        child: _pinchZoom(
          SelectionArea(
            onSelectionChanged: (c) => _selectedText = c?.plainText,
            contextMenuBuilder: _selectionMenu,
            child: ListView.builder(
              controller: _scroll,
              padding: EdgeInsets.fromLTRB(
                wide ? 48 : 20,
                // Когда сверху уже стоит полоса выбора перевода
                // (строчное сравнение), отступ
                // под панель не нужен — иначе двойной зазор.
                _hasPaneHeader || _interleaved ? 12 : _topClear(context),
                wide ? 48 : 20,
                wide ? 20 : _bottomClear(context),
              ),
              itemCount: items.length,
              itemBuilder: (_, i) => Align(
                alignment: Alignment.topCenter,
                child: ConstrainedBox(
                  constraints: BoxConstraints(maxWidth: maxW),
                  child: SizedBox(width: double.infinity, child: items[i]),
                ),
              ),
            ),
          ),
        ),
      );
    }
    if (_interleaved) {
      // Строчное сравнение: одна лента, выбор второго перевода сверху.
      return Column(
        children: [
          Container(
            width: double.infinity,
            color: p.card,
            // Полоса выбора — НИЖЕ верхней панели: контролам нельзя
            // быть под ней и под строкой состояния. Высота панели —
            // строка состояния + ~56 (прогресс + ряд кнопок).
            padding: EdgeInsets.only(
              left: 16,
              right: 16,
              top: _topClear(context),
              bottom: 6,
            ),
            child: Row(
              children: [
                Text(
                  tr('Второй перевод:', 'Second translation:'),
                  style: TextStyle(fontSize: 13, color: p.muted),
                ),
                const SizedBox(width: 12),
                _comparePicker(p),
              ],
            ),
          ),
          Expanded(child: content),
        ],
      );
    }
    return content;
  }

  /// Pinch-zoom: щипок двумя пальцами масштабирует основной текст
  /// (settings.fontScale, те же пределы 0.8–1.6, что у Ctrl+колёсика).
  /// Во время жеста — живой предпросмотр без записи, сохранение —
  /// по отпускании пальцев.
  ///
  /// Реализовано на Listener, а не GestureDetector: распознаватель
  /// жестов забрал бы однопальцевое перетаскивание у SelectionArea и
  /// прокрутки (та же причина, что и у ReaderPageSwipe).
  Widget _pinchZoom(Widget child) {
    void end() {
      _pinchPtrs.clear();
      if (_pinching) {
        _pinching = false;
        settings.save();
      }
    }

    return Listener(
      behavior: HitTestBehavior.translucent,
      onPointerDown: (e) {
        if (_pinchPtrs.length < 2) _pinchPtrs[e.pointer] = e.position;
        if (_pinchPtrs.length == 2) {
          final p = _pinchPtrs.values.toList();
          _pinchDist0 = (p[0] - p[1]).distance;
          _pinchFont = settings.fontScale;
          _pinching = _pinchDist0 > 0;
        }
      },
      onPointerMove: (e) {
        if (!_pinchPtrs.containsKey(e.pointer)) return;
        _pinchPtrs[e.pointer] = e.position;
        if (!_pinching || _pinchPtrs.length < 2) return;
        final p = _pinchPtrs.values.toList();
        final d = (p[0] - p[1]).distance;
        final next = (_pinchFont * d / _pinchDist0).clamp(0.8, 1.6);
        if (next != settings.fontScale) {
          settings.preview(() => settings.fontScale = next.toDouble());
        }
      },
      onPointerUp: (e) {
        _pinchPtrs.remove(e.pointer);
        if (_pinchPtrs.length < 2) end();
      },
      onPointerCancel: (e) {
        _pinchPtrs.remove(e.pointer);
        if (_pinchPtrs.length < 2) end();
      },
      child: child,
    );
  }

  String _shortModuleName(String id) {
    final n = moduleName(id);
    final i = n.indexOf(' (');
    final base = i > 0 ? n.substring(0, i) : n;
    return base.length > 22 ? '${base.substring(0, 22)}…' : base;
  }

  /// Выбор второго перевода для сравнения — любой модуль из каталога.
  Widget _comparePicker(Palette p) {
    return DropdownButtonHideUnderline(
      child: DropdownButton<String>(
        value: _compareModuleId,
        isDense: true,
        style: TextStyle(
          fontSize: 13,
          fontWeight: FontWeight.w600,
          color: p.muted,
        ),
        items: [
          for (final id in installedModules.keys)
            if (id != _moduleId)
              DropdownMenuItem(value: id, child: Text(moduleName(id))),
        ],
        onChanged: (v) {
          if (v == null) return;
          _compareModuleId = v;
          rebuild();
          final m = _mods[v];
          if (m != null) _ensureChapter(m, _code, _ch);
          _load(v);
          // Смена состояния панели — обновляет снимок текущей записи,
          // а не стек (ADR 0019).
          workspace.updateSnapshot(_paneSnapshot());
        },
      ),
    );
  }

  /// Чипы переводов строчного сравнения (3+, ADR 0020): список
  /// модулей слоя compare в порядке показа; «+» — лист выбора.
  Widget _interleavedPicker(BuildContext context, Palette p) {
    final ids = _compareIds;
    return Wrap(
      spacing: 6,
      runSpacing: 4,
      children: [
        for (final id in ids)
          InputChip(
            label: Text(moduleName(id), style: const TextStyle(fontSize: 12)),
            visualDensity: VisualDensity.compact,
            onDeleted: () {
              final rest = ids.where((e) => e != id).toList();
              if (rest.isEmpty) {
                // Без переводов сравнение выключено целиком.
                _interleaved = false;
                rebuild();
                workspace.updateSnapshot(_paneSnapshot());
              } else {
                _setInterleavedModules(rest);
              }
            },
          ),
        ActionChip(
          avatar: const Icon(Icons.add, size: 16),
          label: Text(
            tr('Перевод', 'Module'),
            style: const TextStyle(fontSize: 12),
          ),
          visualDensity: VisualDensity.compact,
          onPressed: () => _interleavedModulesSheet(context),
        ),
      ],
    );
  }

  /// Инициализировать список сравнения старым одиночным вторым
  /// переводом при первом включении (пустая настройка).
  void _initCompareModules() {
    if (settings.interleavedModules.isNotEmpty) {
      for (final id in settings.interleavedList) {
        _load(id);
        final m = _mods[id];
        if (m != null) _ensureChapter(m, _code, _ch);
      }
      return;
    }
    settings.update(() => settings.interleavedModules = _compareModuleId);
    final m = _mods[_compareModuleId];
    if (m != null) _ensureChapter(m, _code, _ch);
  }

  /// Записать список модулей сравнения (снимок панели + настройки).
  void _setInterleavedModules(List<String> ids) {
    settings.update(() => settings.interleavedModules = ids.join(','));
    for (final id in ids) {
      _load(id);
      final m = _mods[id];
      if (m != null) _ensureChapter(m, _code, _ch);
    }
    workspace.updateSnapshot(_paneSnapshot());
    rebuild();
  }

  /// Лист выбора переводов сравнения: выбранные сверху в порядке
  /// показа (стрелки переставляют), невыбранные — чек-листом ниже.
  void _interleavedModulesSheet(BuildContext context) {
    showModalBottomSheet(
      context: context,
      builder: (_) => StatefulBuilder(
        builder: (context, setSheet) => SafeArea(
          child: ListView(
            shrinkWrap: true,
            children: [
              for (var i = 0; i < _compareIds.length; i++)
                _compareOrderTile(i, setSheet),
              for (final e in installedModules.entries)
                if (e.key != _moduleId && !_compareIds.contains(e.key))
                  CheckboxListTile(
                    dense: true,
                    value: false,
                    title: Text(e.value),
                    onChanged: (v) {
                      if (v == true) {
                        final ids = _compareIds..add(e.key);
                        _setInterleavedModules(ids);
                        setSheet(() {});
                      }
                    },
                  ),
            ],
          ),
        ),
      ),
    );
  }

  /// Строка выбранного перевода сравнения: снятие галочки и порядок.
  Widget _compareOrderTile(int i, StateSetter setSheet) {
    final ids = _compareIds;
    final id = ids[i];
    void move(int to) {
      ids.insert(to, ids.removeAt(i));
      _setInterleavedModules(ids);
      setSheet(() {});
    }

    return CheckboxListTile(
      dense: true,
      value: true,
      title: Text(installedModules[id] ?? id),
      secondary: Row(
        mainAxisSize: MainAxisSize.min,
        children: [
          IconButton(
            icon: const Icon(Icons.arrow_upward, size: 16),
            visualDensity: VisualDensity.compact,
            onPressed: i > 0 ? () => move(i - 1) : null,
          ),
          IconButton(
            icon: const Icon(Icons.arrow_downward, size: 16),
            visualDensity: VisualDensity.compact,
            onPressed: i < ids.length - 1 ? () => move(i + 1) : null,
          ),
        ],
      ),
      onChanged: (v) {
        if (v != true) {
          final next = _compareIds..remove(id);
          _setInterleavedModules(next);
          setSheet(() {});
        }
      },
    );
  }

  /// Входящая страница листания: целевая глава без прокрутки и без
  /// якорей (peek — превью, ключи нужны только живой странице).
  Widget _peekPage(
    BuildContext context,
    Palette p,
    bool wide,
    String code,
    int chapter,
  ) {
    // Peek пересобирается из page_swipe мимо _readingBody: прежнее
    // поколение overflow-recognizer'ов отставляется здесь, виджеты
      // прошлого кадра к моменту dispose уже заменены.
      _retirePeekRecognizers();
    final doc = _module?.chapter(code, chapter);
    final maxW = settings.columnWidth == ColumnWidth.reading && wide
        ? 720.0
        : double.infinity;
    Widget inner;
    _peekDepth++;
    try {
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
            ? _bookBlocks(context, doc, p, chapter, true)
            : _buildChapter(context, doc, p, true, chapter)),
      ];
      // Peek тоже ленивая лента: под свайпом строятся только
      // видимые строки входящей главы, а не все ~20 тыс. объектов.
      inner = ListView.builder(
        physics: const NeverScrollableScrollPhysics(),
        padding: EdgeInsets.fromLTRB(
          wide ? 48 : 20,
          _topClear(context),
          wide ? 48 : 20,
          wide ? 20 : _bottomClear(context),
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
    } finally {
        _peekDepth--;
    }
    return Container(color: p.background, child: inner);
  }
}
