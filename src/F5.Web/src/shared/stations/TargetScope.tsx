import { useRef, useState } from 'react';
import { CheckCheck, Layers, MoveHorizontal, X } from 'lucide-react';
import { matchNumbers } from './ranges';
import { limits } from '../../config/runtime';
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
                  <small>По номерам с учётом фильтров. Для разных зон можно указать PC01–PC20.</small>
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
            {ready.length > limits.stationBatch && (
              <p role="alert">За один раз можно выбрать до {limits.stationBatch} ПК. Сократите диапазон.</p>
            )}
          </div>
        </div>
        <footer>
          <small>Текущий выбор заменится. Запуск отдельным шагом.</small>
          <button
            disabled={disabled || !ready.length || ready.length > limits.stationBatch}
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
