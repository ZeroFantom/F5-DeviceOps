import { SelectField } from '../../shared/ui/WorkspaceUi';
import { FolderSync } from 'lucide-react';
import type { Grid } from './DesktopEditor';
import { bytes } from '../../shared/stations/TelemetryUi';

import { transferTitle, type TransferMode } from './desktopTasks';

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

export function DesktopTransfer({
  profile,
  value,
  change,
  disabled,
  excluded = 0,
}: {
  profile: Profile;
  value: TransferMode;
  change: (mode: TransferMode) => void;
  disabled: boolean;
  excluded?: number;
}) {
  const block = exactBlock(profile, excluded);
  return (
    <>
      {!block && value !== 'exact' && (
        <button
          type="button"
          className="secondary desktop-sync-choice"
          disabled={disabled}
          onClick={() => change('exact')}
        >
          <FolderSync aria-hidden size={19} />
          <span>
            Точная синхронизация по эталону
            <small>
              Рекомендуем для полной раскладки{profile.archive?.folders.length ? ' с папками' : ''}
            </small>
          </span>
        </button>
      )}
      <SelectField
        label="Перенос ярлыков"
        value={value}
        disabled={disabled}
        options={[
          { value: 'positions', label: transferTitle.positions, detail: 'Расставить совпадающие ярлыки' },
          {
            value: 'copy',
            label: transferTitle.copy,
            disabled: !profile.canCopy,
            detail: 'Добавить недостающие, оставить лишние',
          },
          {
            value: 'exact',
            label: transferTitle.exact,
            disabled: !!block,
            detail: profile.archive?.folders.length
              ? 'По эталону с папками и проверкой путей'
              : 'По эталону с проверкой путей и резервной копией',
          },
        ]}
        onChange={(v) => change(v as TransferMode)}
      />
      {block ? (
        <small>{block}</small>
      ) : value === 'exact' ? (
        <small className="desktop-sync-notice" role="status">
          {exactNotice(profile.archive)}
        </small>
      ) : (
        <small>
          {value === 'copy' ? 'Недостающие ярлыки добавятся. ' : ''}Лишние ярлыки останутся на месте.
        </small>
      )}
      {profile.archive && value !== 'exact' && (
        <small>{archiveStats(profile.archive)}. Папки переносятся только при точной синхронизации.</small>
      )}
    </>
  );
}
