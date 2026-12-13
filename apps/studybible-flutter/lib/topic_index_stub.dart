/// Заглушка проверки semantic-vec для web/тестов без dart:io:
/// локального файлового индекса в браузере нет — считаем его
/// отсутствующим, экран показывает карточку «индекс не установлен»
/// (ADR 0044; io-реализация — topic_index_io.dart).
library;

bool semanticVecInstalled(String modulePath) => false;
