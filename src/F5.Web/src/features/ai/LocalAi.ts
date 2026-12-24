const preparation: Record<string, string> = {
  checking: 'Проверяем локальную модель',
  installing: 'Устанавливаем LM Studio',
  starting: 'Запускаем LM Studio',
  model: 'Загружаем базовую модель',
  storage: 'Для установки LM Studio освободите 9 ГиБ',
  permissions: 'Нужен обычный профиль Windows с доступом к рабочему столу',
  'invalid-package': 'Пакет LM Studio не прошёл проверку целостности',
  'download-failed': 'Не удалось скачать LM Studio. Проверьте доступ к llmster.lmstudio.ai',
  'model-failed': 'Не удалось получить модель Qwen',
  'setup-failed': 'LM Studio пока не отвечает',
};
export const setupActive = (stage?: string) =>
  !!stage && ['checking', 'installing', 'starting', 'model'].includes(stage);
export function setupLabel(stage?: string) {
  if (!stage || !preparation[stage]) return '';
  return preparation[stage] + (setupActive(stage) ? '…' : '. Агент повторит попытку.');
}
