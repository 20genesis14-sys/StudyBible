import 'package:flutter/widgets.dart';

/// Отключение кэша строки: компиляционный флаг для замеров «до/после»
/// (ADR 0030, шаг 5). Запуск:
/// `flutter test --dart-define=STUDYBIBLE_NO_RENDER_CACHE=true` —
/// все строки строятся мимо кэша, поведение как до ADR 0030.
const bool kRenderCacheDisabled = bool.fromEnvironment(
  'STUDYBIBLE_NO_RENDER_CACHE',
);

/// Кэш рецептов строк главы (ADR 0030).
///
/// Спаны главы пересоздавались на каждый `setState` экрана — тик слова
/// при чтении вслух стоил пересборки тысяч спанов. Запись кэша —
/// неизменяемый рецепт (экземпляр `ReaderLine` с замыканием построения);
/// recognizer'ами владеет State самой строки, поэтому выселение и
/// очистка кэша ничего не утилизируют: use-after-dispose невозможен
/// по построению. Попадание возвращает тот же экземпляр виджета —
/// `Element.updateChild` не перестраивает строку.
class ChapterLineCache {
  ChapterLineCache([this.cap = kLineLruCap]);

  /// Жёсткий потолок записей строк на панель (2026-12-14, DECISIONS
  /// «Mobile memory bounds»). Самая длинная глава помещается; сверх
  /// потолка выселяется самая старая запись — рецепт, не ресурс.
  static const int kLineLruCap = 512;

  /// Потолок записей этого экземпляра (у peek-кэша свой, меньший).
  final int cap;

  final Map<String, Widget> _lines = {};

  int _hits = 0;
  int _misses = 0;

  /// Суммарные попадания по всем экземплярам кэша (диагностика/замеры:
  /// экземпляр кэша — частное поле экрана, наружу смотрит статистика
  /// класса).
  static int totalHits = 0;
  static int totalMisses = 0;

  /// Обнулить суммарные счётчики (замеры).
  static void resetTotalStats() {
    totalHits = 0;
    totalMisses = 0;
  }

  /// Число живых записей (диагностика/тесты).
  int get length => _lines.length;

  /// Попадания в кэш (диагностика/замеры, ADR 0030 шаг 5).
  int get hits => _hits;

  /// Промахи при обращении по ключу (диагностика/замеры).
  int get misses => _misses;

  /// Обнулить счётчики попаданий (замеры).
  void resetStats() {
    _hits = 0;
    _misses = 0;
  }

  /// Виджет записи или null (промах).
  Widget? get(String key) {
    final line = _lines.remove(key);
    if (line != null) {
      // Попадание — прикосновение к LRU: ключ уходит в MRU.
      _lines[key] = line;
      _hits++;
      totalHits++;
    } else {
      _misses++;
      totalMisses++;
    }
    return line;
  }

  /// Положить рецепт строки; прежняя запись с тем же ключом или самая
  /// старая сверх потолка просто забывается (ресурсов у записи нет).
  void put(String key, Widget widget) {
    _lines.remove(key);
    if (_lines.length >= cap) {
      _lines.remove(_lines.keys.first);
    }
    _lines[key] = widget;
  }

  /// Выселить запись (стих стал динамическим, запись устарела).
  void evict(String key) {
    _lines.remove(key);
  }

  /// Очистить весь кэш (смена сигнатуры рендера, завершение свайпа
  /// для peek-кэша).
  void clear() {
    _lines.clear();
  }
}
