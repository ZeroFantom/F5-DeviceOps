import { useEffect, useRef, useState } from 'react';
import { AppWindow, Check, Gamepad2, Search, X } from 'lucide-react';
import { Pagination } from '../../shared/ui/Pagination';
import { softwareNames } from '../stations/software/StationSoftware';
import { maySuggestSteamShortcut } from '../stations/software/GameInventoryLabels';
import type { Grid } from './DesktopEditor';

export type Program = { name: string; target: string };
type Entry = { key: string; state: string; installPath?: string | null };
export type Inventory = {
  sample?: {
    at: string;
    components?: Entry[];
    launchers?: Entry[] | null;
    additionalLaunchers?: Entry[] | null;
    games?: { name: string; launcher: string; productId?: string | null; evidence?: string | null; drive?: string | null }[];
  } | null;
};

export function desktopTargets(grid: Grid, sample?: Inventory['sample']) {
  const targets = new Map<string, Program>();
  function add(name: string, target?: string | null) {
    if (!target || !name || target.length > 260) return;
    if (
      !/^[a-z]:\\[^\\]+\\.+\.exe$/i.test(target) &&
      !/^steam:\/\/(?:rungameid|run)\/[1-9]\d{0,18}\/?$/i.test(target)
    )
      return;
    const key = target.toLowerCase();
    if (!targets.has(key)) targets.set(key, { name, target });
  }
  // Prefer the latest software inventory, then registered programs and paths from the saved PC.
  const stamp = Date.parse(sample?.at || '');
  if (sample && stamp <= Date.now() + 60000 && stamp >= Date.now() - 3600000) {
    for (const entry of [
      ...(sample.launchers || []),
      ...(sample.additionalLaunchers || []),
      ...(sample.components || []),
    ]) {
      if (entry.state === 'installed') add(softwareNames[entry.key] || entry.key, entry.installPath);
    }
    for (const game of sample.games || []) {
      if (maySuggestSteamShortcut(game))
        add(game.name, 'steam://rungameid/' + game.productId);
    }
  }
  for (const item of grid.programs || []) add(item.name, item.target);
  for (const icon of grid.icons) add(icon.key.replace(/\.(lnk|url)$/i, ''), icon.originalTarget);
  return Array.from(targets.values()).sort((a, b) => a.name.localeCompare(b.name, 'ru', { numeric: true }));
}

export function ProgramPicker({
  programs,
  pc,
  steam,
  value,
  disabled,
  choose,
}: {
  programs: Program[];
  pc: string;
  steam: boolean;
  value: string;
  disabled: boolean;
  choose: (path: string) => void;
}) {
  const ref = useRef<HTMLDialogElement>(null),
    [query, setQuery] = useState(''),
    [page, setPage] = useState(0);
  const candidates = programs.filter((p) => p.target.startsWith('steam:') === steam);
  const rows = candidates.filter((p) =>
    (p.name + ' ' + p.target).toLowerCase().includes(query.trim().toLowerCase()),
  );
  const Icon = steam ? Gamepad2 : AppWindow,
    size = 8,
    index = Math.min(page, Math.max(0, Math.ceil(rows.length / size) - 1));
  const caption = steam ? 'Игры Steam' : 'Программы';
  useEffect(() => {
    if (disabled) ref.current?.close();
  }, [disabled]);
  function pick(path: string) {
    if (disabled) return;
    ref.current?.close();
    choose(path);
  }
  return (
    <>
      <button
        type="button"
        className="secondary desk-pick"
        disabled={disabled}
        onClick={() => {
          setQuery('');
          setPage(0);
          ref.current?.showModal();
          ref.current?.querySelector('input')?.focus();
        }}
      >
        <Icon size={16} />
        {steam ? 'Выбрать игру Steam' : 'Выбрать программу'}
      </button>
      <dialog
        className="desk-app-dialog"
        ref={ref}
        aria-label={caption + ' · ' + pc}
        onClick={(e) => {
          if (e.target === ref.current) ref.current.close();
        }}
      >
        <div>
          <div className="section-heading">
            <h3>
              {caption} · {pc}
            </h3>
            <button
              type="button"
              className="secondary"
              aria-label="Закрыть список программ"
              onClick={() => ref.current?.close()}
            >
              <X size={16} />
            </button>
          </div>
          <label className="desk-filter">
            <Search size={16} />
            <input
              aria-label="Найти по имени или пути"
              placeholder="Название или путь"
              type="search"
              value={query}
              onChange={(e) => {
                setQuery(e.target.value);
                setPage(0);
              }}
              onKeyDown={(e) => {
                if (e.key === 'Enter' && rows.length === 1) {
                  e.preventDefault();
                  pick(rows[0].target);
                }
              }}
            />
          </label>
          <div className="desk-app-list">
            {rows.slice(index * size, (index + 1) * size).map((p) => {
              const active = value.toLowerCase() === p.target.toLowerCase();
              return (
                <button
                  type="button"
                  key={p.target}
                  className="secondary"
                  aria-pressed={active}
                  onClick={() => pick(p.target)}
                >
                  <Icon size={18} />
                  <span>
                    <b>{p.name}</b>
                    <small>{p.target}</small>
                  </span>
                  {active && <Check size={16} />}
                </button>
              );
            })}
            {!rows.length && (
              <p role="status">
                {candidates.length
                  ? 'Совпадений нет.'
                  : steam
                    ? 'Нет обнаруженных игр Steam. Можно указать ссылку вручную.'
                    : 'Обновите значки и пути с эталонного ПК или введите путь вручную.'}
              </p>
            )}
          </div>
          {rows.length > size && (
            <Pagination
              label="Страницы программ"
              total={rows.length}
              page={index}
              size={size}
              onPage={setPage}
            />
          )}
        </div>
      </dialog>
    </>
  );
}
