import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { panelVersion } from '../../config/compatibility';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { useEffect, useState } from 'react';
import {
  Check,
  AppWindow,
  ArrowLeft,
  ArrowRight,
  ChevronsRight,
  History,
  ImageIcon,
  Layers,
  Send,
  Trash2,
} from 'lucide-react';
import {
  DesktopEditor,
  Picture,
  positionStyle,
  raster,
  ShortcutImage,
  SystemLayer,
  type Grid,
} from './DesktopEditor';
import { desktopTargets, type Inventory } from './DesktopTargets';
import { DesktopTransfer, exactBlock, exactNotice, layoutGrid, type Archive } from './DesktopTransfer';
import {
  backgroundTitle,
  desktopJobNames,
  desktopStates,
  screenNames,
  shortcutOptions,
  transferTitle,
  type SlideCounts,
} from './desktopTasks';
import { DataTable } from '../../shared/ui/DataTable';
import { writeAdmin } from '../../shared/api/api';
import { date } from '../../shared/stations/TelemetryUi';
import { Feedback, BlockReason, StationPicker } from '../../shared/ui/AdminUi';
import { FeatureSwitch } from '../../shared/ui/WorkspaceUi';
import { linuxMode } from '../../shared/stations/LinuxStation';
import './Desktop.css';

type Profile = SlideCounts & {
  sourceId: string;
  sourceName: string;
  capturedAt: string;
  canCopy?: boolean;
  canSync?: boolean;
  archive?: Archive | null;
  hasDesktop?: boolean;
  hasLock?: boolean;
  backdrops?: { desktop?: string | null; lock?: string | null } | null;
  grid: Grid;
};
type Job = {
  id: string;
  agentId: string;
  kind: string;
  state: string;
  summary?: string | null;
  createdAt: string;
};
type Pc = Station & {
  remoteCommands?: boolean;
  stationToolsReady?: boolean;
  snapshot?: { agentVersion?: string } | null;
};
const modes = [
  ['links', 'Ярлыки', AppWindow],
  ['picture', 'Обои', ImageIcon],
  ['both', 'Вместе', Layers],
] as const;
function screens(desktop: boolean, lock: boolean) {
  return desktop ? (lock ? 'both' : 'desktop') : lock ? 'lock' : null;
}

const slideshowWarning =
  'Если включено слайд-шоу, на сервер отправятся все изображения из выбранных для него папок. Лимит на каждый набор — 1 000 изображений и 512 МиБ.';
const folderWarning =
  'Содержимое папок, включая вложенные файлы, будет отправлено на сервер. Агент пропустит точки повторного анализа и файлы регистрации F5. Файлы не запустятся. Архив до 1 ГиБ.';
function Preview({ grid }: { grid: Grid }) {
  return (
    <div
      className="desk-mini"
      aria-label="Расположение ярлыков и папок"
      style={{
        aspectRatio: grid.width + '/' + grid.height,
        width: 'min(100%, ' + (260 * grid.width) / grid.height + 'px)',
      }}
    >
      {grid.icons.map((icon) => (
        <span
          key={icon.key}
          data-folder={icon.folder}
          title={icon.key}
          style={positionStyle(grid, icon)}
        >
          <ShortcutImage icon={icon} />
        </span>
      ))}
      <SystemLayer grid={grid} />
    </div>
  );
}

