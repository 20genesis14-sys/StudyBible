import 'package:flutter/material.dart';

import '../l10n.dart';
import '../data.dart';
import '../native_bridge.dart' show SearchHit;
import '../native_bridge_stub.dart'
    if (dart.library.io) '../native_bridge_io.dart'
    if (dart.library.js_interop) '../native_bridge_web.dart';
import '../topic_index_stub.dart'
    if (dart.library.io) '../topic_index_io.dart';
import '../routes.dart';
import '../state.dart';
import '../theme.dart';
import 'reading_screen.dart';

/// Функция поиска — сигнатура bridgeSemanticSearch; инжектируется
/// в тестах, дефолт — настоящий мост.
typedef TopicSearchFn =
    Future<List<SearchHit>> Function(String modulePath, String query, {int limit});

/// Проверка наличия индекса по пути открытого перевода; инжектируется
/// в тестах, дефолт — файловая проверка порядка find_aux_module.
typedef TopicIndexCheck = bool Function(String modulePath);

/// Тематический поиск «стихи о X» — пилот F1 (ADR 0044).
/// Тонкий экран поверх bridgeSemanticSearch: движок не меняется,
/// модуль semantic-vec резолвится внутри Rust (find_aux_module).
/// Режим встроен в экран поиска; тап по результату — переход
/// к стиху в читалке, как у обычного поиска.
class TopicSearchScreen extends StatefulWidget {
  const TopicSearchScreen({
    super.key,
    this.moduleId,
    this.initialQuery,
    this.onOpenVerse,
    this.searchFn,
    this.checkIndex,
  });

  /// Модуль-перевод для сниппетов (основной по умолчанию).
  final String? moduleId;

  /// Запрос — подставляется в поле и сразу выполняется.
  final String? initialQuery;

  /// Встроенный режим: тап по результату идёт через стек читалки.
  final OpenVerse? onOpenVerse;

  /// Тестовые точки внедрения: поиск и проверка индекса.
  /// В продакшене null — настоящие мост и файловая проверка.
  final TopicSearchFn? searchFn;
  final TopicIndexCheck? checkIndex;

  @override
  State<TopicSearchScreen> createState() => _TopicSearchScreenState();
}

class _TopicSearchScreenState extends State<TopicSearchScreen> {
  final _query = TextEditingController();

  /// Скролл списка живёт в State вместе с результатами: переживает
  /// поворот экрана и возврат из читалки, но при принятии выдачи
  /// НОВОГО запроса сбрасывается в начало — ListView сам по себе
  /// сохраняет offset от старого списка, и пользователь видел выдачу
  /// с позиции 15-22 вместо топа (дефект живого прогона 2026-12-11).
  final _scroll = ScrollController();

  late final String _moduleId = widget.moduleId ?? mainModuleId();
  static const _limit = 50;

  List<SearchHit> _hits = const [];
  bool _busy = false;
  bool _searched = false;
  String? _notice;

  /// Монотонный счётчик запросов: ответ принимает только последний
  /// запущенный поиск. Enter не блокируется кнопкой — без seq старый
  /// ответ перезаписывал бы новый (и сбрасывал _busy на живом запросе).
  int _reqSeq = 0;

  /// Индекс semantic-vec установлен? Порядок поиска — точное зеркало
  /// Rust find_aux_module (topic_index_io.dart): от пути открытого
  /// перевода вверх по родителям, кандидаты modules/, work/strongs/
  /// semantic/ и соседний файл. Проверка на Dart-стороне, потому что
  /// мост отдаёт пустой список и при отсутствии модуля, и при
  /// отсутствии совпадений (ADR 0044). На web файлового индекса нет —
  /// стаб возвращает false, экран честно показывает «не установлен».
  bool get _indexInstalled {
    final path = modulePathOf(_moduleId);
    final check = widget.checkIndex;
    if (check != null) return check(path ?? '');
    if (path == null) return false;
    return semanticVecInstalled(path);
  }

