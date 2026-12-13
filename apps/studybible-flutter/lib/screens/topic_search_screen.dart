import 'dart:io' show File, Platform;

import 'package:flutter/material.dart';

import '../l10n.dart';
import '../data.dart';
import '../native_bridge.dart' show SearchHit;
import '../native_bridge_stub.dart'
    if (dart.library.io) '../native_bridge_io.dart'
    if (dart.library.js_interop) '../native_bridge_web.dart';
import '../routes.dart';
import '../state.dart';
import '../theme.dart';
import 'reading_screen.dart';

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
  });

  /// Модуль-перевод для сниппетов (основной по умолчанию).
  final String? moduleId;

  /// Запрос — подставляется в поле и сразу выполняется.
  final String? initialQuery;

  /// Встроенный режим: тап по результату идёт через стек читалки.
  final OpenVerse? onOpenVerse;

  @override
  State<TopicSearchScreen> createState() => _TopicSearchScreenState();
}

class _TopicSearchScreenState extends State<TopicSearchScreen> {
  final _query = TextEditingController();
  late final String _moduleId = widget.moduleId ?? mainModuleId();
  static const _limit = 50;

  List<SearchHit> _hits = const [];
  bool _busy = false;
  bool _searched = false;
  String? _notice;

  /// Индекс semantic-vec установлен? Тот же порядок поиска, что у
  /// Rust find_aux_module: каталог данных `modules/semantic-vec.{sbz,sb}`.
  /// Проверка на Dart-стороне, потому что мост отдаёт пустой список
  /// и при отсутствии модуля, и при отсутствии совпадений (ADR 0044).
  bool get _indexInstalled {
    if (Platform.environment['FLUTTER_TEST'] == 'true') return true;
    final base = appDataDir();
    if (base.isEmpty) return false;
    final dir = '$base${Platform.pathSeparator}modules';
    return File('$dir${Platform.pathSeparator}semantic-vec.sbz').existsSync() ||
        File('$dir${Platform.pathSeparator}semantic-vec.sb').existsSync();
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
    super.dispose();
  }

  Future<void> _run() async {
    final q = _query.text.trim();
    if (q.isEmpty) return;
    history.touchSearch(q);
    setState(() {
      _busy = true;
      _notice = null;
    });
    final path = modulePathOf(_moduleId);
    if (path == null) {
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
    final hits = await bridgeSemanticSearch(path, q, limit: _limit);
    if (!mounted) return;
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
