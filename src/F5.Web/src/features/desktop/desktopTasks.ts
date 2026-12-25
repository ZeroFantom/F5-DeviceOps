/** Shared by the desktop wizard and the desktop section of station policies. */
export const transferTitle = {
  positions: 'Только сетка',
  copy: 'Ярлыки и сетка · оставить лишние',
  exact: 'Точная синхронизация',
};
export type TransferMode = keyof typeof transferTitle;

/** Only an explicit exact transfer may remove shortcuts outside the reference. */
export function shortcutOptions(mode: TransferMode) {
  return mode === 'exact' ? { includeContent: true, exact: true } : { includeContent: mode === 'copy' };
}

export const desktopJobNames: Record<string, string> = {
  'apply-content-exact': transferTitle.exact,
  'apply-content-exact-edited': transferTitle.exact + ' и имена',
  'apply-edited': 'Расстановка и имена',
  'apply-content-edited': 'Ярлыки и имена · оставить лишние',
  capture: 'Снять сетку',
  'capture-content': 'Снять эталон',
  apply: 'Расстановка',
  'apply-content': transferTitle.copy,
  repair: 'Ремонт с карантином',
  'repair-only': 'Ремонт',
  'wallpaper-desktop': 'Обои',
  'wallpaper-lock': 'Экран блокировки',
  'wallpaper-both': 'Оба экрана',
};

export const desktopStates: Record<string, string> = {
  queued: 'Отправляем',
  delivered: 'Выполняется',
  completed: 'Завершено',
  partial: 'Частично',
  failed: 'Ошибка',
  expired: 'Нет ответа',
  cancelled: 'Отменено',
};

export const screenNames = { desktop: 'Рабочий стол', lock: 'Экран блокировки', both: 'Оба экрана' };
export type Screen = keyof typeof screenNames;
export type SlideCounts = { desktopSlideCount?: number; lockSlideCount?: number };

/** A single JPEG in the browser is only the cover when the source has a slideshow. */
export function backgroundTitle(screen: Screen, source?: SlideCounts): string {
  if (screen === 'both' && (source?.desktopSlideCount || source?.lockSlideCount))
    return backgroundTitle('desktop', source) + ', ' + backgroundTitle('lock', source);
  const count = screen === 'desktop' ? source?.desktopSlideCount : source?.lockSlideCount;
  return screenNames[screen] + (count ? ' · слайд-шоу целиком (кадров — ' + count + ')' : '');
}
