import { useEffect, useEffectEvent, useRef, useState, type Dispatch, type SetStateAction } from 'react';
import { ImagePlus, Monitor, X } from 'lucide-react';
import { Picture, raster, shellIconName, type Grid } from '../desktop/DesktopEditor';
import { DesktopTransfer, layoutGrid, type Archive } from '../desktop/DesktopTransfer';
import {
  backgroundTitle,
  screenNames,
  type Screen,
  type SlideCounts,
  type TransferMode,
} from '../desktop/desktopTasks';
import { date } from '../../shared/stations/TelemetryUi';
import { FeatureSwitch, SelectField } from '../../shared/ui/WorkspaceUi';
import './PolicyDesktop.css';

export type DesktopDraft = {
  sourceId: string;
  capturedAt: string;
  transfer: TransferMode;
  image: string;
  file: string;
  screen: Screen;
  uploading: boolean;
  profileBackgrounds: '' | Screen;
  skipGrid: boolean;
};
export const emptyDesktop: DesktopDraft = {
  sourceId: '',
  capturedAt: '',
  transfer: 'positions',
  image: '',
  file: '',
  screen: 'desktop',
  uploading: false,
  profileBackgrounds: '',
  skipGrid: false,
};
export type DesktopProfile = SlideCounts & {
  sourceId: string;
  sourceName: string;
  capturedAt: string;
  canCopy?: boolean;
  canSync?: boolean;
  archive?: Archive | null;
  contentCount?: number;
  grid: Grid;
  hasDesktop?: boolean;
  hasLock?: boolean;
};
export type DesktopTask = {
  id: string;
  agentId: string;
  kind: string;
  state: string;
  summary?: string | null;
  createdAt: string;
};
export type DesktopData = { profiles: DesktopProfile[]; tasks: DesktopTask[] };

const screens = (Object.keys(screenNames) as Screen[]).map((value) => ({ value, label: screenNames[value] }));

// The list endpoint includes cell positions, without the icon images from the full editor.
function ShortcutMap({ grid }: { grid: Grid }) {
  return (
    <svg
      className="policy-shortcut-map"
      viewBox={'0 0 ' + grid.width + ' ' + grid.height}
      role="img"
      aria-label={'Сетка ярлыков · ' + grid.width + ' × ' + grid.height}
    >
      {grid.icons.map((icon) => (
        <rect
          key={icon.key}
          width={grid.stepX * 0.66}
          height={grid.stepY * 0.66}
          rx={grid.stepX * 0.15}
          fill={icon.folder ? '#ffce74' : undefined}
          x={icon.x + grid.stepX * 0.17}
          y={icon.y + grid.stepY * 0.17}
        >
          <title>{icon.key}</title>
        </rect>
      ))}
      {grid.systemIcons?.map((icon) => (
        <circle
          key={icon.key}
          cx={icon.x + grid.stepX / 2}
          cy={icon.y + grid.stepY / 2}
          r={Math.min(grid.stepX, grid.stepY) / 3}
          fill="#8fcee8"
        >
          <title>{shellIconName(icon.key)}</title>
        </circle>
      ))}
    </svg>
  );
}