export function DesktopPanel({
  stations,
  selected,
  fresh,
  disabled,
  allowSourceSelection = false,
  ...props
}: PageProps & {
  allowSourceSelection?: boolean;
  stations: Pc[];
  selected: string[];
  fresh: boolean;
  disabled: boolean;
}) {
  const [step, setStep] = useState(0),
    [mode, setMode] = useState<(typeof modes)[number][0]>('links');
  const [fix, setFix] = useState(false),
    [gridOn, setGrid] = useState(true),
    [alignToGrid,setAlignToGrid] = useState(true);
  const [exactRevision, setExactRevision] = useState<{ source: string; capturedAt: string } | null>(null);
  const [quarantine, setQuarantine] = useState(false);
  const [removedReference, setRemovedReference] = useState<{ sourceId: string; capturedAt: string } | null>(null);
  const [sourceId, setSource] = useState(''),
    [editing, setEditing] = useState<Profile | null>(null);
  const [targets, setTargets] = useState(selected),
    [area, setArea] = useState('');
  const [file, setFile] = useState(''),
    [image, setImage] = useState(''),
    [uploading, setUploading] = useState(false);
  const [captureOpen, setCaptureOpen] = useState(false),
    [takeFolders, setTakeFolders] = useState(false);
  const [takeDesktop, setTakeDesktop] = useState(true),
    [takeLock, setTakeLock] = useState(true);
  const [useDesktop, setUseDesktop] = useState(true),
    [useLock, setUseLock] = useState(true);
  const [pictureSource, setPictureSource] = useState<'file' | 'profile' | null>(null);
  const [screen, setScreen] = useState<keyof typeof screenNames>('desktop');
  const data = useResource<{ profiles: Profile[]; tasks: Job[] }>('/desktop/layouts', props, timing.poll.job),
    m = useMutation(props);
  const busy = disabled || uploading || m.busy;
  async function cancelQueued(job: Job) {
    const name = stations.find((s) => s.id === job.agentId)?.name || job.agentId;
    if (
      job.state !== 'queued' ||
      busy ||
      !(await askConfirm(
        'Отменить задание «' + (desktopJobNames[job.kind] || job.kind) + '» на ' + name + '?',
      ))
    )
      return;
    await m.run(async () => {
      await writeAdmin('/desktop/tasks/' + job.id + '/cancel', props.session, {
        agentId: job.agentId,
        confirm: true,
      });
      data.refresh();
      m.setNotice('Задание отменено на ' + name + '.');
    });
  }
  // Ignore a successfully deleted revision until the server list confirms the deletion.
  const profiles = (data.data?.profiles || []).filter(p => !removedReference ||
    p.sourceId !== removedReference.sourceId || p.capturedAt !== removedReference.capturedAt),
    jobs = data.data?.tasks || [];
  const layout = mode !== 'picture' && gridOn,
    exact = layout,
    repair = mode !== 'picture' && !exact && fix,
    picture = mode !== 'links';
  const stationList = stations
    .filter((s) => !linuxMode(s))
    .sort((a, b) => a.name.localeCompare(b.name, 'ru', { numeric: true }));
  const current = (s: Pc) => !!s.snapshot?.agentVersion && s.snapshot.agentVersion === panelVersion();
  const available = (s: Pc) =>
    !!(s.online && current(s) && s.stationToolsReady && s.remoteCommands) &&
    !jobs.some((j) => j.agentId === s.id && ['queued', 'delivered'].includes(j.state));
  const saved = (s: Pc) => profiles.some((p) => p.sourceId === s.id);
  const options = stationList.filter((s) => allowSourceSelection || selected.includes(s.id) || saved(s));
  const source =
    sourceId ||
    (selected.length === 1 && options.some((s) => s.id === selected[0] && (saved(s) || available(s)))
      ? selected[0]
      : options.find(saved)?.id || options.find(available)?.id || '');
  const pc = stationList.find((s) => s.id === source),
    brief = profiles.find((p) => p.sourceId === source);
  useEffect(() => {
    if (removedReference && data.data && !data.data.profiles.some(p =>
      p.sourceId === removedReference.sourceId && p.capturedAt === removedReference.capturedAt)) setRemovedReference(null);
  }, [data.data, removedReference]);
  const referenceCaptureActive = jobs.some(j => j.agentId === source &&
    ['queued','delivered'].includes(j.state) && ['capture','capture-content'].includes(j.kind));
  const fromProfile =
    picture &&
    (pictureSource === 'profile' || (pictureSource === null && !!(brief?.hasDesktop || brief?.hasLock)));
  const needsProfile = layout || fromProfile;
  const detail = useResource<{ profiles: Profile[] }>(
    needsProfile && brief
      ? '/desktop/layouts?detail=' + source + '&version=' + encodeURIComponent(brief.capturedAt)
      : null,
    props,
    0,
  );
  const profile = detail.data?.profiles.find(
    (p) => p.sourceId === source && p.capturedAt === brief?.capturedAt,
  );
  const missingImages =
    profile?.grid.icons.filter((icon) => !icon.useTargetIcon && !icon.iconPng && !icon.originalIconPng) ?? [];
  const revisionChanged = !!profile && !!exactRevision &&
    (source !== exactRevision.source || profile.capturedAt !== exactRevision.capturedAt);
  const exactReason = exact && profile && (exactBlock(profile,alignToGrid) ||
    (!exactRevision || revisionChanged ? 'Эталон изменился или ожидает подтверждения. Проверьте текущий снимок.' : ''));
  function confirmExactRevision() {
    if (!profile || exactBlock(profile,alignToGrid) || busy) return;
    setSource(source);
    setExactRevision({source,capturedAt:profile.capturedAt});
    setFix(false);
    setQuarantine(false);
  }
  // The first complete displayed reference is the default. Later revisions must be explicitly reviewed.
  useEffect(() => {
    if (exact && profile && !exactRevision && !exactBlock(profile,alignToGrid) && !busy) confirmExactRevision();
  }, [exact,profile,source,exactRevision,busy,alignToGrid]);
  const photos = profile?.backdrops;
  const profileBackgrounds = screens(useDesktop && !!photos?.desktop, useLock && !!photos?.lock);
  const inventory = useResource<Inventory>(
    editing ? '/agents/' + encodeURIComponent(editing.sourceId) + '/software' : null,
    props,
    timing.poll.background,
  );
  const clubs = [...new Set(stationList.map((s) => s.club))];
  const club = needsProfile
    ? pc?.club
    : area || stationList.find((s) => selected.includes(s.id))?.club || clubs[0];
  const pool = stationList.filter((s) => s.club === club && (!needsProfile || s.id !== source));
  const ready = pool.filter(available),
    chosen = ready.filter((s) => targets.includes(s.id));
  const blocked = busy
    ? 'Выполняется запрос.'
    : !fresh || data.error || !data.data
      ? 'Проверьте связь с сервером.'
      : null;
  const captureReason =
    blocked ||
    (!pc
      ? 'Выберите ПК.'
      : !pc.online
        ? 'Для нового снимка нужен ПК в сети.'
        : !current(pc)
          ? 'Для снятия эталона нужен Agent ' + panelVersion() + '.'
          : !available(pc)
            ? 'Agent занят или недоступен.'
            : null);
  const reason =
    blocked ||
    (!layout && !repair && !picture
      ? 'Включите ремонт или перенос сетки.'
      : needsProfile && (!pc || !profile)
        ? detail.error
          ? 'Не удалось получить эталон.'
          : brief
            ? 'Загружаем эталон…'
            : 'Сначала снимите эталон.'
        : exactReason
          ? exactReason
          : fromProfile && !profileBackgrounds
            ? photos
              ? 'Выберите нужный фон.'
              : 'В эталоне нет фонов. Снимите его заново или выберите свой файл.'
            : picture && !fromProfile && !image
              ? 'Выберите изображение для обоев.'
              : null);
  const actions = [
    repair && (quarantine ? 'Ремонт с карантином' : 'Ремонт'),
    layout && transferTitle.exact + ' · ' + (alignToGrid ? 'По сетке' : 'Свободные позиции') + ' · ' + pc?.name,
    picture &&
      'Обои · ' +
        backgroundTitle((fromProfile && profileBackgrounds) || screen, fromProfile ? profile : undefined) +
        (fromProfile ? ' с ' + pc?.name : ''),
  ]
    .filter(Boolean)
    .join(' → ');
  useEffect(() => {
    setEditing(null);
    setUseDesktop(true);
    setUseLock(true);
    setCaptureOpen(false);
  }, [source]);
  useEffect(() => {
    if (!captureOpen) setTakeFolders(false);
  }, [captureOpen]);
  async function deleteReference() {
    if (!brief || busy || referenceCaptureActive) return;
    const { sourceId, sourceName, capturedAt } = brief;
    if (!(await askConfirm('Удалить эталон ' + sourceName + '?\nТолько сохранённый эталон на сервере будет удалён: сетка, ярлыки, папки и фоны в его копии. На самом ПК ничего не изменится. Уже назначенные задания продолжат выполняться.'))) return;
    await m.run(async () => {
      try {
        await writeAdmin('/desktop/layouts/delete', props.session, { sourceId, capturedAt, confirm: true });
        setRemovedReference({ sourceId, capturedAt });
        setSource('');
        setExactRevision(null);
        setEditing(null);
        setCaptureOpen(false);
        setPictureSource(null);
        m.setNotice('Эталон ' + sourceName + ' удалён.');
      } finally {
        data.refresh();
      }
    });
  }
  async function capture(metadata = false) {
    if (captureReason || (metadata && !profile)) return;
    const captureBackgrounds = screens(takeDesktop, takeLock);
    const question = metadata
      ? 'Обновить значки и пути с ' + pc?.name + '? Расстановка и ваши правки сохранятся.'
      : 'Забрать с ' +
        pc?.name +
        ' сетку и ярлыки' +
        (captureBackgrounds ? ' и фоны (' + screenNames[captureBackgrounds] + ')' : '') +
        '?' +
        (captureBackgrounds ? '\n' + slideshowWarning : '') +
        (takeFolders ? '\n' + folderWarning : '') +
        (brief ? '\nПредыдущий эталон с его папками, фонами и правками будет заменён.' : '');
    if (!(await askConfirm(question))) return;
    await m.run(async () => {
      await writeAdmin('/desktop/capture', props.session, {
        sourceId: source,
        confirm: true,
        includeContent: true,
        ...(metadata
          ? { refreshMetadata: true, capturedAt: profile!.capturedAt }
          : {
              ...(takeFolders ? { includeFolders: true } : {}),
              ...(captureBackgrounds ? { captureBackgrounds } : {}),
            }),
      });
      setSource(source);
      if (!metadata) {
        setStep(2);
        setCaptureOpen(false);
        setUseDesktop(true);
        setUseLock(true);
      }
      data.refresh();
      m.setNotice((metadata ? 'Запрошены значки и пути с ' : 'Запрошен эталон с ') + pc?.name + '.');
    });
  }
  async function save(icons: Grid['icons']) {
    if (!editing || editing.capturedAt !== profile?.capturedAt) return;
    await m.run(async () => {
      const edits = icons
        .filter((i) => !i.folder)
        .map(({ key, x, y, newKey, target, iconPng, useTargetIcon }) => ({
          key,
          x,
          y,
          newKey,
          target: target || undefined,
          iconPng,
          useTargetIcon,
        }));
      const folders = editing.archive
        ? icons.filter((i) => i.folder).map(({ key, x, y }) => ({ key, x, y }))
        : undefined;
      await writeAdmin('/desktop/edit', props.session, {
        sourceId: source,
        capturedAt: editing.capturedAt,
        icons: edits,
        folders,
      });
      setEditing(null);
      data.refresh();
      m.setNotice('Сетка сохранена. Проверьте получателей перед отправкой.');
    });
  }
  async function send(rows: Pc[], applySource = false) {
    if (reason || !rows.length || (exact && (applySource || rows.some((s) => s.id === source)))) return;
    const question =
      actions +
      ' · ' +
      rows.length +
      ' ПК\n' +
      rows.map((s) => s.name).join(', ') +
      '\n' +
      (exact
        ? 'В эталоне ярлыков · ' +
          profile!.grid.icons.length +
          '. ' +
          exactNotice(profile!.archive,alignToGrid) +
          '\nСинхронизировать рабочие столы?'
        : 'Отправить задания?');
    if (!(await askConfirm(question))) return;
    await m.run(async () => {
      for (let i = 0; i < rows.length; i += 100) {
        await writeAdmin('/desktop/rollout', props.session, {
          agentIds: rows.slice(i, i + 100).map((s) => s.id),
          confirm: true,
          ...(needsProfile ? { sourceId: source, capturedAt: profile!.capturedAt } : {}),
          ...(layout ? {...shortcutOptions('exact'),alignToGrid} : {}),
          ...(!exact
            ? {
                repair,
                quarantineMissing: repair && quarantine,
                ...(needsProfile ? { applySource } : {}),
              }
            : {}),
          ...(fromProfile
            ? { profileBackgrounds, ...(!layout ? { skipGrid: true } : {}) }
            : picture
              ? { background: { jpeg: image, target: screen } }
              : {}),
        });
        m.setNotice('Назначено на ' + Math.min(rows.length, i + 100) + ' из ' + rows.length + ' ПК.');
        data.refresh();
      }
      setStep(2);
    });
  }
  async function upload(f?: File) {
    if (!f) return;
    setUploading(true);
    m.setError('');
    setImage('');
    setFile('');
    try {
      setImage(await raster(f, true));
      setFile(f.name);
    } catch {
      m.setError('Нужен PNG, WebP или JPEG до 20 МиБ.');
    } finally {
      setUploading(false);
    }
  }
  return (
    <section className="panel desk-panel">
      <div className="section-heading">
        <h2>Рабочий стол</h2>
        <small>Сразу на ПК в сети</small>
      </div>
      <div className="desk-progress" data-step={step}>
        {['Настройка', 'Получатели', 'Результаты'].map((title, i) => (
          <span key={title} data-past={i < step} aria-current={i === step ? 'step' : undefined}>
            <b>{i < step ? <Check size={14} /> : i + 1}</b>
            {title}
          </span>
        ))}
        {!editing && (
          <button
            className="secondary"
            disabled={busy}
            onClick={() => {
              setStep(step === 2 ? 0 : 2);
              m.setNotice('');
            }}
          >
            {step === 2 ? (
              <>
                <ArrowLeft size={15} />
                Новое задание
              </>
            ) : (
              <>
                <History size={15} />
                Задания
              </>
            )}
          </button>
        )}
      </div>
      <Feedback error={data.error || m.error || (needsProfile && detail.error) || ''} notice={m.notice} />
      {step === 0 && (
        <>
          {!editing && (
            <>
              <div className="desk-modes">
                {modes.map(([key, label, Icon]) => (
                  <button
                    key={key}
                    disabled={busy}
                    aria-pressed={key === mode}
                    onClick={() => {
                      setMode(key);
                      setCaptureOpen(false);
                      m.setError('');
                      m.setNotice('');
                    }}
                  >
                    <Icon size={18} />
                    {label}
                  </button>
                ))}
              </div>
              {mode !== 'picture' && (
                <div className="toolbar">
                  <div className="desk-switch">
                    {exact ? (
                      <><Check size={18} aria-hidden="true" /> Пути проверит синхронизация</>
                    ) : (
                      <><FeatureSwitch label="Исправить пути" checked={fix} onChange={setFix} /> Исправить пути</>
                    )}
                  </div>
                  <div className="desk-switch">
                    <FeatureSwitch label="Синхронизировать ярлыки по эталону" checked={gridOn} onChange={setGrid} />
                    Синхронизировать ярлыки по эталону
                  </div>
                  {repair && (
                    <div className="desk-switch">
                      <FeatureSwitch label="В карантин, если цель не найдена" checked={quarantine} onChange={setQuarantine} />В
                      карантин, если цель не найдена
                    </div>
                  )}
                </div>
              )}
            </>
          )}
          {picture && !editing && (
            <div className="desk-photo-source" role="group" aria-label="Источник обоев">
              <button
                className="secondary"
                aria-pressed={fromProfile}
                disabled={busy}
                onClick={() => setPictureSource('profile')}
              >
                Из эталона
              </button>
              <button
                className="secondary"
                aria-pressed={!fromProfile}
                disabled={busy}
                onClick={() => setPictureSource('file')}
              >
                Свой файл
              </button>
            </div>
          )}
          {needsProfile && (
            <>
              <div className="desk-source" hidden={!!editing}>
                <label>
                  Эталон
                  <select
                    value={source}
                    onChange={(e) => { setSource(e.target.value); setExactRevision(null); }}
                    disabled={busy || !!editing}
                  >
                    <option value="" disabled>
                      Выберите станцию
                    </option>
                    {options.map((s) => (
                      <option key={s.id} value={s.id} disabled={!saved(s) && !available(s)}>
                        {s.name} · {s.club}
                        {saved(s) ? ' · сохранён' : ''}
                        {!s.online
                          ? ' · офлайн'
                          : !current(s)
                            ? ' · нужен новый Agent'
                            : !available(s)
                              ? ' · занят'
                              : ''}
                      </option>
                    ))}
                  </select>
                </label>
                {!editing && (
                  <div className="desk-source-actions">
                    <button
                      disabled={!!captureReason}
                      title={captureReason || ''}
                      className="secondary"
                      aria-expanded={captureOpen}
                      onClick={() => setCaptureOpen(!captureOpen)}
                    >
                      Снять эталон
                    </button>
                    {layout && profile && (
                      <button
                        disabled={busy || !profile.grid.icons.length}
                        onClick={() => {
                          setCaptureOpen(false);
                          setEditing(profile);
                        }}
                      >
                        Редактировать сетку
                      </button>
                    )}
                    {brief && (
                      <button type="button" className="secondary"
                        disabled={busy || referenceCaptureActive}
                        title={referenceCaptureActive ? 'Дождитесь завершения снимка эталона.' : undefined}
                        onClick={() => void deleteReference()}>
                        <Trash2 size={16} aria-hidden /> Удалить эталон
                      </button>
                    )}
                  </div>
                )}
              </div>
              {captureOpen && !editing && (
                <div className="desk-capture">
                  <div>
                    <b>Сетка и ярлыки</b>
                    <small>Можно добавить фоны Windows. Открытые окна в эталон не попадут.</small>
                  </div>
                  <div className="desk-switch">
                    <FeatureSwitch
                      label="Папки с содержимым"
                      checked={takeFolders}
                      disabled={busy}
                      onChange={setTakeFolders}
                    />
                    Папки с содержимым
                  </div>
                  <div className="desk-switch">
                    <FeatureSwitch
                      label="Снять обои рабочего стола"
                      checked={takeDesktop}
                      disabled={busy}
                      onChange={setTakeDesktop}
                    />
                    Обои рабочего стола
                  </div>
                  <div className="desk-switch">
                    <FeatureSwitch
                      label="Снять фон блокировки"
                      checked={takeLock}
                      disabled={busy}
                      onChange={setTakeLock}
                    />
                    Фон блокировки
                  </div>
                  <button disabled={!!captureReason} onClick={() => void capture()}>
                    Сохранить эталон
                  </button>
                  <small>
                    Координаты значков сохранятся без выравнивания.
                    {(takeDesktop || takeLock) && ' ' + slideshowWarning}
                  </small>
                  {takeFolders && (
                    <small className="desk-folder-warning" role="status">
                      {folderWarning}
                    </small>
                  )}
                </div>
              )}
              {!profile && !editing && captureReason && <small>{captureReason}</small>}
              {editing ? (
                <>
                  {editing.capturedAt !== profile?.capturedAt && (
                    <p role="alert">Эталон изменился. Откройте свежую версию.</p>
                  )}
                  <DesktopEditor
                    pc={editing.sourceName}
                    programs={desktopTargets(editing.grid, inventory.data?.sample)}
                    grid={layoutGrid(editing)}
                    save={(icons) => void save(icons)}
                    cancel={() => setEditing(null)}
                    busy={busy || editing.capturedAt !== profile?.capturedAt}
                  />
                </>
              ) : (
                layout &&
                profile && (
                  <div className="desk-overview">
                    <Preview grid={layoutGrid(profile)} />
                    <div>
                      <h3>
                        {pc?.name} · ярлыков {profile.grid.icons.length}
                      </h3>
                      <small>
                        {profile.grid.width} × {profile.grid.height} · {date(profile.capturedAt)}
                        {!!profile.grid.systemIcons?.length &&
                          ' · Системных значков Windows — ' +
                            profile.grid.systemIcons.length +
                            '. Видимость на ПК сохранится.'}
                      </small>
                      {!picture && (profile.hasDesktop || profile.hasLock) && (
                        <button
                          className="secondary"
                          onClick={() => {
                            setMode(profile.grid.icons.length ? 'both' : 'picture');
                            setPictureSource('profile');
                          }}
                        >
                          <ImageIcon size={16} />
                          Добавить фоны из эталона
                        </button>
                      )}
                      <DesktopTransfer
                        profile={profile}
                        disabled={busy}
                        alignToGrid={alignToGrid}
                        changeAlignment={setAlignToGrid}
                        revisionChanged={revisionChanged}
                        confirmRevision={confirmExactRevision}
                      />
                      <div className="desk-metadata">
                        <button
                          className="secondary"
                          disabled={!!captureReason}
                          title={captureReason || 'Получить значки и пути без изменения расстановки'}
                          onClick={() => void capture(true)}
                        >
                          Обновить значки и пути
                        </button>
                        <small title={missingImages.map((icon) => icon.key).join(', ')}>
                          {captureReason ||
                            (!profile.canCopy
                              ? 'Для этого эталона нужны данные с ПК.'
                              : missingImages.length
                                ? 'Без значка в эталоне · ' +
                                  missingImages.length +
                                  '. Расстановка сохранится'
                                : 'Расстановка сохранится')}
                        </small>
                      </div>
                    </div>
                  </div>
                )
              )}
            </>
          )}
          {fromProfile && photos && !editing && (
            <div className="desk-photos" role="group" aria-label="Фоны для переноса">
              {(['desktop', 'lock'] as const).map((key) => {
                const src = photos[key],
                  active = key === 'desktop' ? useDesktop : useLock,
                  change = key === 'desktop' ? setUseDesktop : setUseLock;
                return src ? (
                  <button
                    key={key}
                    type="button"
                    disabled={busy}
                    aria-pressed={active}
                    onClick={() => change(!active)}
                  >
                    <Picture data={src} wallpaper />
                    <span>
                      <i>{active && <Check size={14} />}</i>
                      {backgroundTitle(key, profile)}
                    </span>
                  </button>
                ) : (
                  <div key={key}>
                    <ImageIcon size={24} />
                    {screenNames[key]} · фон не сохранён
                  </div>
                );
              })}
            </div>
          )}
          {picture && !fromProfile && !editing && (
            <div className="desk-overview">
              {image ? (
                <Picture data={image} wallpaper />
              ) : (
                <div className="desk-placeholder">
                  <ImageIcon size={36} />
                  JPEG, PNG или WebP · до 20 МиБ
                </div>
              )}
              <div>
                <label>
                  Изображение
                  <input
                    type="file"
                    accept="image/png,image/webp,image/jpeg"
                    disabled={busy}
                    onChange={(e) => {
                      void upload(e.target.files?.[0]);
                      e.target.value = '';
                    }}
                  />
                </label>
                {file && <small>{file}</small>}
                <label>
                  Куда установить
                  <select
                    value={screen}
                    onChange={(e) => setScreen(e.target.value as keyof typeof screenNames)}
                  >
                    {Object.entries(screenNames).map(([v, n]) => (
                      <option key={v} value={v}>
                        {n}
                      </option>
                    ))}
                  </select>
                </label>
              </div>
            </div>
          )}
          {!editing && (
            <div className="desk-next">
              <BlockReason reason={reason} />
              <button
                disabled={!!reason}
                onClick={() => {
                  m.setNotice('');
                  setStep(1);
                }}
              >
                К получателям
                <ArrowRight size={16} />
              </button>
            </div>
          )}
        </>
      )}
      {step === 1 && (
        <>
          <div className="toolbar">
            <button className="secondary" disabled={busy} onClick={() => setStep(0)}>
              <ArrowLeft size={15} />
              Настройка
            </button>
            <ChevronsRight size={15} />
            <b>{actions}</b>
          </div>
          <div className="section-heading">
            <h3>
              Получатели · {chosen.length} из {ready.length}
            </h3>
            {!needsProfile && clubs.length > 1 && (
              <label>
                Клуб
                <select
                  value={club}
                  onChange={(e) => {
                    setArea(e.target.value);
                    setTargets([]);
                  }}
                >
                  {clubs.map((c) => (
                    <option key={c}>{c}</option>
                  ))}
                </select>
              </label>
            )}
          </div>
          {stationList.length < stations.length && (
            <small>Рабочий стол и обои доступны только на ПК с Windows.</small>
          )}
          <StationPicker
            stations={pool}
            available={available}
            selected={chosen.map((s) => s.id)}
            onChange={setTargets}
            disabled={busy}
          />
          {exact && <small className="desktop-sync-notice">{exactNotice(profile?.archive,alignToGrid)}</small>}
          <BlockReason
            reason={
              reason ||
              (!ready.length && (exact || !needsProfile || !pc || !available(pc))
                ? 'Нет доступных ПК с Agent ' + panelVersion() + '.'
                : '')
            }
          />
          <div className="toolbar">
            <button disabled={!!reason || !chosen.length} onClick={() => void send(chosen)}>
              <Send size={16} />
              Отправить выбранным · {chosen.length}
            </button>
            <button
              className="secondary"
              disabled={!!reason || !ready.length}
              onClick={() => void send(ready)}
            >
              Все доступные ПК · {ready.length}
            </button>
            {needsProfile && !exact && pc && (
              <button
                className="secondary"
                disabled={!!reason || !available(pc)}
                onClick={() => void send([pc], true)}
              >
                Только на эталон · {pc.name}
              </button>
            )}
          </div>
        </>
      )}
      {step === 2 && !!jobs.length && (
        <div className="desk-results" role="status">
          <strong>Задания</strong>
          <span>В работе · {jobs.filter((j) => ['queued', 'delivered'].includes(j.state)).length}</span>
          <span>Готово · {jobs.filter((j) => j.state === 'completed').length}</span>
          {jobs.some((j) => j.state === 'partial') && (
            <span className="desk-warning">
              Частично · {jobs.filter((j) => j.state === 'partial').length}
            </span>
          )}
          {jobs.some((j) => ['expired', 'failed'].includes(j.state)) && (
            <span className="desk-warning">
              Ошибки · {jobs.filter((j) => ['expired', 'failed'].includes(j.state)).length}
            </span>
          )}
        </div>
      )}
      {step === 2 &&
        (jobs.length ? (
          <DataTable listOnly columns={['ПК', 'Операция', 'Статус', 'Результат', 'Отправлено']}>
            {[...jobs].reverse().map((j) => (
              <tr key={j.id}>
                <td>{stations.find((s) => s.id === j.agentId)?.name || '—'}</td>
                <td>{desktopJobNames[j.kind] || j.kind}</td>
                <td>
                  <span className="desk-status" data-state={j.state}>
                    {desktopStates[j.state] || j.state}
                  </span>{' '}
                  {j.state === 'queued' && (
                    <button
                      type="button"
                      className="secondary"
                      disabled={busy}
                      onClick={() => void cancelQueued(j)}
                    >
                      Отменить
                    </button>
                  )}
                </td>
                <td>{j.summary || '—'}</td>
                <td>{date(j.createdAt)}</td>
              </tr>
            ))}
          </DataTable>
        ) : (
          <p>Заданий пока нет.</p>
        ))}
    </section>
  );
}
