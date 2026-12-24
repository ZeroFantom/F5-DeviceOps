import { useMutation } from '../../../shared/hooks/useMutation';
import { useResource, type PageProps } from '../../../shared/hooks/useResource';
import { askConfirm } from '../../../shared/ui/ActionDialog';
import { useRef, useState, type ReactNode } from 'react';
import { CloudDownload, PenLine, Pencil, Plus, RefreshCw, Search, Trash2 } from 'lucide-react';
import { Feedback, Pagination } from '../../../shared/ui/AdminUi';
import { choices, FeatureSwitch, SelectField } from '../../../shared/ui/WorkspaceUi';
import { date } from '../../../shared/stations/TelemetryUi';
import { writeAdmin } from '../../../shared/api/api';
import './download-rules.css';

type Entry = { game: string; name: string };
type Feed = { game: string; names: string[]; updated: string | null; failed: boolean };
type Policy = { revision: number; useGitHub: boolean; manual: Entry[]; feeds: Feed[] };
const games = choices([
  ['cs2', 'CS2'],
  ['dota2', 'Dota 2'],
]);
const title = (game: string) => (game === 'cs2' ? 'CS2' : 'Dota 2');
const url = '/download-rules';

function RulePages<T>({
  rows,
  size,
  label,
  render,
}: {
  rows: T[];
  size: number;
  label: string;
  render: (items: T[]) => ReactNode;
}) {
  const [page, setPage] = useState(0);
  const index = Math.min(page, Math.max(0, Math.ceil(rows.length / size) - 1));
  return (
    <>
      {render(rows.slice(index * size, (index + 1) * size))}
      {rows.length > size && (
        <Pagination
          label={'Страницы · ' + label}
          total={rows.length}
          page={index}
          size={size}
          onPage={setPage}
        />
      )}
    </>
  );
}

function Source({ feed, enabled, query }: { feed: Feed; enabled: boolean; query: string }) {
  const { game, names, updated, failed } = feed;
  const filtered = names.filter((name) => name.toLowerCase().includes(query));
  const repository = game === 'cs2' ? 'MYTHIC-CHECKER' : 'ScumCheckerV2';
  return (
    <details className="download-source" open={query && filtered.length ? true : undefined}>
      <summary>
        <span className="download-game">{title(game)}</span>
        <strong>{repository}</strong>
        <span className="download-sync">
          {enabled && failed && (
            <span role="status">
              {updated ? 'Ошибка обновления. Сохранена предыдущая версия.' : 'Не удалось получить список.'}
            </span>
          )}
          {updated ? (
            <time dateTime={updated}>{date(updated)}</time>
          ) : !failed && enabled ? (
            'Ожидаем загрузку'
          ) : null}
        </span>
        <span className="download-total">
          {query ? filtered.length + ' из ' : ''}
          {names.length}
        </span>
      </summary>
      {filtered.length ? (
        <RulePages
          key={query}
          rows={filtered}
          size={12}
          label={repository}
          render={(items) => (
            <ul className="download-tags">
              {items.map((name) => (
                <li key={name}>{name}</li>
              ))}
            </ul>
          )}
        />
      ) : (
        <p className="download-empty">{names.length ? 'Совпадений нет.' : 'Сохранённого списка пока нет.'}</p>
      )}
    </details>
  );
}

