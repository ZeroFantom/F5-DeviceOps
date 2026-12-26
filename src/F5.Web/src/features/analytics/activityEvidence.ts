export type HintState = 'likely-occupied' | 'likely-idle' | 'unknown';
export const activityLabels: Record<HintState, string> = {
  'likely-occupied': 'Вероятно занят', 'likely-idle': 'Вероятно простаивает', unknown: 'Неизвестно',
};
export const activityReasons: Record<string, string> = {
  'foreground-game': 'Распознана активная игра в переднем плане',
  'low-stable-load': 'Низкая стабильная нагрузка; сейчас известная игра и активное приложение не наблюдаются',
  'connection-incomplete': 'Нет полной связи с Agent и Service',
  'usage-stale': 'Нет свежего отчёта об активности',
  'desktop-unavailable': 'Рабочий стол недоступен или заблокирован',
  'hardware-missing': 'Нет измерений оборудования',
  'hardware-stale': 'Измерения оборудования устарели',
  'load-missing': 'Неполные измерения CPU/GPU',
  'game-without-active-foreground': 'Игра наблюдается, но нет активной игры на переднем плане',
  'foreground-app': 'Приложение на переднем плане, занятость неясна',
  'insufficient-history': 'Недостаточно непрерывных измерений за несколько минут',
  'load-not-low-stable': 'Нагрузка высокая или нестабильная, причина неизвестна',
};
