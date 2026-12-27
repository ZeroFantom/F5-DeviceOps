import { FolderSync } from 'lucide-react';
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
export function exactNotice(archive?: Archive | null) {
  return (
    'Координаты сохранятся. На другом разрешении агент подстроит сетку под экран. Если программы нет, ячейка останется пустой. Эталон не изменится.\n' +
    'Лишние .lnk и .url с личного и общего рабочих столов переместятся в резервную папку. ' +
    (archive?.folders.length
      ? '\n' +
        archiveStats(archive) +
        '\nАгент перенесёт папки с вложенными файлами. Перед заменой одноимённых папок сохранит их копии. Другие папки и документы останутся на месте. Файлы не запустятся.'
      : 'Остальные файлы и папки сохранятся.')
  );
}

export function exactBlock(p: Profile, excluded = 0) {
  if (!p.canCopy || p.canSync !== true || !p.grid.icons.length)
    return 'Для точной синхронизации снимите полный эталон заново после обновления агента.';
  if (excluded) return 'Для точной синхронизации включите все ярлыки в редакторе сетки.';
  return '';
}

/** Current UI offers only a complete exact transfer; historic task labels remain separate. */
export function DesktopTransfer({
  profile,
  disabled,
  revisionChanged = false,
  confirmRevision,
}: {
  profile: Profile;
  disabled: boolean;
  revisionChanged?: boolean;
  confirmRevision?: () => void;
}) {
  const block = exactBlock(profile);
  return (
    <div className="desktop-sync-mode" role="group" aria-label="Перенос ярлыков">
      <strong><FolderSync aria-hidden size={18} /> {transferTitle.exact}</strong>
      {block ? (
        <small role="alert">{block}</small>
      ) : revisionChanged ? (
        <><small role="alert">Эталон изменился. Проверьте текущий снимок перед отправкой.</small>
          <button type="button" className="secondary" disabled={disabled} onClick={confirmRevision}>
            Подтвердить актуальный эталон
          </button></>
      ) : (
        <small className="desktop-sync-notice" role="status">{exactNotice(profile.archive)}</small>
      )}
    </div>
  );
}
