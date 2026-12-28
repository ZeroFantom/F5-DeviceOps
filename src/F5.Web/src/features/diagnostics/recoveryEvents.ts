/** Только зарегистрированные события станции. Код отказа нельзя считать подтверждением ремонта. */
const labels = new Map([
  ['server-address-recovered', 'Служба сохранила новый адрес доверенного сервера'],
  ['result-delivery-failed', 'Сервер не подтвердил результат задания'],
  ['ssh-repair-completed', 'Завершена настройка SSH после обновления'],
  ['ssh-repair-conflict', 'Обнаружен конфликт настройки SSH'],
  ['ssh-repair-failed', 'Настройка SSH не подтверждена'],
  ['ssh-repair-rollback', 'Настройки SSH возвращены после ошибки'],
  ['ssh-repair-rollback-failed', 'Не подтверждён возврат настроек SSH'],
  ['software-failed', 'Не удалось передать опись ПО'],
  ['software-completed', 'Сервер принял опись ПО'],
  ['rgb-openrgb-fallback', 'Подсветка ПК переключена на OpenRGB'],
  ['updater-agent-resume-failed', 'Не подтверждён запуск агента после обновления'],
]);

export function recoveryTitle(code: string) {
  return labels.get(code);
}

export interface StationEvent {
  id: string;
  source: string;
  code: string;
  at: string;
  jobId: string | null;
  received: string;
}

/** Сохраняет порядок выдачи сервера. Обычные фоновые описи не вытесняют сведения об отказах. */
export function recoveryHistory(events: StationEvent[]) {
  const history: StationEvent[] = [];
  let waitingForInventory = false;
  for (let i = events.length - 1; i >= 0; i--) {
    const event = events[i];
    if (!recoveryTitle(event.code)) continue;
    if (event.code === 'software-completed') {
      if (event.source !== 'service' || !waitingForInventory) continue;
      waitingForInventory = false;
    }
    if (event.source === 'service' && event.code === 'software-failed') waitingForInventory = true;
    history.push(event);
  }
  return history.slice(-6).reverse();
}
