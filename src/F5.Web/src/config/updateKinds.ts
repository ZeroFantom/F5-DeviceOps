import { commandId } from './commands.ts';

/** Запуск установщика этих приложений требует готовности повышенного рабочего процесса. */
export const elevatedUpdates: ReadonlySet<string> = new Set([
  commandId.UpdateGhub,
  commandId.UpdateNvidiaApp,
  commandId.UpdateNvidiaDriver,
]);

/** Допустимые виды сценариев импорта. Обновление Steam также поддерживает запись шагов. */
export const scenarioUpdates: ReadonlySet<string> = new Set([...elevatedUpdates, commandId.UpdateSteam]);