export function PolicyDesktop({
  data,
  value,
  onChange,
  disabled,
}: {
  data: DesktopData | null;
  value: DesktopDraft;
  onChange: Dispatch<SetStateAction<DesktopDraft>>;
  disabled: boolean;
}) {
  const [error, setError] = useState('');
  const input = useRef<HTMLInputElement>(null),
    pending = useRef<File | null>(null);
  const profiles = data?.profiles || [];
  const profile = profiles.find((p) => p.sourceId === value.sourceId);
  const selected = !!value.sourceId;
  const savedScreens = screens.filter((s) =>
    s.value === 'both'
      ? profile?.hasDesktop && profile.hasLock
      : s.value === 'desktop'
        ? profile?.hasDesktop
        : profile?.hasLock,
  );
  const current =
    profile && profile.capturedAt === value.capturedAt && (value.transfer === 'positions' || profile.canCopy);
  function choose(id: string) {
    const next = profiles.find((p) => p.sourceId === id);
    if (id && !next) return;
    const onlyPhotos = !!next && !next.grid.icons.length;
    const backgrounds = onlyPhotos ? (next.hasDesktop ? (next.hasLock ? 'both' : 'desktop') : 'lock') : '';
    onChange((prev) => ({
      ...prev,
      sourceId: id,
      capturedAt: next?.capturedAt || '',
      transfer: !onlyPhotos && next?.canCopy ? 'copy' : 'positions',
      profileBackgrounds: backgrounds,
      skipGrid: onlyPhotos,
      ...(onlyPhotos ? { image: '', file: '' } : {}),
    }));
  }
  function clear() {
    pending.current = null;
    setError('');
    onChange((prev) => ({ ...prev, image: '', file: '', screen: 'desktop', uploading: false }));
  }
  useEffect(() => {
    if (!value.uploading) pending.current = null;
  }, [value.uploading]);
  const cancelPending = useEffectEvent(() => {
    if (pending.current) {
      pending.current = null;
      onChange((prev) => (prev.uploading ? { ...prev, image: '', file: '', uploading: false } : prev));
    }
  });
  useEffect(() => () => cancelPending(), []);
  async function upload(file?: File) {
    if (!file || disabled) return;
    pending.current = file;
    setError('');
    onChange((prev) => ({
      ...prev,
      uploading: true,
      image: '',
      file: file.name,
      profileBackgrounds: '',
      skipGrid: false,
    }));
    try {
      const image = await raster(file, true);
      if (pending.current !== file) return;
      onChange((prev) =>
        prev.uploading && prev.file === file.name ? { ...prev, image, uploading: false } : prev,
      );
    } catch {
      if (pending.current !== file) return;
      setError('Не удалось открыть изображение. Выберите PNG, JPEG или WebP до 20 МиБ и 48 Мп.');
      onChange((prev) =>
        prev.uploading && prev.file === file.name ? { ...prev, file: '', image: '', uploading: false } : prev,
      );
    }
  }
  return (
    <section className="policy-block policy-desktop">
      <h3>
        <Monitor size={18} aria-hidden="true" />
        Рабочий стол
      </h3>
      <div className="policy-desktop-fields">
        <div>
          <SelectField
            label="Эталон рабочего стола"
            value={value.sourceId}
            disabled={disabled || value.uploading || (!selected && !profiles.length)}
            options={[
              { value: '', label: 'Не менять' },
              ...(selected && !profile
                ? [
                    {
                      value: value.sourceId,
                      label: data ? 'Эталон недоступен' : 'Проверяем эталон…',
                      disabled: true,
                    },
                  ]
                : []),
              ...profiles.map((p) => ({
                value: p.sourceId,
                label: p.sourceName,
                detail: date(p.capturedAt) + ' · ярлыков ' + p.grid.icons.length,
                disabled: !p.grid.icons.length && !p.hasDesktop && !p.hasLock,
              })),
            ]}
            onChange={choose}
          />
          {!selected ? (
            <small>
              {!data
                ? 'Получаем эталоны…'
                : profiles.length
                  ? 'Ярлыки, сетка и фоны'
                  : 'Нет сохранённых эталонов'}
            </small>
          ) : !data ? (
            <small role="status">Проверяем выбранную версию…</small>
          ) : !current ? (
            <div className="policy-desktop-alert" role="alert">
              {profile ? 'Эталон изменился.' : 'Эталон больше недоступен.'}
              <button
                type="button"
                className="secondary"
                disabled={disabled}
                onClick={() => choose(profile?.sourceId || '')}
              >
                {profile ? 'Выбрать новую версию' : 'Сбросить выбор'}
              </button>
            </div>
          ) : (
            <div className="policy-desktop-preview">
              <ShortcutMap grid={layoutGrid(profile)} />
              <div>
                <small>
                  <time dateTime={profile.capturedAt}>{date(profile.capturedAt)}</time> · ярлыков{' '}
                  {profile.grid.icons.length}
                </small>
                {value.profileBackgrounds && !!profile.grid.icons.length && (
                  <div className="policy-desktop-mode">
                    <FeatureSwitch
                      label="Перенести сетку"
                      checked={!value.skipGrid}
                      disabled={disabled}
                      onChange={(enabled) =>
                        onChange((prev) => ({
                          ...prev,
                          skipGrid: !enabled,
                        }))
                      }
                    />
                    Перенести сетку
                  </div>
                )}
                {value.skipGrid && <span>Только фоны</span>}
              </div>
            </div>
          )}
          {current && !value.skipGrid && (
            <DesktopTransfer
              profile={profile}
              value={value.transfer}
              disabled={disabled}
              change={(transfer) => onChange((prev) => ({ ...prev, transfer }))}
            />
          )}
        </div>
        <div>
          {current && !!savedScreens.length && (
            <SelectField
              label="Фоны из эталона"
              value={value.profileBackgrounds}
              disabled={disabled || value.uploading}
              options={[
                { value: '', label: 'Не переносить', disabled: !profile.grid.icons.length },
                ...savedScreens.map(({ value }) => ({ value, label: backgroundTitle(value, profile) })),
              ]}
              onChange={(choice) =>
                onChange((prev) => ({
                  ...prev,
                  profileBackgrounds: choice as DesktopDraft['profileBackgrounds'],
                  skipGrid: !!choice && prev.skipGrid,
                  ...(choice ? { image: '', file: '' } : {}),
                }))
              }
            />
          )}
          {(!current || !!profile.grid.icons.length) && (
            <div className="policy-desktop-file">
              <span className="ui-field-label">
                {value.profileBackgrounds ? 'Заменить фоны файлом' : 'Обои'}
              </span>
              <input
                ref={input}
                hidden
                type="file"
                aria-label="Файл обоев"
                accept="image/png,image/webp,image/jpeg"
                disabled={disabled}
                onChange={(e) => {
                  void upload(e.currentTarget.files?.[0]);
                  e.currentTarget.value = '';
                }}
              />
              <div>
                <button
                  type="button"
                  className="secondary"
                  aria-label={value.file ? 'Заменить обои' : 'Выбрать обои'}
                  onClick={() => input.current?.click()}
                  disabled={disabled}
                  title={value.file || undefined}
                >
                  <ImagePlus size={16} aria-hidden="true" />
                  <span>{value.file || 'Выбрать обои'}</span>
                </button>
                {(value.file || value.uploading) && (
                  <button
                    type="button"
                    className="secondary"
                    aria-label="Убрать обои"
                    title="Убрать обои"
                    disabled={disabled}
                    onClick={clear}
                  >
                    <X size={16} aria-hidden="true" />
                  </button>
                )}
              </div>
            </div>
          )}
          {error ? (
            <small className="policy-desktop-alert" role="alert">
              {error}
            </small>
          ) : value.uploading ? (
            <small role="status">Подготавливаем изображение…</small>
          ) : value.image ? (
            <div className="policy-desktop-preview">
              <Picture data={value.image} wallpaper />
              <SelectField
                label="Куда применить обои"
                value={value.screen}
                disabled={disabled}
                options={screens}
                onChange={(screen) =>
                  onChange((prev) => ({ ...prev, screen: screen as DesktopDraft['screen'] }))
                }
              />
            </div>
          ) : value.profileBackgrounds ? null : (
            <small>PNG, JPEG или WebP · до 20 МиБ</small>
          )}
        </div>
      </div>
    </section>
  );
}
