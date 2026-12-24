import { downloadBlob } from '../../shared/files/download';
import { limits } from '../../config/runtime';
import { askConfirm } from '../../shared/ui/ActionDialog';
import {
  ArrowUp,
  ChevronRight,
  Copy,
  Download,
  Eye,
  File,
  FileArchive,
  FileImage,
  FileText,
  Folder as FolderIcon,
  FolderInput,
  FolderPlus,
  FolderTree,
  HardDrive,
  LockKeyhole,
  MoreHorizontal,
  Pencil,
  Search,
  Trash2,
  Upload,
  X,
} from 'lucide-react';
import { Pagination } from '../../shared/ui/Pagination';
import {
  NasTree,
  useNasTree,
  filesUrl,
  join,
  protectedPath,
  validName,
  validPath,
  within,
  type Listing as Folder,
  type Entry,
} from './NasTree';
import './NasFiles.css';
import { useEffect, useRef, useState } from 'react';
import { readAdmin, writeAdmin, ApiError, messageOf, adminTransfer } from '../../shared/api/api';
import type { Session } from '../../shared/api/api';

interface Props {
  club: string;
  local: boolean;
  busy: boolean;
  setBusy: (value: boolean) => void;
  session: Session;
  onExpire: () => void;
}
type Action = 'rename' | 'move' | 'copy' | 'delete';
interface TrashEntry {
  id: string;
  path: string;
  directory: boolean;
  bytes: number | null;
  deletedAt: string;
}
interface Trash {
  entries: TrashEntry[];
  truncated: boolean;
  skipped: number;
}
const actionLabels: Record<Action, string> = {
  rename: 'Переименовать',
  move: 'Переместить',
  copy: 'Копировать',
  delete: 'Удалить',
};
interface Preview {
  kind: 'text' | 'png';
  content: string;
  bytes: number;
}
type BatchAction = 'move' | 'copy' | 'delete';
interface BatchResult {
  name: string;
  state: 'ok' | 'error' | 'unknown' | 'skipped';
  detail: string;
}
const previewable = (e: Entry) =>
  !e.directory &&
  e.bytes != null &&
  (/\.png$/i.test(e.name)
    ? e.bytes <= 2 * 1024 ** 2
    : /\.(txt|log|json|csv|ini|cfg|xml|md|yaml|yml)$/i.test(e.name) && e.bytes <= 64 * 1024);
function PngPreview({ content }: { content: string }) {
  const ref = useRef<HTMLCanvasElement>(null),
    [error, setError] = useState(false);
  useEffect(() => {
    let cancelled = false;
    setError(false);
    void (async () => {
      try {
        const bytes = Uint8Array.from(atob(content), (c) => c.charCodeAt(0));
        const bitmap = await createImageBitmap(new Blob([bytes], { type: 'image/png' }));
        try {
          if (cancelled || !ref.current) return;
          const canvas = ref.current;
          const scale = Math.min(1, 900 / bitmap.width, 600 / bitmap.height);
          canvas.width = Math.max(1, Math.round(bitmap.width * scale));
          canvas.height = Math.max(1, Math.round(bitmap.height * scale));
          canvas.getContext('2d')?.drawImage(bitmap, 0, 0, canvas.width, canvas.height);
        } finally {
          bitmap.close();
        }
      } catch {
        if (!cancelled) setError(true);
      }
    })();
    return () => {
      cancelled = true;
    };
  }, [content]);
  return (
    <>
      {error && <p role="alert">Не удалось декодировать PNG.</p>}
      <canvas ref={ref} aria-label="Предпросмотр PNG" hidden={error} />
    </>
  );
}
const query = (values: Record<string, string>) => new URLSearchParams(values).toString();
function size(value: number | null) {
  if (value === null) return '—';
  const unit = Math.max(0, Math.min(4, Math.floor(Math.log(Math.max(1, value)) / Math.log(1024))));
  return (
    (value / 1024 ** unit).toLocaleString('ru-RU', { maximumFractionDigits: 1 }) +
    ' ' +
    ['Б', 'КиБ', 'МиБ', 'ГиБ', 'ТиБ'][unit]
  );
}
const date = (v: string) =>
  new Date(v).toLocaleString('ru-RU', {
    day: '2-digit',
    month: '2-digit',
    year: '2-digit',
    hour: '2-digit',
    minute: '2-digit',
  });
const fileIcon = (e: Entry) =>
  e.directory
    ? FolderIcon
    : /\.(zip|rar|7z|gz)$/i.test(e.name)
      ? FileArchive
      : /\.(jpg|jpeg|png|gif|webp)$/i.test(e.name)
        ? FileImage
        : previewable(e)
          ? FileText
          : File;
