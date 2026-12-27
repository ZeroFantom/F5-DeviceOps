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

export interface AiModelProgress {
  phase: string;
  startedAt: string;
  bytesReceived?: number | null;
  totalBytes?: number | null;
}
const phases: Record<string, string> = {
  checking: 'Проверяем локальный движок',
  'runtime-download': 'Скачиваем LM Studio',
  verifying: 'Проверяем целостность пакета',
  extracting: 'Распаковываем LM Studio',
  bootstrap: 'Устанавливаем LM Studio',
  starting: 'Запускаем локальный движок',
  'model-download': 'Скачиваем базовую модель Qwen',
  'model-check': 'Проверяем модель на диске',
  loading: 'Загружаем модель в память',
  inference: 'Формируем ответ',
  'extra-model-download': 'Скачиваем расширенную модель',
  'cache-transfer': 'Получаем расширенную модель из кэша клуба',
};
/** All time/byte claims come from one observed report, never a guessed completion deadline. */
export function modelProgressView(progress?: AiModelProgress | null, at?: string | null) {
  if (!progress || typeof progress.phase !== 'string' || typeof progress.startedAt !== 'string' || typeof at !== 'string' || !Object.hasOwn(phases, progress.phase)) return null;
  const elapsed = Math.floor((Date.parse(at) - Date.parse(progress.startedAt)) / 1000);
  if (!Number.isFinite(elapsed) || elapsed < 0 || elapsed > 7200) return null;
  const time = elapsed < 60 ? `${elapsed} с` : `${Math.floor(elapsed / 60)} мин ${elapsed % 60} с`;
  const n = progress.bytesReceived, total = progress.totalBytes;
  const known = progress.phase === 'runtime-download' && n != null && total != null &&
    Number.isSafeInteger(n) && Number.isSafeInteger(total) && n >= 0 && total > 0 && n <= total && total <= 16 * 1024 ** 3;
  const format = (v: number) => (v / 1024 ** 2).toLocaleString('ru-RU', { maximumFractionDigits: 1 });
  return { label: phases[progress.phase], time, percent: known ? Math.floor(n / total * 100) : null,
    bytes: known ? `${format(n)} / ${format(total)} МиБ` : null };
}
