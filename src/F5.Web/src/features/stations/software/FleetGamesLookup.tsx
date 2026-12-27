import { useState } from 'react';
import { useResource, type PageProps } from '../../../shared/hooks/useResource';
import { DataTable } from '../../../shared/ui/DataTable';
import { Pagination } from '../../../shared/ui/AdminUi';
import { date } from '../../../shared/stations/TelemetryUi';
import { gameEvidenceLabel } from './GameInventoryLabels';

type Game = {
  name: string;
  launcher: string;
  drive?: string | null;
  productId?: string | null;
  buildVersion?: string | null;
  evidence?: string | null;
};
type Catalog = {
  total: number;
  matchingStations: number;
  freshStations: number;
  staleStations: number;
  missingStations: number;
  rows: { id: string; station: string; club: string; at: string; fresh: boolean; serviceOnline: boolean; game: Game }[];
};
export function FleetGamesLookup(props: PageProps & { openStation: (id: string) => void; active: boolean }) {
  const [query, setQuery] = useState('');
  const [page, setPage] = useState(0);
  const size = 25;
  const path = '/software/games?' + new URLSearchParams({ query: query.trim(), page: String(page), size: String(size) });
  const result = useResource<Catalog>(props.active && query.trim() ? path : null, props, 60000);
  const data = !props.active || !query.trim() || result.error ? null : result.data;
  return (
    <div className="monitor-stack fleet-game-lookup">
        <p>Поиск по названию, известным сокращениям и ID лаунчера. Это опись, не проверка лицензии или целостности.</p>
        <div className="toolbar">
          <input aria-label="Поиск игры по парку" placeholder="Например, CS2 или 730" value={query} maxLength={120}
            onChange={(e) => { setQuery(e.target.value); setPage(0); }} />
          <button type="button" className="secondary" disabled={!query.trim()} onClick={result.refresh}>Обновить список</button>
        </div>
        {!query.trim() && <p role="status">Введите название игры или ID для поиска по парку.</p>}
        {query.trim() && result.error && <p role="alert">{result.error}</p>}
        {query.trim() && result.loading && !data && !result.error && <p role="status">Загрузка описи...</p>}
        {data && <>
          <p role="status">Совпадения · {data.total} записей на {data.matchingStations} ПК. Свежих снимков · {data.freshStations}, устаревших · {data.staleStations}, без отчёта · {data.missingStations}.</p>
          <DataTable listOnly paged pageKey={[query, page].join('|')} emptyLabel="Нет совпадений в доступных снимках. Это не доказывает отсутствие игры."
            columns={['ПК', 'Игра', 'Источник', 'Признаки', 'Диск', 'Сборка', 'Снимок']}>
            {data.rows.map((row, i) => <tr key={row.id + ':' + i}>
              <td><button type="button" className="secondary" onClick={() => props.openStation(row.id)}>{row.station}</button>
                {row.club && <small>{row.club}</small>}</td>
              <td>{row.game.name}{row.game.productId && <small> · {row.game.productId}</small>}</td>
              <td>{row.game.launcher}</td><td>{gameEvidenceLabel(row.game.evidence)}</td>
              <td>{row.game.drive || '—'}</td><td>{row.game.buildVersion || '—'}</td>
              <td>{row.fresh ? 'Свежий' : 'Устаревший'} · {date(row.at)}{!row.serviceOnline && ' · служба не в сети'}</td>
            </tr>)}
          </DataTable>
          <Pagination total={data.total} page={page} size={size} onPage={setPage} label="Страницы поиска игр" />
        </>}
      </div>
  );
}