  @override
  void initState() {
    super.initState();
    final q = widget.initialQuery?.trim() ?? '';
    if (q.isNotEmpty) {
      _query.text = q;
      WidgetsBinding.instance.addPostFrameCallback((_) => _run());
    }
  }

  @override
  void dispose() {
    _query.dispose();
    _scroll.dispose();
    super.dispose();
  }

  Future<void> _run() async {
    final q = _query.text.trim();
    if (q.isEmpty) return;
    // Последний запрос — единственный актуальный: устаревшие ответы
    // отбрасываются целиком, включая сброс _busy.
    final seq = ++_reqSeq;
    history.touchSearch(q);
    setState(() {
      _busy = true;
      _notice = null;
    });
    final path = modulePathOf(_moduleId);
    final search = widget.searchFn;
    if (search == null && path == null) {
      if (!mounted || seq != _reqSeq) return;
      setState(() {
        _busy = false;
        _hits = const [];
        _notice = tr(
          'Для этого модуля нет .sb — поиск недоступен.',
          'No .sb for this module — search unavailable.',
        );
      });
      return;
    }
    // Strict-вариант моста: ошибки Rust пробрасываются — иначе
    // `_guard` глотает сбой в пустой список и пользователь видит
    // ложное «ничего не найдено» вместо честной ошибки.
    final fn = search ?? bridgeSemanticSearchStrict;
    final List<SearchHit> hits;
    try {
      hits = await fn(path ?? '', q, limit: _limit);
    } catch (_) {
      // Исключение моста не должно оставлять вечный прогресс и мёртвую
      // кнопку: показываем понятное состояние, поиск можно повторить.
      if (!mounted || seq != _reqSeq) return;
      setState(() {
        _busy = false;
        _searched = true;
        _hits = const [];
        _notice = tr(
          'Поиск не удался — попробуйте ещё раз.',
          'Search failed — please try again.',
        );
      });
      return;
    }
    if (!mounted || seq != _reqSeq) return;
    // Новая выдача — с начала списка. Сбрасываем именно при принятии
      // результатов (а не при запуске запроса), чтобы на быстром поиске
      // не было видно прыжка старого списка; список в этот момент пуст
      // или ещё показывает прошлые хиты — прыжка кадром нет.
      if (_scroll.hasClients && _scroll.offset > 0) {
        _scroll.jumpTo(0);
      }
      setState(() {
        _busy = false;
        _searched = true;
        _hits = hits;
      _notice = hits.isEmpty
          ? tr(
              'Ничего не найдено. Попробуйте переформулировать — поиск тематический, точные слова не обязательны.',
              'Nothing found. Try rephrasing — topical search does not need exact words.',
            )
          : null;
    });
  }

