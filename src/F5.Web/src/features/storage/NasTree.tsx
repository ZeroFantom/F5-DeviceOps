import { useEffect, useRef, useState } from 'react';
import { ChevronRight, Folder, FolderOpen, HardDrive, LockKeyhole } from 'lucide-react';
import { ApiError, messageOf, readAdmin, type Session } from '../../shared/api/api';

export interface Entry {
  name: string;
  directory: boolean;
  bytes: number | null;
  modified: string;
}
export interface Listing {
  path: string;
  entries: Entry[];
  truncated: boolean;
}
export const join = (path: string, name: string) => (path ? path + '/' + name : name);
export const protectedPath = (p: string) =>
  ['f5-deviceops', 'f5trash'].includes(p.split('/')[0]?.toLowerCase());
export const validName = (s: string) =>
  s.length > 0 &&
  s.length <= 255 &&
  !/[. ]$|[<>:"/\\|?*\x00-\x1f\x7f-\x9f]|^(?:con|prn|aux|nul|com[1-9¹²³]|lpt[1-9¹²³])(?:\.|$)|^f5trash$|^\.f5-upload-/i.test(
    s,
  );
export const validPath = (path: string) =>
  path.length <= 1000 && path.split('/').length <= 20 && path.split('/').every(validName);
export const within = (path: string, root: string) =>
  path.toLowerCase() === root.toLowerCase() || path.toLowerCase().startsWith(root.toLowerCase() + '/');
export const filesUrl = (club: string, path: string) =>
  '/storage/files?' + new URLSearchParams({ club, path });

interface Branch {
  names: string[];
  truncated: boolean;
}
function branch(folder: Listing): Branch {
  return {
    names: folder.entries
      .filter((e) => e.directory && validPath(join(folder.path, e.name)))
      .map((e) => e.name)
      .sort((a, b) => a.localeCompare(b, 'ru', { numeric: true })),
    truncated: folder.truncated,
  };
}

// One request per expanded branch. Never walk the share recursively, fetch files or keep credentials in the tree.
export function useNasTree(
  club: string,
  session: Session,
  onExpire: () => void,
  folder: Listing | null,
  epoch: number,
) {
  const [nodes, setNodes] = useState(new Map<string, Branch>());
  const [pending, setPending] = useState<string | null>(null),
    [problems, setProblems] = useState(new Map<string, string>());
  const active = useRef<AbortController | null>(null);
  useEffect(() => {
    setNodes(new Map());
    setProblems(new Map());
    setPending(null);
    return () => {
      active.current?.abort();
      active.current = null;
    };
  }, [club, session, epoch]);
  useEffect(() => {
    if (!folder) return;
    setNodes((old) => new Map(old).set(folder.path, branch(folder)));
  }, [folder]);
  async function load(path: string) {
    if (active.current || (path && !validPath(path))) return;
    const controller = new AbortController();
    active.current = controller;
    setPending(path);
    setProblems((old) => {
      const next = new Map(old);
      next.delete(path);
      return next;
    });
    try {
      const next = await readAdmin<Listing>(filesUrl(club, path), session, controller.signal);
      if (next.path !== path) throw Error('Получена другая папка.');
      if (!controller.signal.aborted) setNodes((old) => new Map(old).set(path, branch(next)));
    } catch (e) {
      if (!controller.signal.aborted) {
        if (e instanceof ApiError && e.status === 401) onExpire();
        else setProblems((old) => new Map(old).set(path, messageOf(e)));
      }
    } finally {
      if (active.current === controller) {
        active.current = null;
        setPending(null);
      }
    }
  }
  return { nodes, load, pending, problems };
}

interface TreeProps {
  tree: ReturnType<typeof useNasTree>;
  selected: string;
  choose: (path: string) => void;
  busy: boolean;
  blocked?: string[];
  current: string;
  loading: boolean;
}

function BranchRow({
  path,
  tree,
  selected,
  choose,
  busy,
  blocked,
  current,
  loading,
}: TreeProps & { path: string }) {
  const picker = !!blocked,
    root = !path,
    active = selected === path;
  const disabled = !!blocked && (protectedPath(path) || blocked.some((p) => within(path, p)));
  const [open, setOpen] = useState(root || active || within(selected, path));
  const node = tree.nodes.get(path),
    name = path.split('/').at(-1) || 'Корень';
  const problem = !node ? tree.problems.get(path) : undefined;
  const currentBranch = current === path;
  useEffect(() => {
    if (root || active || within(selected, path)) setOpen(true);
  }, [active, selected, path]);
  useEffect(() => {
    if (open && !disabled && !node && !problem && !busy && !currentBranch && tree.pending === null)
      void tree.load(path);
  }, [open, disabled, node, problem, busy, currentBranch, tree.pending, path]);
  const Icon = root ? HardDrive : open ? FolderOpen : Folder;
  const title = path || 'Корень',
    expandable = !disabled && (!node || node.names.length > 0 || node.truncated);
  return (
    <li>
      <div className="nas-branch" data-current={active}>
        {expandable ? (
          <button
            type="button"
            className="nas-icon nas-fold"
            aria-expanded={open}
            aria-label={(open ? 'Свернуть ' : 'Развернуть ') + title}
            disabled={busy}
            onClick={() => setOpen(!open)}
          >
            <ChevronRight size={14} />
          </button>
        ) : (
          <span className="nas-placeholder" />
        )}
        <button
          type="button"
          className="nas-link"
          aria-label={(picker ? 'Выбрать папку ' : 'Открыть ') + title}
          aria-current={active ? 'location' : undefined}
          title={disabled ? 'Папка недоступна для этой операции' : title}
          disabled={busy || disabled}
          onClick={() => {
            setOpen(true);
            choose(path);
          }}
        >
          <Icon size={16} />
          <span>{name}</span>
          {protectedPath(path) && <LockKeyhole size={13} />}
        </button>
      </div>
      {expandable && open && (
        <ul>
          {problem ? (
            <li className="nas-branch-note">
              <span role="alert">{problem}</span>
              <button
                className="secondary"
                type="button"
                disabled={busy || tree.pending !== null}
                onClick={() => void tree.load(path)}
              >
                Повторить
              </button>
            </li>
          ) : !node ? (
            <li className="nas-branch-note">
              {currentBranch && !loading ? 'Папка недоступна' : 'Читаем папки…'}
            </li>
          ) : (
            <>
              {node.names.map((part) => (
                <BranchRow
                  key={part}
                  path={join(path, part)}
                  tree={tree}
                  selected={selected}
                  choose={choose}
                  busy={busy}
                  blocked={blocked}
                  current={current}
                  loading={loading}
                />
              ))}
              {node.truncated && <li className="nas-branch-note">Показана часть папок</li>}
            </>
          )}
        </ul>
      )}
    </li>
  );
}

export function NasTree(props: TreeProps & { local: boolean }) {
  return (
    <nav
      className="nas-tree"
      aria-label={props.blocked ? 'Папка назначения' : props.local ? 'Папки сервера' : 'Папки NAS'}
    >
      <ul>
        <BranchRow {...props} path="" />
      </ul>
    </nav>
  );
}
