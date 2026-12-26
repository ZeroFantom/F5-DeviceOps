import { Pagination } from './Pagination';
import { Children, cloneElement, isValidElement, useEffect, useLayoutEffect, useRef, useState, type ReactNode } from 'react';
import './record-layout.css';
import { LayoutGrid, List } from 'lucide-react';
import { StationModel } from '../stations/StationModel';

export function useListView(key: string) {
  const [cards, setCards] = useState(() => {
    try {
      return localStorage.getItem(key) === 'cards';
    } catch {
      return false;
    }
  });
  function change(next: boolean) {
    setCards(next);
    try {
      localStorage.setItem(key, next ? 'cards' : 'list');
    } catch {
      /* Storage is optional. */
    }
  }
  return [cards, change] as const;
}

export function ViewSwitch({
  cards,
  change,
  label,
}: {
  cards: boolean;
  change: (cards: boolean) => void;
  label: string;
}) {
  return (
    <div className="view-switch" role="group" aria-label={label}>
      <button type="button" className="secondary" aria-pressed={!cards} onClick={() => change(false)}>
        <List size={16} />
        Список
      </button>
      <button type="button" className="secondary" aria-pressed={cards} onClick={() => change(true)}>
        <LayoutGrid size={15} />
        Карточки
      </button>
    </div>
  );
}

// Both layouts retain the same cells, event handlers, row keys and selection state.
export function DataTable({
  columns,
  children,
  listOnly = false,
  paged = false,
  initialSize = 12,
  listColumns = columns.length,
  summary,
  pageKey,
  loading = false,
  emptyLabel,
}: {
  columns: string[];
  children: ReactNode;
  listOnly?: boolean;
  paged?: boolean;
  initialSize?: number;
  listColumns?: number;
  summary?: ReactNode;
  pageKey?: string | number;
  loading?: boolean;
  emptyLabel?: string;
}) {
  const [preference, change] = useListView('f5.table.' + columns.join('|'));
  const cards = !listOnly && preference;
  const [page, setPage] = useState(0),
    [size, setSize] = useState(initialSize);
  const items = Children.toArray(children),
    count = items.length;
  const [paginationSeen, setPaginationSeen] = useState(false);
  const paginationNeeded = count > Math.min(initialSize, 12);
  useEffect(() => { if (paginationNeeded) setPaginationSeen(true); }, [paginationNeeded]);
  const showPagination = !paged && (paginationNeeded || paginationSeen);
  const windowed = paged || showPagination;
  const viewport = useRef<HTMLDivElement>(null);
  const index = Math.min(page, Math.max(0, Math.ceil(count / size) - 1));
  // Reset the viewport on an intentional page/view change, not on live data updates.
  useLayoutEffect(() => { if (viewport.current) viewport.current.scrollTop = 0; }, [index, size, cards, pageKey]);
  const visible = paged ? items : items.slice(index * size, (index + 1) * size);
  const shown = cards ? columns : columns.slice(0, listColumns);
  const rows =
    !cards && listColumns < columns.length
      ? Children.map(visible, (row) => {
          if (!isValidElement<{ children: ReactNode }>(row)) return row;
          return cloneElement(row, {}, Children.toArray(row.props.children).slice(0, listColumns));
        })
      : visible;
  const station = ['ПК', 'Станция', 'ПК / снимок'].includes(columns[0]);
  return (
    <div className="records" data-windowed={windowed}>
      {(count > 0 || windowed) && (!listOnly || summary != null) && (
        <div className="records-head">
          <span>{summary ?? 'Записей · ' + count}</span>
          {!listOnly && (
            <ViewSwitch
              cards={cards}
              change={change}
              label={'Вид таблицы · ' + columns.slice(0, 2).join(' / ')}
            />
          )}
        </div>
      )}
      <div ref={viewport} className={'table-scroll record-table' + (cards ? ' record-grid' : '')} aria-busy={loading}>
        <table>
          <thead>
            <tr>
              {shown.map((label, i) => (
                <th key={i} scope="col">
                  {label}
                </th>
              ))}
            </tr>
          </thead>
          <tbody>
            {!visible.length && (loading || emptyLabel) && (
              <tr className="record-empty"><td colSpan={shown.length}><span role="status">{loading ? 'Загрузка…' : emptyLabel}</span></td></tr>
            )}
            {!cards
              ? rows
              : Children.map(visible, (row) => {
                  if (!isValidElement<{ children: ReactNode }>(row)) return row;
                  // Optional JSX cells (false/null) occupy indices in Children.map but
                  // produce no table cell. Use the same compact order as the list view.
                  return cloneElement(
                    row,
                    {},
                    Children.toArray(row.props.children).map((cell, i) => {
                      if (!isValidElement<{ children: ReactNode }>(cell)) return cell;
                      return cloneElement(
                        cell,
                        {},
                        <>
                          {i === 0 && station ? (
                            <StationModel />
                          ) : (
                            <span className="record-label" aria-hidden="true">
                              {columns[i]}
                            </span>
                          )}
                          <div className="record-value">{cell.props.children}</div>
                        </>,
                      );
                    }),
                  );
                })}
          </tbody>
        </table>
      </div>
      {showPagination && (
        <Pagination
          total={count}
          page={index}
          size={size}
          onPage={setPage}
          onSize={(n) => {
            setPage(0);
            setSize(n);
          }}
          label={'Страницы · ' + columns[0]}
        />
      )}
    </div>
  );
}
