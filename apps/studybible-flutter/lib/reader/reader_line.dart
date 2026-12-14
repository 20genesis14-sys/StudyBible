part of '../screens/reading_screen.dart';

/// Счётчики живых recognizer'ов строк (диагностика/пробы утечек):
/// создано владельцами строк минус освобождённое. В конце сценария
/// без живого дерева разница обязана быть нулём.
int debugLineRecsCreated = 0;
int debugLineRecsDisposed = 0;

/// Обнулить счётчики recognizer'ов строк (замеры/пробы).
void resetLineRecStats() {
  debugLineRecsCreated = 0;
  debugLineRecsDisposed = 0;
}

/// Строка чтения — владелец своих recognizer'ов жестов.
///
/// Хранит замыкание построения [build]; recognizer'ы, созданные внутри
/// него (`_tap`/`_longPress`), попадают в State строки через приёмник
/// `ReaderPaneController._recSink` и утилизируются вместе со строкой —
/// ни кэш рецептов, ни ротации поколений владением не управляют.
///
/// Пересборка (новый экземпляр виджета или тик [listenable]) собирает
/// recognizer'ы заново; прежнее поколение освобождается отложенно,
/// ПОКА по строке есть активный указатель — тик TTS (~300 мс) не должен
/// убивать долгое нажатие (500 мс) на читаемом стихе.
class ReaderLine extends StatefulWidget {
  const ReaderLine({
    super.key,
    required this.pane,
    required this.build,
    this.listenable,
  });

  /// Панель-владелец: её `_recSink` принимает recognizer'ы на время
  /// построения строки (две панели не смешиваются — у каждой свой).
  final ReaderPaneController pane;

  /// Построение содержимого строки. Выполняется в момент build State:
  /// всё читаемое из контроллера — текущее на этот момент.
  final Widget Function() build;

  /// Нотифаер пересборки (слово TTS): тик перестраивает только эту
  /// строку, а не экран (ADR 0030).
  final Listenable? listenable;

  @override
  State<ReaderLine> createState() => _ReaderLineState();
}

class _ReaderLineState extends State<ReaderLine> {
  final List<GestureRecognizer> _recs = [];
  final List<GestureRecognizer> _retired = [];
  int _pointers = 0;

  void _collect(GestureRecognizer r) {
    _recs.add(r);
    debugLineRecsCreated++;
  }

  void _onListenable() {
    if (mounted) setState(() {});
  }

  @override
  void initState() {
    super.initState();
    widget.listenable?.addListener(_onListenable);
  }

  @override
  void didUpdateWidget(ReaderLine old) {
    super.didUpdateWidget(old);
    if (old.listenable != widget.listenable) {
      old.listenable?.removeListener(_onListenable);
      widget.listenable?.addListener(_onListenable);
    }
  }

  /// Освободить прежнее поколение, если по строке нет активного
  /// указателя; иначе — при отпускании последнего пальца.
  void _flushRetired() {
    if (_pointers > 0 || _retired.isEmpty) return;
    for (final r in _retired) {
      r.dispose();
      debugLineRecsDisposed++;
    }
    _retired.clear();
  }

  @override
  Widget build(BuildContext context) {
    // Прошлое поколение recognizer'ов уходит в отставку: жест по ним
    // мог быть в полёте (pointer-down прошлого кадра) — dispose ждёт
    // отпускания указателя. Память одного поколения на строку — цена
    // корректности, ротации поколений больше не нужны.
    _retired.addAll(_recs);
    _recs.clear();
    _flushRetired();
    final pane = widget.pane;
    final prev = pane._recSink;
    pane._recSink = this;
    Widget child;
    try {
      child = widget.build();
    } finally {
      pane._recSink = prev;
    }
    return Listener(
      behavior: HitTestBehavior.translucent,
      onPointerDown: (_) => _pointers++,
      onPointerUp: (_) {
        _pointers--;
        _flushRetired();
      },
      onPointerCancel: (_) {
        _pointers--;
        _flushRetired();
      },
      child: child,
    );
  }

  @override
  void dispose() {
    widget.listenable?.removeListener(_onListenable);
    for (final r in _recs) {
      r.dispose();
      debugLineRecsDisposed++;
    }
    _recs.clear();
    _pointers = 0;
    _flushRetired();
    super.dispose();
  }
}
