part of '../screens/reading_screen.dart';

/// Счётчики живых recognizer'ов строк (диагностика/пробы утечек):
/// создано владельцами строк минус освобождённое. В конце сценария
/// без живого дерева разница обязана быть нулём.
int debugLineRecsCreated = 0;
int debugLineRecsDisposed = 0;

/// Замер перестроений строк (только в прогонах проб): wall-наносекунды
/// выполнения замыканий построения и число замеров.
int debugLineBuildNs = 0;
int debugLineBuildCount = 0;

/// Обнулить счётчики recognizer'ов строк (замеры/пробы).
void resetLineRecStats() {
  debugLineRecsCreated = 0;
  debugLineRecsDisposed = 0;
  debugLineBuildNs = 0;
  debugLineBuildCount = 0;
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

  /// Взять recognizer в поколение строки. Реюз: прежнее поколение
  /// того же типа в той же позиции построения (порядок спанов стабилен
  /// между пересборками строки) не пересоздаётся — колбэки просто
  /// переписываются новым замыканием у самого recognizer'а. Без этого
  /// каждый тик listenable/пересборка пересоздавал все recognizer'ы
  /// строки: медиана перестройки идентичной строки PSA 118 выросла
  /// 0,043 → 0,098 мс против базового дизайна (A/B-ревью 15.12.2026).
  /// Семантика в полёте жеста не меняется: recognizer — тот же объект,
  /// завершение вызовет актуальное замыкание.
  T adopt<T extends GestureRecognizer>(T created) {
    final idx = _retired.indexWhere((r) => r.runtimeType == T);
    if (idx >= 0) {
      final reused = _retired.removeAt(idx) as T;
      _recs.add(reused);
      return reused;
    }
    _collect(created);
    return created;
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

  bool _flushQueued = false;

  /// Освободить прежнее поколение, если по строке нет активного
    /// указателя. Диспоз только ОТЛОЖЕННЫЙ, на следующий кадр: колбэки
    /// Listener (hit-test path) доставляются РАНЬШЕ маршрутизированных
    /// recognizer'ам событий PointerRouter, и синхронный dispose в
    /// onPointerUp убивал распознаватель до доставки того же Up — тап
    /// терялся, если строка перестроилась между down и up (ревью
    /// 15.12.2026). Повторная проверка указателей внутри отложенного
  /// флаша защищает от быстрого повторного нажатия за этот кадр.
  void _flushRetired() {
    if (_retired.isEmpty || _flushQueued) return;
    _flushQueued = true;
    WidgetsBinding.instance.addPostFrameCallback((_) {
      _flushQueued = false;
      if (_pointers > 0 || _retired.isEmpty) return;
      for (final r in _retired) {
        r.dispose();
        debugLineRecsDisposed++;
      }
      _retired.clear();
    });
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
    final sw = Stopwatch()..start();
      try {
        child = widget.build();
      } finally {
        pane._recSink = prev;
      // Замер ведётся всегда, но читают его только пробы —
      // цена одного Stopwatch на строку ничтожна против построения.
      debugLineBuildNs += sw.elapsedMicroseconds * 1000;
      debugLineBuildCount++;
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
