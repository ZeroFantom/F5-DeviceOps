import { useRef, useState } from 'react';
import { CheckCheck, Layers, MoveHorizontal, X } from 'lucide-react';
import type { Group } from './types';
type Pc = { id: string; name: string; club: string };
type Props<T extends Pc> = {
  stations: T[];
  page?: T[];
  groups: Group[];
  visible: T[];
  allowed: (pc: T) => boolean;
  disabled: boolean;
  change: (ids: string[]) => void;
  manage: () => void;
};
// Numbers are station name suffixes, never row indices or IP addresses.
// A shared suffix (e.g. VIP01 and PC01) is not safe to guess.
export function matchNumbers<T extends Pc>(text: string, visible: T[]): { items: T[]; error?: string } {
  const wanted = new Set<number>();
  for (const part of text.split(/[,;]/)) {
    const match = part.match(/^\s*(\d{1,6})(?:\s*[-–—]\s*(\d{1,6}))?\s*$/);
    if (!match) return { items: [], error: 'Введите номера через запятую, например 1-5, 7, 12.' };
    const first = Number(match[1]),
      last = Number(match[2] ?? match[1]);
    if (first > last) return { items: [], error: 'Укажите диапазон от меньшего номера к большему.' };
    for (let n = first; n <= last; n++) {
      wanted.add(n);
      if (wanted.size > 100) return { items: [], error: 'Укажите не больше 100 номеров за раз.' };
    }
  }
  const matches = new Map<number, T>();
  for (const pc of visible) {
    const suffix = pc.name.trim().match(/\d+$/);
    if (!suffix || !wanted.has(Number(suffix[0]))) continue;
    const n = Number(suffix[0]);
    if (matches.has(n))
      return { items: [], error: 'Номер ' + n + ' совпал у нескольких ПК. Уточните группу в фильтрах.' };
    matches.set(n, pc);
  }
  const missing = [...wanted].filter((n) => !matches.has(n));
  if (missing.length) return { items: [], error: 'Нет в отфильтрованном списке · ' + missing.join(', ') };
  return { items: [...wanted].map((n) => matches.get(n)!) };
}

export function TargetScope<T extends Pc>({
  stations,
  visible,
  groups,
  allowed,
  disabled,
  change,
  manage,
  page,
}: Props<T>) {
  const modal = useRef<HTMLDialogElement>(null);
  const [kind, pick] = useState('range'),
    [first, from] = useState(''),
    [last, to] = useState('');
  const [numbers, enter] = useState('');
  const numbered = kind === 'range' && numbers.trim() ? matchNumbers(numbers, visible) : null;
  const start = visible.findIndex((p) => p.id === first),
    end = visible.findIndex((p) => p.id === last);
  const group = groups.find((g) => g.id === kind);
  const result = group
    ? stations.filter((p) => p.club === group.club && group.agentIds.includes(p.id))
    : kind === 'club'
      ? stations
      : kind === 'page' && page
        ? page
        : numbered
          ? numbered.items
          : kind === 'range' && start >= 0 && end >= 0
            ? visible.slice(Math.min(start, end), Math.max(start, end) + 1)
            : [];
  const ready = result.filter(allowed),
    omitted = result.length - ready.length;
  function open() {
    pick('range');
    enter('');
    from(visible[0]?.id || '');
    to(visible[0]?.id || '');
    modal.current?.showModal();
  }
  const option = (pc: T) => (
    <option key={pc.id} value={pc.id}>
      {pc.name}
    </option>
  );
  return (
    <>
      <button
        type="button"
        className="secondary target-scope"
        disabled={disabled}
        onClick={open}
        aria-haspopup="dialog"
      >
        <CheckCheck size={16} />
        Группа или диапазон
      </button>
      <dialog ref={modal} className="scope-dialog" aria-label="Получатели">
        <div className="section-heading">
          <h2>Получатели</h2>
          <button className="secondary" aria-label="Закрыть" onClick={() => modal.current?.close()}>
            <X size={16} />
          </button>
        </div>
        <div className="scope-body">
          <div className="scope-options">
            <button className="secondary" aria-pressed={kind === 'range'} onClick={() => pick('range')}>
              <MoveHorizontal size={16} />
              Диапазон ПК
            </button>
            {page && (
              <button className="secondary" aria-pressed={kind === 'page'} onClick={() => pick('page')}>
                <CheckCheck size={16} />
                Эта страница
              </button>
            )}
            <button className="secondary" aria-pressed={kind === 'club'} onClick={() => pick('club')}>
              <CheckCheck size={16} />
              Весь клуб
            </button>
            {groups.map((g) => (
              <button
                className="secondary"
                key={g.id}
                aria-pressed={kind === g.id}
                onClick={() => pick(g.id)}
              >
                <Layers size={16} />
                {g.name}
              </button>
            ))}
            <button
              className="secondary"
              onClick={() => {
                modal.current?.close();
                manage();
              }}
            >
              Настроить группы
            </button>
          </div>
          <div>
            {kind === 'range' && (
              <>
                <label className="scope-numbers">
                  Номера ПК
                  <input
                    type="text"
                    maxLength={700}
                    autoComplete="off"
                    placeholder="1-5, 7, 12"
                    value={numbers}
                    onChange={(e) => enter(e.target.value)}
                  />
                </label>
                {numbered ? (
                  <small>По цифрам в конце имени ПК с учётом фильтров.</small>
                ) : (
                  <>
                    <div className="scope-range">
                      <label>
                        От
                        <select aria-label="От" value={first} onChange={(e) => from(e.target.value)}>
                          {visible.map(option)}
                        </select>
                      </label>
                      <label>
                        До
                        <select aria-label="До" value={last} onChange={(e) => to(e.target.value)}>
                          {visible.map(option)}
                        </select>
                      </label>
                    </div>
                    <small>По текущему порядку с учётом фильтров на всех страницах.</small>
                  </>
                )}
                {numbered?.error && <p role="alert">{numbered.error}</p>}
              </>
            )}
            <h3>
              {ready.length} из {result.length} ПК
            </h3>
            <div className="scope-list">
              {result.map((p) => (
                <span key={p.id} data-disabled={!allowed(p)}>
                  {p.name}
                </span>
              ))}
            </div>
            {omitted > 0 && <p role="status">Недоступны или заняты · {omitted}. Они будут пропущены.</p>}
            {ready.length > 100 && (
              <p role="alert">За один раз можно выбрать до 100 ПК. Сократите диапазон.</p>
            )}
          </div>
        </div>
        <footer>
          <small>Текущий выбор заменится. Запуск отдельным шагом.</small>
          <button
            disabled={disabled || !ready.length || ready.length > 100}
            onClick={() => {
              change(ready.map((p) => p.id));
              modal.current?.close();
            }}
          >
            Выбрать · {ready.length}
          </button>
        </footer>
      </dialog>
    </>
  );
}
