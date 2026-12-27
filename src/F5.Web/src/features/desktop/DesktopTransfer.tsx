import { FolderSync } from 'lucide-react';
import { FeatureSwitch } from '../../shared/ui/WorkspaceUi';
import type { Grid } from './DesktopEditor';
import { bytes } from '../../shared/stations/TelemetryUi';

import { transferTitle } from './desktopTasks';

export type Archive = {
  folders: { key: string; x: number; y: number }[];
  bytes: number;
  fileCount: number;
  excluded: number;
};
type Profile = { canCopy?: boolean; canSync?: boolean; grid: Grid; archive?: Archive | null };
export function layoutGrid(p: Profile): Grid {
  if (!p.archive) return p.grid;
  return {
    ...p.grid,
    icons: [...p.grid.icons, ...p.archive.folders.map(({ key, x, y }) => ({ key, x, y, folder: true }))],
  };
}
export function archiveStats(a: Archive) {
  return (
    'Папок ' +
    a.folders.length +
    ' · файлов ' +
    a.fileCount +
    ' · ' +
    bytes(a.bytes) +
    (a.excluded ? ' · пропущено ' + a.excluded : '')
  );
}
export function exactNotice(archive?: Archive | null, alignToGrid = true) {
  const placement = alignToGrid
    ? 'Ярлыки будут выровнены по свободным ячейкам сетки получателя. На другом разрешении позиции подстроятся под рабочую область. '
    : 'Свободное размещение: при совпадающей рабочей области позиции сохраняются, при другом размере пропорционально масштабируются в её пределах. Если место занято или Проводник меняет позиции, операция остановится; агент попытается восстановить исходное состояние. ';
  return (
    placement + 'Если программы нет, её ярлык не создаётся. Эталон не изменится.\n' +
    'Лишние .lnk и .url с личного и общего рабочих столов переместятся в резервную папку. ' +
    (archive?.folders.length
      ? '\n' +
        archiveStats(archive) +
        '\nАгент перенесёт папки с вложенными файлами. Перед заменой одноимённых папок сохранит их копии. Другие папки и документы останутся на месте. Файлы не запустятся.'
      : 'Остальные файлы и папки сохранятся.')
  );
}

export function exactBlock(p: Profile, alignToGrid = true) {
  if (!p.canCopy || p.canSync !== true || !p.grid.icons.length)
    return 'Для точной синхронизации снимите полный эталон заново после обновления агента.';
  if (!alignToGrid && p.grid.rawCoordinates !== true) return 'Для свободного размещения снимите новый полный эталон с подтверждёнными координатами Проводника.';
  return '';
}

/** Current UI offers only a complete exact transfer; historic task labels remain separate. */
export function DesktopTransfer({
  profile,
  disabled,
  alignToGrid,
  changeAlignment,
  revisionChanged = false,
  confirmRevision,
}: {
  profile: Profile;
  disabled: boolean;
  alignToGrid: boolean;
  changeAlignment: (value: boolean) => void;
  revisionChanged?: boolean;
  confirmRevision?: () => void;
}) {
  const block = exactBlock(profile,alignToGrid);
  const freePlacementBlock = exactBlock(profile,false);
  return (
    <div className="desktop-sync-mode" role="group" aria-label="Перенос ярлыков">
      <strong><FolderSync aria-hidden size={18} /> {transferTitle.exact}</strong>
      <div className="desk-switch">
        <FeatureSwitch label="Выровнять по сетке" checked={alignToGrid}
          disabled={disabled || (alignToGrid && !!freePlacementBlock)} onChange={changeAlignment} />
        Выровнять по сетке
      </div>
      {freePlacementBlock && alignToGrid && <small>Свободное размещение доступно после нового полного снимка.</small>}
      {!alignToGrid && <small>На получателях отключите в Проводнике автоматическое упорядочивание и привязку к сетке. Настройки Windows не меняются.</small>}
      {block ? (
        <small role="alert">{block}</small>
      ) : revisionChanged ? (
        <><small role="alert">Эталон изменился. Проверьте текущий снимок перед отправкой.</small>
          <button type="button" className="secondary" disabled={disabled} onClick={confirmRevision}>
            Подтвердить актуальный эталон
          </button></>
      ) : (
        <small className="desktop-sync-notice" role="status">{exactNotice(profile.archive,alignToGrid)}</small>
      )}
    </div>
  );
}