  @override
  Widget build(BuildContext context) {
    final p = context.palette;
    final installed = _indexInstalled;
    return Column(
      children: [
        Padding(
          padding: const EdgeInsets.fromLTRB(12, 0, 12, 0),
          child: Row(
            children: [
              Expanded(
                child: TextField(
                  key: const Key('topic-query'),
                  controller: _query,
                  autofocus: widget.initialQuery == null,
                  enabled: installed,
                  textInputAction: TextInputAction.search,
                  onChanged: (_) => setState(() {}),
                  onSubmitted: (_) => _run(),
                  decoration: InputDecoration(
                    hintText: tr(
                      'Тема: «прощение», «wisdom», «надежда в скорби»…',
                      'Topic: “forgiveness”, “wisdom”, “hope in grief”…',
                    ),
                    border: const OutlineInputBorder(),
                    isDense: true,
                    prefixIcon: const Icon(Icons.auto_awesome, size: 18),
                  ),
                ),
              ),
              const SizedBox(width: 8),
              FilledButton(
                onPressed: _busy || !installed ? null : _run,
                child: Text(tr('Найти', 'Search')),
              ),
            ],
          ),
        ),
        if (!installed)
          Padding(
            padding: const EdgeInsets.all(16),
            child: Card(
              margin: EdgeInsets.zero,
              color: p.accent.withValues(alpha: 0.08),
              shape: RoundedRectangleBorder(
                borderRadius: BorderRadius.circular(10),
                side: BorderSide(color: p.edge),
              ),
              child: ListTile(
                leading: Icon(Icons.inventory_2_outlined, color: p.muted),
                title: Text(
                  tr(
                    'Тематический индекс не установлен',
                    'Topical index not installed',
                  ),
                  style: TextStyle(fontWeight: FontWeight.w600, color: p.ink),
                ),
                subtitle: Text(
                  tr(
                    'Положите модуль semantic-vec.sbz в каталог modules данных приложения и перезапустите поиск.',
                    'Place the semantic-vec.sbz module into the app data modules directory and search again.',
                  ),
                  style: TextStyle(color: p.muted),
                ),
              ),
            ),
          ),
        if (_busy) const LinearProgressIndicator(minHeight: 2),
        if (!_busy && _hits.isNotEmpty)
          Align(
            alignment: Alignment.centerLeft,
            child: Padding(
              padding: const EdgeInsets.symmetric(horizontal: 12),
              child: Text(
                tr('Найдено: ${_hits.length}', 'Found: ${_hits.length}'),
                style: TextStyle(fontSize: 13, color: p.muted),
              ),
            ),
          ),
        if (_notice != null && installed)
          Padding(
            padding: const EdgeInsets.all(12),
            child: Text(_notice!, style: TextStyle(color: p.muted)),
          ),
        if (!_searched && installed && !_busy)
          Padding(
            padding: const EdgeInsets.all(16),
            child: Text(
              tr(
                'Ищет стихи по смыслу, а не по точным словам — можно по-русски и по-английски. Результаты отсортированы по релевантности.',
                'Finds verses by meaning, not exact words — Russian and English both work. Results are ranked by relevance.',
              ),
              style: TextStyle(fontSize: 13, color: p.muted),
            ),
          ),
        Expanded(
          child: ListView.builder(
            controller: _scroll,
            itemCount: _hits.length,
              itemBuilder: (context, i) => _hitTile(p, _hits[i], i),
            ),
        ),
      ],
    );
  }

  /// Один результат: ранг, ссылка «Книга Гл:Ст» и сниппет стиха
  /// в текущем переводе. Ранг — единственная честная релевантность:
  /// мост отдаёт уже отсортированный список без числовых скоров
  /// (ADR 0044).
  Widget _hitTile(Palette p, SearchHit h, int rank) {
    final book = bookShort(h.book);
    return ListTile(
      dense: true,
      leading: Container(
        width: 26,
        height: 26,
        alignment: Alignment.center,
        decoration: BoxDecoration(
          color: p.accent.withValues(alpha: rank < 3 ? 0.22 : 0.1),
          borderRadius: BorderRadius.circular(13),
        ),
        child: Text(
          '${rank + 1}',
          style: TextStyle(
            fontSize: 12,
            fontWeight: FontWeight.w700,
            color: p.accent,
          ),
        ),
      ),
      title: Text(
        '$book ${h.chapter}:${h.verse}',
        style: TextStyle(fontWeight: FontWeight.w600, color: p.accent),
      ),
      subtitle: Text(
        h.snippet,
        maxLines: 2,
        overflow: TextOverflow.ellipsis,
        style: TextStyle(color: p.ink),
      ),
      onTap: () => _openHit(h),
    );
  }

  void _openHit(SearchHit h) {
    if (widget.onOpenVerse != null) {
      widget.onOpenVerse!(_moduleId, h.book, h.chapter, h.verse);
    } else {
      Navigator.of(context).push(
        fastRoute(
          ReadingScreen(
            bookCode: h.book,
            chapter: h.chapter,
            verse: h.verse,
            moduleId: _moduleId,
          ),
        ),
      );
    }
  }
}