export function DownloadRulesPanel(props: PageProps) {
  const rules = useResource<Policy>(url, props, 60000),
    m = useMutation(props);
  const [game, setGame] = useState('cs2'),
    [text, setText] = useState(''),
    [search, setSearch] = useState('');
  const [edit, setEdit] = useState<{ index: number; revision: number } | null>(null);
  const [refreshing, setRefreshing] = useState(false),
    input = useRef<HTMLInputElement>(null);
  const policy = rules.data;
  if (!policy) return <p role="status">{rules.error || 'Получаем списки…'}</p>;
  const { revision, manual, feeds, useGitHub } = policy;
  const locked = m.busy || rules.loading || !!rules.error;
  const query = search.trim().toLowerCase();
  const rows = manual
    .map((entry, index) => ({ entry, index }))
    .filter((x) => x.entry.name.toLowerCase().includes(query));
  function reset() {
    setText('');
    setEdit(null);
  }
  function save(names: Entry[], enabled: boolean, notice: string, clear = false) {
    void m.run(async () => {
      await writeAdmin<Policy>(url, props.session, {
        manual: names,
        useGitHub: enabled,
        revision: edit?.revision ?? revision,
      });
      if (clear) reset();
      m.setNotice(notice);
      rules.refresh();
    });
  }
  function refresh() {
    void m.run(async () => {
      setRefreshing(true);
      try {
        const result = await writeAdmin<Policy>(url + '/refresh', props.session);
        m.setNotice(
          result.feeds.some((f) => f.failed) ? 'Не все источники доступны.' : 'Списки GitHub обновлены.',
        );
        rules.refresh();
      } finally {
        setRefreshing(false);
      }
    });
  }
  return (
    <div className="download-policy">
      <div className="download-rule-bar">
        <h3>
          <PenLine size={17} aria-hidden="true" />
          Свои названия <span className="download-total">{manual.length} / 200</span>
        </h3>
        <label className="download-search">
          <Search size={16} aria-hidden="true" />
          <input
            type="search"
            aria-label="Поиск по названиям читов"
            placeholder="Поиск по всем спискам"
            value={search}
            onChange={(e) => setSearch(e.target.value)}
          />
        </label>
      </div>
      <form
        className="download-edit"
        onSubmit={(e) => {
          e.preventDefault();
          if (locked || !text.trim() || (!edit && manual.length >= 200)) return;
          const item = { name: text.trim(), game };
          save(
            edit ? manual.map((n, i) => (i === edit.index ? item : n)) : [...manual, item],
            useGitHub,
            edit ? 'Название изменено.' : 'Название добавлено.',
            true,
          );
        }}
      >
        <SelectField
          label="Игра для проверки"
          value={game}
          options={games}
          onChange={setGame}
          disabled={locked}
        />
        <label>
          <span className="ui-field-label">Название чита</span>
          <input
            ref={input}
            placeholder="Например, ClubTest.exe"
            value={text}
            onChange={(e) => setText(e.target.value)}
            maxLength={72}
            required
            disabled={locked}
          />
        </label>
        <div>
          <button type="submit" disabled={locked || !text.trim() || (!edit && manual.length >= 200)}>
            {edit ? (
              'Сохранить'
            ) : (
              <>
                <Plus size={16} aria-hidden="true" />
                Добавить
              </>
            )}
          </button>
          {edit && (
            <button type="button" className="secondary" disabled={m.busy} onClick={reset}>
              Отмена
            </button>
          )}
        </div>
      </form>
      <small>4–64 символа. При совпадении имени отправим уведомление. Загрузка продолжится.</small>
      <Feedback error={rules.error || m.error} notice={m.notice} />
      {rows.length ? (
        <RulePages
          key={query}
          rows={rows}
          size={5}
          label="Свои названия"
          render={(items) => (
            <ul className="download-names">
              {items.map(({ entry, index }) => (
                <li key={index}>
                  <span className="download-game">{title(entry.game)}</span>
                  <strong>{entry.name}</strong>
                  <button
                    type="button"
                    className="secondary"
                    aria-label={'Изменить ' + entry.name}
                    title="Изменить"
                    disabled={locked || !!edit}
                    onClick={() => {
                      setGame(entry.game);
                      setText(entry.name);
                      setEdit({ index, revision });
                      input.current?.focus();
                    }}
                  >
                    <Pencil size={15} aria-hidden="true" />
                  </button>
                  <button
                    type="button"
                    className="secondary"
                    aria-label={'Удалить ' + entry.name}
                    title="Удалить"
                    disabled={locked || !!edit}
                    onClick={async () => {
                      if (await askConfirm('Удалить «' + entry.name + '» из своих названий?'))
                        save(
                          manual.filter((_, i) => i !== index),
                          useGitHub,
                          'Название удалено.',
                        );
                    }}
                  >
                    <Trash2 size={15} aria-hidden="true" />
                  </button>
                </li>
              ))}
            </ul>
          )}
        />
      ) : (
        query && <p className="download-empty">Среди своих названий совпадений нет.</p>
      )}
      <div className="download-rule-bar download-feeds">
        <div>
          <h3>
            <CloudDownload size={17} aria-hidden="true" />
            Списки GitHub
            <FeatureSwitch
              label="Использовать списки GitHub"
              checked={useGitHub}
              disabled={locked || !!edit}
              onChange={(enabled) => save(manual, enabled, enabled ? 'GitHub включён.' : 'GitHub отключён.')}
            />
          </h3>
          <small>
            {useGitHub
              ? 'Обновление раз в сутки. При сбое повтор через 30 минут.'
              : 'GitHub отключён. Встроенные правила и свои названия действуют.'}
          </small>
        </div>
        <button type="button" className="secondary" disabled={locked || !useGitHub} onClick={refresh}>
          <RefreshCw size={15} aria-hidden="true" />
          {refreshing ? 'Обновляем…' : 'Обновить из GitHub'}
        </button>
      </div>
      <div>
        {feeds.map((feed) => (
          <Source key={feed.game + query} feed={feed} enabled={useGitHub} query={query} />
        ))}
      </div>
    </div>
  );
}