const copyable = (e: Entry) => !e.directory && (e.bytes == null || e.bytes <= limits.storageUpload);
const actions = { rename: Pencil, move: FolderInput, copy: Copy, delete: Trash2 };

export function NasFiles({ club, local, busy, setBusy, session, onExpire }: Props) {
  const [path, setPath] = useState(''),
    [folder, setFolder] = useState<Folder | null>(null),
    [filter, setFilter] = useState(''),
    [name, setName] = useState(''),
    [epoch, setEpoch] = useState(0);
  const [operation, setOperation] = useState<{ entry: Entry; action: Action; destination: string } | null>(
      null,
    ),
    [directDelete, setDirectDelete] = useState(false),
    [sort, setSort] = useState('name'),
    [trashOpen, setTrashOpen] = useState(false),
    [trash, setTrash] = useState<Trash | null>(null);
  const [loading, setLoading] = useState(true),
    [error, setError] = useState(''),
    [notice, setNotice] = useState('');
  const [selected, setSelected] = useState<string[]>([]),
    [batch, setBatch] = useState<{ action: BatchAction; destination: string } | null>(null),
    [results, setResults] = useState<BatchResult[]>([]),
    [preview, setPreview] = useState<{ name: string; data: Preview } | null>(null);
  const [dir, setDir] = useState(''),
    [creating, setCreating] = useState(false),
    [showFolders, setShowFolders] = useState(false),
    [more, setMore] = useState('');
  const [page, setPage] = useState(0),
    [pageSize, setPageSize] = useState(12),
    [trashPage, setTrashPage] = useState(0);
  const dialog = useRef<HTMLDialogElement>(null);
  const tree = useNasTree(club, session, onExpire, folder, epoch);
  const upload = useRef<HTMLInputElement>(null),
    active = useRef<AbortController | null>(null);
  useEffect(() => {
    setResults([]);
    setPreview(null);
    setSelected([]);
    setBatch(null);
    setNotice('');
    setPage(0);
    setMore('');
  }, [club, path]);
  useEffect(() => () => active.current?.abort(), []);
  useEffect(() => {
    const c = new AbortController();
    setFolder(null);
    setOperation(null);
    setDirectDelete(false);
    setSelected([]);
    setBatch(null);
    setPreview(null);
    setLoading(true);
    setError('');
    setFilter('');
    readAdmin<Folder>(filesUrl(club, path), session, c.signal)
      .then((result) => {
        if (!c.signal.aborted) {
          if (result.path !== path) throw Error('Получена другая папка.');
          setFolder(result);
        }
      })
      .catch((e) => {
        if (!c.signal.aborted) {
          if (e instanceof ApiError && e.status === 401) onExpire();
          else setError(messageOf(e));
        }
      })
      .finally(() => {
        if (!c.signal.aborted) setLoading(false);
      });
    return () => c.abort();
  }, [club, path, session, epoch, onExpire]);
  useEffect(() => {
    if (loading || busy || creating || operation || batch || preview || selected.length) return;
    const c = new AbortController();
    let pending = false;
    const timer = window.setInterval(async () => {
      if (document.hidden || pending || active.current) return;
      pending = true;
      try {
        const next = await readAdmin<Folder>(filesUrl(club, path), session, c.signal);
        if (!c.signal.aborted && !active.current && next.path === path) {
          setFolder(next);
          if (!folder) setError('');
        }
        if (trashOpen && !c.signal.aborted && !active.current) await readTrash(c.signal);
      } catch (e) {
        if (!c.signal.aborted && e instanceof ApiError && e.status === 401) onExpire();
      } finally {
        pending = false;
      }
    }, 15000);
    return () => {
      c.abort();
      window.clearInterval(timer);
    };
  }, [
    club,
    path,
    session,
    loading,
    busy,
    creating,
    operation,
    batch,
    preview,
    selected.length,
    trashOpen,
    onExpire,
  ]);
  async function run(action: (signal: AbortSignal) => Promise<void>) {
    if (active.current) return;
    const c = new AbortController();
    active.current = c;
    setBusy(true);
    setError('');
    setNotice('');
    try {
      await action(c.signal);
    } catch (e) {
      if (!c.signal.aborted) {
        if (e instanceof ApiError && e.status === 401) onExpire();
        else setError(messageOf(e));
      }
    } finally {
      if (active.current === c) active.current = null;
      if (!c.signal.aborted) setBusy(false);
    }
  }
  async function uploadFile() {
    const f = upload.current?.files?.[0];
    if (!f) return;
    if (upload.current) upload.current.value = '';
    if (!folder || !validPath(join(path, f.name)) || protectedPath(join(path, f.name))) {
      setError('Недопустимый путь загрузки.');
      return;
    }
    if (f.size > limits.storageUpload) {
      setError('Лимит загрузки — 2 ГиБ.');
      return;
    }
    if (!(await askConfirm('Загрузить «' + f.name + '» в «' + (path || 'Корень') + '»?'))) return;
    void run(async (signal) => {
      await adminTransfer('/storage/upload?' + query({ club, path, name: f.name }), session.token, {
        method: 'POST',
        body: f,
        signal,
        headers: { 'Content-Type': 'application/octet-stream' },
      });
      if (!signal.aborted) {
        setNotice('Файл загружен.');
        setEpoch((v) => v + 1);
      }
    });
  }
  function download(e: Entry) {
    if (e.directory) return;
    if (e.bytes !== null && e.bytes > limits.storageDownload) {
      setError('Лимит скачивания — 512 МиБ.');
      return;
    }
    void run(async (signal) => {
      const response = await adminTransfer(
        '/storage/download?' + query({ club, path: join(path, e.name) }),
        session.token,
        { signal },
      );
      const data = await response.blob();
      if (signal.aborted) return;
      downloadBlob(e.name, data);
      setNotice('Файл передан браузеру для сохранения.');
    });
  }
  function showPreview(e: Entry) {
    if (!previewable(e) || protectedPath(join(path, e.name))) return;
    setPreview(null);
    void run(async (signal) => {
      const data = await readAdmin<Preview>(
        '/storage/preview?' + query({ club, path: join(path, e.name) }),
        session,
        signal,
      );
      if (!signal.aborted) setPreview({ name: e.name, data });
    });
  }
  function toggle(name: string) {
    setSelected((old) =>
      old.includes(name)
        ? old.filter((x) => x !== name)
        : old.length < limits.storageBatch
          ? [...old, name]
          : old,
    );
  }
  function beginBatch(action: BatchAction) {
    setError('');
    setOperation(null);
    setBatch({ action, destination: path });
  }
  async function executeBatch() {
    if (!batch || !folder || !selected.length || selected.length > limits.storageBatch || invalid) return;
    const entries = folder.entries.filter(
      (e) => selected.includes(e.name) && !protectedPath(join(path, e.name)),
    );
    if (entries.length !== selected.length || (batch.action === 'copy' && entries.some((e) => e.directory)))
      return;
    const destination = batch.destination;
    if (batch.action !== 'delete' && protectedPath(destination)) return;
    if (
      !(await askConfirm(
        actionLabels[batch.action] +
          ' ' +
          entries.length +
          ' объектов' +
          (batch.action === 'delete' ? ' в корзину' : ' в ' + (destination || 'корень хранилища')) +
          '?\n' +
          entries.map((e) => e.name).join('\n'),
      ))
    )
      return;
    const action = batch.action;
    setResults([]);
    void run(async (signal) => {
      const outcomes: BatchResult[] = [];
      let stop = false;
      for (const e of entries) {
        if (signal.aborted) return;
        if (stop) {
          outcomes.push({ name: e.name, state: 'skipped', detail: 'Операция не запускалась' });
          continue;
        }
        try {
          await writeAdmin(
            '/storage/file-action?' + query({ club }),
            session,
            {
              path: join(path, e.name),
              action,
              destination: action === 'delete' ? null : join(destination, e.name),
              expectedModified: e.modified,
              directory: e.directory,
              confirmed: true,
            },
            signal,
          );
          outcomes.push({ name: e.name, state: 'ok', detail: 'Выполнено' });
        } catch (error) {
          if (signal.aborted) return;
          if (error instanceof ApiError && error.status === 401) {
            onExpire();
            return;
          }
          const rejected = error instanceof ApiError && [400, 403, 404, 409].includes(error.status);
          outcomes.push({ name: e.name, state: rejected ? 'error' : 'unknown', detail: messageOf(error) });
          if (!rejected) stop = true;
        }
        setResults([...outcomes]);
      }
      if (signal.aborted) return;
      setResults(outcomes);
      setNotice(
        'Обработано: ' +
          outcomes.filter((x) => x.state === 'ok').length +
          ' из ' +
          entries.length +
          '. Проверьте результаты ниже.',
      );
      setEpoch((v) => v + 1);
      if (trashOpen) {
        setTrash(null);
        await readTrash(signal);
      }
    });
  }
  function begin(e: Entry, action: Action) {
    if (protectedPath(join(path, e.name))) return;
    setBatch(null);
    setError('');
    setDirectDelete(false);
    setDir(path);
    setOperation({ entry: e, action, destination: action === 'copy' ? 'Копия ' + e.name : e.name });
  }
  async function readTrash(signal: AbortSignal) {
    const result = await readAdmin<Trash>('/storage/trash?' + query({ club }), session, signal);
    if (!signal.aborted) setTrash(result);
  }
  function openTrash() {
    setTrashOpen(true);
    setTrash(null);
    void run(readTrash);
  }
  async function changeTrash(entry: TrashEntry, action: 'restore' | 'purge') {
    if (
      !(await askConfirm(
        (action === 'restore'
          ? 'Восстановить в исходный путь «'
          : 'Окончательно удалить без возможности восстановления «') +
          entry.path +
          '»?',
      ))
    )
      return;
    void run(async (signal) => {
      await writeAdmin(
        '/storage/trash-action?' + query({ club }),
        session,
        { id: entry.id, action, confirmed: true },
        signal,
      );
      if (signal.aborted) return;
      setNotice(action === 'restore' ? 'Объект восстановлен.' : 'Объект окончательно удалён.');
      setTrash(null);
      setEpoch((v) => v + 1);
      await readTrash(signal);
    });
  }
  async function modify() {
    if (!operation || !folder || invalid) return;
    const { entry, action, destination } = operation,
      source = join(path, entry.name);
    const target = action === 'delete' ? null : join(dir, destination.trim());
    if (protectedPath(source) || (target !== null && (!target || protectedPath(target)))) return;
    const direct = action === 'delete' && directDelete;
    if (
      !(await askConfirm(
        direct
          ? 'Удалить «' + source + '» без корзины F5? Восстановление средствами F5 невозможно.'
          : actionLabels[action] +
              ' «' +
              source +
              '»' +
              (target ? ' → «' + target + '»' : ' в корзину F5') +
              '?',
      ))
    )
      return;
    void run(async (signal) => {
      await writeAdmin(
        '/storage/file-action?' + query({ club }),
        session,
        {
          path: source,
          action: direct ? 'delete-permanent' : action,
          destination: target,
          expectedModified: entry.modified,
          directory: entry.directory,
          confirmed: true,
          ...(direct ? { permanentConfirmed: true } : {}),
        },
        signal,
      );
      if (!signal.aborted) {
        setOperation(null);
        setDirectDelete(false);
        setNotice(
          direct
            ? 'Объект удалён без корзины F5.'
            : action === 'delete'
              ? 'Объект перемещён в корзину.'
              : 'Операция завершена.',
        );
        setEpoch((v) => v + 1);
        if (trashOpen) {
          setTrash(null);
          await readTrash(signal);
        }
      }
    });
  }
  const parts = path ? path.split('/') : [],
    rows = (folder?.entries || [])
      .filter((e) => e.name.toLowerCase().includes(filter.toLowerCase()))
      .sort(
        (a, b) =>
          Number(b.directory) - Number(a.directory) ||
          (sort === 'modified'
            ? Date.parse(b.modified) - Date.parse(a.modified)
            : sort === 'size'
              ? (b.bytes ?? 0) - (a.bytes ?? 0)
              : a.name.localeCompare(b.name, 'ru', { numeric: true })),
      );
  const current = Math.min(page, Math.max(0, Math.ceil(rows.length / pageSize) - 1));
  const visible = rows.slice(current * pageSize, (current + 1) * pageSize);
  const selectable = visible
    .filter((e) => validPath(join(path, e.name)) && !protectedPath(join(path, e.name)))
    .slice(0, limits.storageBatch);
  const all = selectable.length > 0 && selectable.every((e) => selected.includes(e.name));
  function selectPage() {
    const names = selectable.map((e) => e.name);
    setSelected((old) =>
      all
        ? old.filter((item) => !names.includes(item))
        : Array.from(new Set([...old, ...names])).slice(0, limits.storageBatch),
    );
  }
  const chosen = operation
    ? [operation.entry]
    : (folder?.entries ?? []).filter((e) => selected.includes(e.name));
  const blocked = chosen.filter((e) => e.directory).map((e) => join(path, e.name));
  const action = operation?.action ?? batch?.action;
  const picker = action === 'copy' || action === 'move';
  const destination = batch?.destination ?? dir;
  const inPlace = destination === path;
  const modal = !!action || creating;
  const readOnly = protectedPath(path),
    writable = !readOnly && !busy && !loading && !!folder;
  const trashIndex = Math.min(trashPage, Math.max(0, Math.ceil((trash?.entries.length ?? 0) / 10) - 1));
  const invalid = (() => {
    if (!modal || action === 'delete') return '';
    if (!creating && (protectedPath(destination) || blocked.some((p) => within(destination, p))))
      return 'Выберите другую папку.';
    if (batch && inPlace) return 'Выберите другую папку.';
    if (picker && !tree.nodes.has(destination))
      return tree.problems.has(destination) ? 'Нет доступа к папке.' : 'Проверяем папку…';
    const filenames = creating
      ? [name.trim()]
      : operation
        ? [operation.destination.trim()]
        : chosen.map((e) => e.name);
    const target = creating ? path : destination;
    for (const filename of filenames) {
      if (!validName(filename) || !validPath(join(target, filename)) || protectedPath(join(target, filename)))
        return 'Проверьте имя и длину пути.';
      if (target === path && folder?.entries.some((e) => e.name.toLowerCase() === filename.toLowerCase()))
        return 'Такое имя уже занято.';
    }
    return '';
  })();
  useEffect(() => {
    if (modal && !dialog.current?.open) dialog.current?.showModal();
    else if (!modal) dialog.current?.close();
  }, [modal]);
  function cancel() {
    if (busy) return;
    setBatch(null);
    setOperation(null);
    setCreating(false);
    setDirectDelete(false);
    setError('');
  }
  function navigate(to: string) {
    if (busy || modal || (to && !validPath(to))) return;
    if (to === path && !folder && !loading) setEpoch((v) => v + 1);
    setShowFolders(false);
    setTrashOpen(false);
    setPath(to);
  }
  function choose(to: string) {
    if (batch) {
      setBatch({ ...batch, destination: to });
      return;
    }
    if (!operation) return;
    // Preserve the name when copying across folders. Never discard an explicit rename.
    const preferred = (parent: string) =>
      operation.action === 'copy' && parent === path ? 'Копия ' + operation.entry.name : operation.entry.name;
    if (operation.destination === preferred(dir)) setOperation({ ...operation, destination: preferred(to) });
    setDir(to);
  }
  function create() {
    if (!writable || invalid) return;
    void run(async (signal) => {
      await writeAdmin('/storage/folder?' + query({ club }), session, { path, name: name.trim() }, signal);
      if (signal.aborted) return;
      setCreating(false);
      setName('');
      setEpoch((v) => v + 1);
      setNotice('Папка создана.');
    });
  }
  const treeProps = { tree, busy, current: path, loading, local };
  const filesTitle = local ? 'Файлы сервера' : 'Файлы NAS';
  const heading = creating ? 'Новая папка' : action ? actionLabels[action] : '';
  const resultLabel = { ok: 'Готово', error: 'Отклонено', unknown: 'Не подтверждено', skipped: 'Пропущено' };
  return (
    <section className="panel nas-files" aria-label={filesTitle}>
      <header className="nas-head">
        <h2>{filesTitle}</h2>
        <div className="nas-actions">
          <button
            className="secondary"
            disabled={busy}
            aria-expanded={trashOpen}
            onClick={() => (trashOpen ? setTrashOpen(false) : openTrash())}
          >
            <Trash2 size={16} />
            {trashOpen ? 'Закрыть корзину' : 'Корзина'}
          </button>
          {!readOnly && (
            <>
              <button
                className="secondary"
                disabled={!writable}
                onClick={() => {
                  setError('');
                  setName('');
                  setCreating(true);
                }}
              >
                <FolderPlus size={16} />
                Создать папку
              </button>
              <input ref={upload} type="file" aria-label="Выбрать файл" hidden onChange={uploadFile} />
              <button disabled={!writable} onClick={() => upload.current?.click()}>
                <Upload size={16} />
                Загрузить
              </button>
            </>
          )}
        </div>
      </header>
      {trashOpen && (
        <section className="nas-bin">
          <h3>{local ? 'Корзина' : 'Корзина SMB'}</h3>
          {trash ? (
            <>
              {(trash.truncated || trash.skipped > 0) && (
                <p role="status">Неполный список. Пропущено {trash.skipped} записей.</p>
              )}
              {trash.entries.length === 0 ? (
                <p>Корзина пуста.</p>
              ) : (
                trash.entries.slice(trashIndex * 10, (trashIndex + 1) * 10).map((e) => (
                  <article key={e.id} className="nas-trash-row">
                    <div>
                      <strong>{e.path}</strong>
                      <small>
                        {e.directory ? 'Папка' : size(e.bytes)} · {date(e.deletedAt)}
                      </small>
                    </div>
                    <div className="nas-actions">
                      <button
                        className="secondary"
                        disabled={busy}
                        aria-label={'Восстановить ' + e.path}
                        onClick={() => changeTrash(e, 'restore')}
                      >
                        Восстановить
                      </button>
                      <button
                        className="secondary"
                        disabled={busy}
                        aria-label={'Окончательно удалить ' + e.path}
                        onClick={() => changeTrash(e, 'purge')}
                      >
                        Окончательно удалить
                      </button>
                    </div>
                  </article>
                ))
              )}
              {trash.entries.length > 10 && (
                <Pagination
                  label="Страницы корзины"
                  total={trash.entries.length}
                  page={trashIndex}
                  size={10}
                  onPage={setTrashPage}
                />
              )}
            </>
          ) : (
            <p>{busy ? 'Читаем корзину…' : 'Корзина недоступна.'}</p>
          )}
        </section>
      )}
      {results.length > 0 && !modal && (
        <section className="nas-batch-results" aria-live="polite">
          <div className="section-heading">
            <h3>Результаты массовой операции</h3>
            <button className="secondary" disabled={busy} onClick={() => setResults([])}>
              Закрыть результаты
            </button>
          </div>
          {results.map((r) => (
            <p key={r.name}>
              <strong>{r.name}</strong> ·{' '}
              <span className={r.state === 'ok' ? 'online' : 'muted'}>{resultLabel[r.state]}</span>
              {r.state !== 'ok' && ' · ' + r.detail}
            </p>
          ))}
        </section>
      )}
      {preview && (
        <section className="nas-preview">
          <div className="section-heading">
            <h3>
              {preview.name} · {size(preview.data.bytes)}
            </h3>
            <button type="button" className="secondary" onClick={() => setPreview(null)}>
              Закрыть предпросмотр
            </button>
          </div>
          {preview.data.kind === 'text' ? (
            <pre>{preview.data.content}</pre>
          ) : (
            <PngPreview content={preview.data.content} />
          )}
        </section>
      )}
      {!modal && (
        <>
          {busy && <p role="status">Операция выполняется…</p>}
          {error && <p role="alert">{error}</p>}
          {notice && (
            <p role="status" className="online">
              {notice}
            </p>
          )}
        </>
      )}
      <div className="nas-layout">
        <button
          type="button"
          className="secondary nas-mobile"
          aria-expanded={showFolders}
          onClick={() => setShowFolders(!showFolders)}
        >
          <FolderTree size={16} />
          Папки
        </button>
        <div className="nas-rail" data-open={showFolders}>
          <h3>Папки</h3>
          <NasTree {...treeProps} selected={path} choose={navigate} />
        </div>
        <div className="nas-browser">
          <div className="nas-controls">
            <nav className="nas-crumb" aria-label="Путь к папке">
              <button
                className="nas-icon"
                aria-label="На уровень выше"
                title="На уровень выше"
                disabled={busy || !path}
                onClick={() => navigate(parts.slice(0, -1).join('/'))}
              >
                <ArrowUp size={16} />
              </button>
              <button className="nas-link" disabled={busy} onClick={() => navigate('')}>
                <HardDrive size={15} />
                Корень
              </button>
              {parts.map((p, i) => (
                <span key={i}>
                  <ChevronRight size={13} />
                  <button
                    className="nas-link"
                    title={p}
                    disabled={busy}
                    onClick={() => navigate(parts.slice(0, i + 1).join('/'))}
                  >
                    {p}
                  </button>
                </span>
              ))}
            </nav>
            <label className="nas-search">
              <Search size={15} />
              <input
                type="search"
                placeholder="Поиск в папке"
                aria-label="Поиск файлов"
                value={filter}
                onChange={(e) => {
                  setFilter(e.target.value);
                  setSelected([]);
                  setPage(0);
                }}
              />
            </label>
            <select
              aria-label="Сортировка"
              value={sort}
              onChange={(e) => {
                setSort(e.target.value);
                setPage(0);
              }}
            >
              <option value="name">По имени</option>
              <option value="modified">По дате</option>
              <option value="size">По размеру</option>
            </select>
          </div>
          {readOnly && (
            <small className="nas-note">
              <LockKeyhole size={14} />
              Служебный каталог · только чтение
            </small>
          )}
          {selected.length > 0 && (
            <div className="nas-selection">
              <strong>
                Выбрано {selected.length} / {limits.storageBatch}
              </strong>
              {(['copy', 'move', 'delete'] as const).map((a) => {
                const Icon = actions[a],
                  label = a === 'delete' ? 'В корзину' : actionLabels[a],
                  noCopy = a === 'copy' && chosen.some((e) => !copyable(e));
                return (
                  <button
                    type="button"
                    className="secondary"
                    key={a}
                    aria-label={label + ' · ' + selected.length}
                    disabled={busy || noCopy}
                    title={noCopy ? 'Можно копировать только файлы до 2 ГиБ' : label}
                    onClick={() => beginBatch(a)}
                  >
                    <Icon size={15} />
                    {label}
                  </button>
                );
              })}
              <button
                type="button"
                className="nas-icon"
                aria-label="Снять выбор"
                title="Снять выбор"
                disabled={busy}
                onClick={() => setSelected([])}
              >
                <X size={15} />
              </button>
            </div>
          )}
          {loading ? (
            <p role="status">Читаем каталог…</p>
          ) : (
            folder && (
              <>
                {folder.truncated && <small className="nas-note">Показаны первые 2000 записей.</small>}
                {!rows.length ? (
                  <div className="nas-empty">
                    <FolderIcon size={30} />
                    {filter ? 'Совпадений нет' : 'Папка пуста'}
                  </div>
                ) : (
                  <>
                    <div className="nas-list" key={path + '/' + current + '/' + pageSize}>
                      <table aria-label="Содержимое папки">
                        <thead>
                          <tr>
                            <th>
                              <input
                                type="checkbox"
                                aria-label={'Выбрать видимые (до ' + limits.storageBatch + ')'}
                                title={'Выбрать видимые (до ' + limits.storageBatch + ')'}
                                disabled={
                                  busy ||
                                  !selectable.length ||
                                  (selected.length >= limits.storageBatch && !all)
                                }
                                checked={all}
                                onChange={selectPage}
                              />
                            </th>
                            <th>Название</th>
                            <th>Размер</th>
                            <th>Изменён</th>
                            <th>Действия</th>
                          </tr>
                        </thead>
                        <tbody>
                          {visible.map((e) => {
                            const full = join(path, e.name),
                              restricted = protectedPath(full),
                              allowed = validPath(full),
                              marked = selected.includes(e.name),
                              FileIcon = fileIcon(e);
                            const canPreview = previewable(e) && !restricted;
                            const primary = canPreview ? 'Предпросмотр' : 'Скачать';
                            return (
                              <tr key={e.name} data-selected={marked} data-open={more === e.name}>
                                <td>
                                  <input
                                    type="checkbox"
                                    aria-label={'Выбрать ' + e.name}
                                    checked={marked}
                                    disabled={
                                      busy ||
                                      restricted ||
                                      !allowed ||
                                      (selected.length >= limits.storageBatch && !marked)
                                    }
                                    onChange={() => toggle(e.name)}
                                  />
                                </td>
                                <td>
                                  <button
                                    className="nas-name nas-link"
                                    title={e.name}
                                    aria-label={
                                      (e.directory ? 'Открыть папку ' : primary + ' файл ') + e.name
                                    }
                                    disabled={busy || !allowed}
                                    onClick={() =>
                                      e.directory ? navigate(full) : canPreview ? showPreview(e) : download(e)
                                    }
                                  >
                                    <FileIcon
                                      size={18}
                                      className={e.directory ? 'nas-dir' : 'nas-fileicon'}
                                    />
                                    <span>{e.name}</span>
                                    {restricted && <LockKeyhole size={13} />}
                                  </button>
                                  <small className="nas-meta">
                                    {!e.directory && size(e.bytes) + ' · '}
                                    {date(e.modified)}
                                  </small>
                                </td>
                                <td>{size(e.bytes)}</td>
                                <td>{date(e.modified)}</td>
                                <td>
                                  <div className="nas-line">
                                    {canPreview && (
                                      <button
                                        type="button"
                                        className="nas-icon"
                                        aria-label={'Предпросмотр ' + e.name}
                                        title="Предпросмотр"
                                        disabled={busy || !allowed}
                                        onClick={() => showPreview(e)}
                                      >
                                        <Eye size={16} />
                                      </button>
                                    )}
                                    {!e.directory && (
                                      <button
                                        type="button"
                                        className="nas-icon"
                                        aria-label={'Скачать ' + e.name}
                                        title="Скачать"
                                        disabled={busy || !allowed}
                                        onClick={() => download(e)}
                                      >
                                        <Download size={16} />
                                      </button>
                                    )}
                                    {!restricted && (
                                      <>
                                        <button
                                          type="button"
                                          className="nas-icon nas-more"
                                          aria-label={'Действия с ' + e.name}
                                          aria-expanded={more === e.name}
                                          onClick={() => setMore(more === e.name ? '' : e.name)}
                                        >
                                          <MoreHorizontal size={17} />
                                        </button>
                                        <div className="nas-commands">
                                          {(['rename', 'copy', 'move', 'delete'] as const)
                                            .filter((a) => a !== 'copy' || copyable(e))
                                            .map((a) => {
                                              const Icon = actions[a];
                                              return (
                                                <button
                                                  type="button"
                                                  className="nas-icon"
                                                  key={a}
                                                  aria-label={actionLabels[a] + ' ' + e.name}
                                                  title={actionLabels[a]}
                                                  disabled={busy || !allowed}
                                                  onClick={() => begin(e, a)}
                                                >
                                                  <Icon size={16} />
                                                  <span>{actionLabels[a]}</span>
                                                </button>
                                              );
                                            })}
                                        </div>
                                      </>
                                    )}
                                  </div>
                                </td>
                              </tr>
                            );
                          })}
                        </tbody>
                      </table>
                    </div>
                    {rows.length > 12 && (
                      <Pagination
                        total={rows.length}
                        page={current}
                        size={pageSize}
                        onPage={setPage}
                        onSize={(n) => {
                          setPage(0);
                          setPageSize(n);
                        }}
                        label="Страницы файлов"
                      />
                    )}
                  </>
                )}
              </>
            )
          )}
        </div>
      </div>
      <dialog
        ref={dialog}
        className="nas-dialog"
        aria-label={heading}
        onCancel={(e) => {
          e.preventDefault();
          cancel();
        }}
      >
        {modal && (
          <form
            onSubmit={(e) => {
              e.preventDefault();
              if (creating) create();
              else if (batch) executeBatch();
              else modify();
            }}
          >
            <div className="nas-dialog-head">
              <h3>{heading}</h3>
              <button
                type="button"
                className="nas-icon"
                aria-label="Закрыть окно"
                disabled={busy}
                onClick={cancel}
              >
                <X size={17} />
              </button>
            </div>
            {!creating && (
              <strong>{operation ? operation.entry.name : 'Выбрано объектов · ' + chosen.length}</strong>
            )}
            {picker && (
              <>
                <span>Папка назначения</span>
                <NasTree {...treeProps} selected={destination} choose={choose} blocked={blocked} />
                <strong className="nas-destination">
                  <FolderInput size={16} />
                  Корень{destination && ' / ' + destination.split('/').join(' / ')}
                </strong>
              </>
            )}
            {(creating || (operation && action !== 'delete')) && (
              <label>
                {creating ? 'Имя новой папки' : 'Новое имя'}
                <input
                  autoFocus={!picker}
                  required
                  maxLength={255}
                  value={creating ? name : operation?.destination}
                  disabled={busy}
                  onChange={(e) =>
                    creating
                      ? setName(e.target.value)
                      : operation && setOperation({ ...operation, destination: e.target.value })
                  }
                />
              </label>
            )}
            {action === 'delete' && (
              <>
                <p>Объекты попадут в корзину F5. Удалять можно только пустые папки и файлы.</p>
                {operation && (
                  <label className="check-label">
                    <input
                      type="checkbox"
                      checked={directDelete}
                      disabled={busy}
                      onChange={(e) => setDirectDelete(e.target.checked)}
                    />
                    Удалить без корзины F5
                  </label>
                )}
                {directDelete && operation && (
                  <p role="alert">Восстановление средствами F5 будет невозможно.</p>
                )}
              </>
            )}
            {batch && <small>Операции выполняются по очереди. Завершённые действия сохранятся.</small>}
            {busy && <p role="status">Операция выполняется…</p>}
            {error ? <p role="alert">{error}</p> : invalid && <small>{invalid}</small>}
            <div className="nas-actions">
              <button type="button" className="secondary" disabled={busy} onClick={cancel}>
                Отмена
              </button>
              <button type="submit" disabled={busy || !!invalid || !folder}>
                {creating
                  ? 'Создать'
                  : batch
                    ? 'Выполнить для выбранных'
                    : action === 'delete'
                      ? directDelete
                        ? 'Удалить без корзины'
                        : 'В корзину'
                      : heading}
              </button>
            </div>
          </form>
        )}
      </dialog>
    </section>
  );
}
