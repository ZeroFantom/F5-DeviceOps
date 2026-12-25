import { type PageProps } from '../../shared/hooks/useResource';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { useEffect, useRef, useState } from 'react';
import { Network, Router, Gauge, X } from 'lucide-react';
import { ApiError, messageOf, readAdmin, writeAdmin } from '../../shared/api/api';
import { DataTable } from '../../shared/ui/DataTable';
import { number } from '../../shared/stations/TelemetryUi';
import { SelectField } from '../../shared/ui/WorkspaceUi';
import { type Traffic, type Adapter, current, speed, trafficPath } from './TrafficModel';

interface Limit {
  available: boolean;
  state: string;
  mbps: number | null;
  target: string | null;
  detail: string;
}
type Action = 'limit' | 'router' | 'link' | 'disable' | 'enable' | 'restart';
type Target = { pc: Traffic; adapter?: Adapter };
type Outcome = {
  id: string;
  name: string;
  text: string;
  phase: 'sending' | 'pending' | 'done' | 'error';
  command?: string;
  deadline?: number;
};
const network = (pc: Traffic) => pc.latest?.sample.stationNetwork;
const linkRate = (mbps: number) => (mbps === 0 ? 'Автосогласование' : speed(mbps));
const adapterState = (a: Adapter) => (!a.enabled ? 'Отключён' : a.connected ? 'Подключён' : 'Без связи');
const controls = [
  ['adapters', 'Адаптеры', Network],
  ['limit', 'Лимит на ПК', Gauge],
  ['router', 'Маршрутизатор', Router],
] as const;
type Mode = (typeof controls)[number][0];

// Bound parallel reads/writes. RouterOS changes are serialized by the server.
async function processQueue<T>(
  queue: T[],
  count: number,
  signal: AbortSignal,
  run: (item: T) => Promise<void>,
) {
  let index = 0;
  await Promise.all(
    Array.from({ length: Math.min(count, queue.length) }, async () => {
      while (index < queue.length && !signal.aborted) await run(queue[index++]);
    }),
  );
}

function lastConnection(pc: Traffic, a: Adapter) {
  return a.connected && !network(pc)?.adapters.some((x) => x.id !== a.id && x.connected);
}

function allowed({ pc, adapter: a }: Target, action: Action, mbps: number, multiple: boolean) {
  if (!current(pc, Date.now())) return false;
  if (action === 'router') return true;
  const state = network(pc);
  if (action === 'limit') return state?.uploadLimitMbps != null;
  const live = state?.adapters.find((x) => x.id === a?.id);
  if (!live || !a || live.name !== a.name || live.enabled !== a.enabled || live.connected !== a.connected)
    return false;
  if (action === 'link')
    return live.enabled && live.linkMbps === a.linkMbps && live.linkOptions?.includes(mbps);
  if (action === 'disable' && multiple && lastConnection(pc, live)) return false;
  return action === 'enable' ? !live.enabled : live.enabled;
}

export function useTrafficActions(
  { session, onExpire }: PageProps,
  rows: Traffic[],
  now: number,
  refresh: () => void,
) {
  const [results, setResults] = useState<Outcome[]>([]),
    [revision, setRevision] = useState(0);
  const sending = useRef<AbortController | null>(null);
  const latest = useRef(rows);
  useEffect(() => {
    latest.current = rows;
  }, [rows]);
  useEffect(
    () => () => {
      sending.current?.abort();
    },
    [],
  );
  const busy = results.some((x) => x.phase === 'sending' || x.phase === 'pending');
  useEffect(() => {
    if (!busy) return;
    setResults((previous) => {
      let changed = false;
      const next = previous.map((r): Outcome => {
        if (r.phase !== 'pending') return r;
        const pc = rows.find((x) => x.id === r.id),
          reply = pc && network(pc)?.result;
        if (reply && reply.id === r.command) {
          changed = true;
          return { ...r, phase: reply.success ? 'done' : 'error', text: reply.message };
        }
        if (now < (r.deadline ?? 0)) return r;
        changed = true;
        return { ...r, phase: 'error', text: 'Служба не подтвердила действие. Проверьте состояние ПК.' };
      });
      return changed ? next : previous;
    });
  }, [rows, now, busy]);
  async function send(targets: Target[], action: Action, title: string, mbps = 0) {
    if (
      busy ||
      sending.current ||
      !targets.length ||
      new Set(targets.map((x) => x.pc.id)).size !== targets.length ||
      !Number.isInteger(mbps) ||
      mbps < 0 ||
      mbps > 10000 ||
      !targets.every((x) => allowed(x, action, mbps, targets.length > 1))
    )
      return;
    const affected = targets
      .map(({ pc, adapter }) => pc.name + (adapter ? ' · ' + adapter.name : ''))
      .join('\n');
    const caution = ['disable', 'restart', 'link'].includes(action)
      ? '\n\nСвязь с ПК может прерваться. Проверьте канал управления. При потере связи служба попытается восстановить адаптер.'
      : '';
    if (!(await askConfirm(title + '?\n\nСтанций · ' + targets.length + '\n' + affected + caution))) return;
    const controller = new AbortController();
    sending.current = controller;
    setResults(targets.map(({ pc }) => ({ id: pc.id, name: pc.name, text: 'Отправка…', phase: 'sending' })));
    try {
      await processQueue(targets, action === 'router' ? 1 : 3, controller.signal, async ({ pc, adapter }) => {
        const report = (update: Partial<Outcome>) =>
          setResults((previous) => previous.map((x) => (x.id === pc.id ? { ...x, ...update } : x)));
        const active = latest.current.find((x) => x.id === pc.id);
        if (
          !active ||
          active.name !== pc.name ||
          !allowed({ pc: active, adapter }, action, mbps, targets.length > 1) ||
          (action === 'router' && active.latest?.observedIp !== pc.latest?.observedIp)
        ) {
          report({ phase: 'error', text: 'Состояние изменилось. Команда не отправлена.' });
          return;
        }
        try {
          if (action === 'router') {
            const limit = await writeAdmin<Limit>(
              trafficPath(pc.id) + '/limit',
              session,
              { mbps, confirm: true },
              controller.signal,
            );
            if (
              !limit ||
              (mbps ? limit.state !== 'configured' || limit.mbps !== mbps : limit.state !== 'none')
            )
              throw Error('Маршрутизатор не подтвердил изменение.');
            report({ phase: 'done', text: mbps ? 'Лимит · ' + speed(mbps) : 'Лимит снят' });
          } else {
            const payload = { action, adapterId: adapter?.id ?? null, mbps, confirm: true };
            const response = await writeAdmin<{ id: string; expires: string }>(
              trafficPath(pc.id) + '/control',
              session,
              payload,
              controller.signal,
            );
            if (!response?.id || !Number.isFinite(Date.parse(response.expires)))
              throw Error('Нет подтверждения от сервера.');
            report({
              phase: 'pending',
              text: 'Ожидаем службу…',
              command: response.id,
              deadline: Date.parse(response.expires) + 90000,
            });
          }
        } catch (error) {
          if (error instanceof ApiError && error.status === 401) {
            controller.abort();
            onExpire();
          }
          if (!controller.signal.aborted) report({ phase: 'error', text: messageOf(error) });
        }
      });
    } finally {
      sending.current = null;
      if (!controller.signal.aborted) {
        refresh();
        if (action === 'router') setRevision((r) => r + 1);
      }
    }
  }
  const feedback = results.length > 0 && (
    <section className="traffic-feedback panel" aria-label="Результаты действий">
      <header>
        <strong role="status">
          {busy ? 'Выполняется' : 'Завершено'} · {results.filter((r) => r.phase === 'done').length} из{' '}
          {results.length} успешно
        </strong>
        {!busy && (
          <button className="secondary" aria-label="Закрыть результаты" onClick={() => setResults([])}>
            <X size={15} />
          </button>
        )}
      </header>
      <ul>
        {results.map((r) => (
          <li key={r.id} data-phase={r.phase}>
            <b>{r.name}</b> {r.text}
          </li>
        ))}
      </ul>
    </section>
  );
  return { send, busy, feedback, revision };
}

type ControlProps = { pcs: Traffic[]; busy: boolean; send: ReturnType<typeof useTrafficActions>['send'] };
function adapterControls(chosen: Target[], busy: boolean, send: ControlProps['send']) {
  const levels =
    chosen[0].adapter?.linkOptions?.filter((n) =>
      chosen.every((x) => x.adapter?.enabled && x.adapter.linkOptions?.includes(n)),
    ) || [];
  const allEnabled = chosen.every((x) => x.adapter?.enabled),
    allDisabled = chosen.every((x) => x.adapter && !x.adapter.enabled);
  const unsafe = chosen.filter((x) => x.adapter && lastConnection(x.pc, x.adapter));
  const multiBlocked = chosen.length > 1 && unsafe.length > 0;
  return {
    actions: allDisabled ? (
      <button disabled={busy} onClick={() => void send(chosen, 'enable', 'Включить адаптер')}>
        Включить
      </button>
    ) : (
      <>
        <button
          className="secondary"
          disabled={busy || !allEnabled}
          onClick={() => void send(chosen, 'restart', 'Перезапустить адаптер')}
        >
          Перезапустить
        </button>
        <button
          className="secondary traffic-disconnect"
          disabled={busy || !allEnabled || multiBlocked}
          onClick={() => void send(chosen, 'disable', 'Отключить адаптер')}
        >
          Отключить
        </button>
      </>
    ),
    warning: unsafe.length > 0 && (
      <small className="traffic-warning">
        Единственное активное подключение
        {multiBlocked
          ? ' · ' + unsafe.map((x) => x.pc.name).join(', ') + '. Групповое отключение заблокировано.'
          : '. Есть риск потерять доступ к ПК.'}
      </small>
    ),
    mixed: !allEnabled && !allDisabled,
    rates:
      levels.length > 0 &&
      levels.map((v) => {
        const selected = chosen.every((x) => x.adapter?.linkMbps === v);
        return (
          <button
            key={v}
            disabled={busy || selected}
            aria-pressed={selected}
            className={selected ? '' : 'secondary'}
            onClick={() =>
              void send(
                chosen,
                'link',
                'Изменить режим порта на ' + linkRate(v) + ' для всей локальной сети этого ПК',
                v,
              )
            }
          >
            {linkRate(v)}
          </button>
        );
      }),
  };
}

function Adapters({ pcs, busy, send }: ControlProps) {
  const unavailable = pcs.filter((pc) => !network(pc)?.adapters?.length);
  if (unavailable.length)
    return (
      <small>
        Нет данных об адаптерах · {unavailable.map((x) => x.name).join(', ')}. Обновите службу на ПК или
        дождитесь свежего отчёта.
      </small>
    );
  if (pcs.length > 1) return <GroupAdapters pcs={pcs} busy={busy} send={send} />;
  const pc = pcs[0];
  return (
    <div className="traffic-devices">
      {network(pc)?.adapters.map((adapter) => {
        const { actions, warning, rates } = adapterControls([{ pc, adapter }], busy, send);
        return (
          <article className="traffic-device" key={adapter.id} aria-label={adapter.name}>
            <div>
              <strong>{adapter.name}</strong>{' '}
              <span data-connected={adapter.connected}>{adapterState(adapter)}</span>
              <small>{adapter.description}</small>
              {warning}
            </div>
            {rates && (
              <div className="traffic-inline" role="group" aria-label="Режим Ethernet">
                {rates}
              </div>
            )}
            <div className="traffic-inline">{actions}</div>
          </article>
        );
      })}
    </div>
  );
}

function GroupAdapters({ pcs, busy, send }: ControlProps) {
  const [mapping, setMapping] = useState<Record<string, string>>({});
  const adapters = (pc: Traffic) => network(pc)?.adapters || [];
  const match = (pc: Traffic, signature: string) =>
    adapters(pc).find((a) => JSON.stringify([a.id, a.name]) === signature);
  const common = (name: string) => pcs.map((pc) => adapters(pc).filter((a) => a.name === name));
  const choices = adapters(pcs[0])
    .filter((a) => common(a.name).every((hits) => hits.length === 1))
    .map((a) => a.name);
  const chosen = pcs.map((pc) => ({ pc, adapter: match(pc, mapping[pc.id]) }));
  const allChosen = chosen.every((x) => x.adapter);
  const sharedName =
    allChosen && chosen.every((x) => x.adapter?.name === chosen[0].adapter?.name)
      ? chosen[0].adapter!.name
      : '';
  const change = (name: string) =>
    setMapping(
      Object.fromEntries(
        pcs.map((pc) => [pc.id, JSON.stringify([adapters(pc).find((a) => a.name === name)?.id, name])]),
      ),
    );
  const { actions, warning, rates, mixed } = adapterControls(chosen, busy, send);
  return (
    <div className="traffic-options">
      <div className="traffic-inline">
        {choices.length > 0 && (
          <SelectField
            label="Общий адаптер"
            value={sharedName}
            disabled={busy}
            options={[
              { value: '', label: 'Выберите адаптер', disabled: true },
              ...choices.map((name) => ({ value: name, label: name })),
            ]}
            onChange={change}
          />
        )}
        {actions}
      </div>
      <details open={!sharedName} className="traffic-map">
        <summary>
          Адаптеры по станциям · выбрано {chosen.filter((x) => x.adapter).length} из {pcs.length}
        </summary>
        <DataTable listOnly columns={['Станция', 'Адаптер', 'Состояние']}>
          {chosen.map(({ pc, adapter }) => (
            <tr key={pc.id}>
              <td>{pc.name}</td>
              <td>
                <select
                  disabled={busy}
                  aria-label={'Адаптер ' + pc.name}
                  value={adapter?.id || ''}
                  onChange={(e) => {
                    const a = adapters(pc).find((x) => x.id === e.target.value);
                    setMapping({ ...mapping, [pc.id]: a ? JSON.stringify([a.id, a.name]) : '' });
                  }}
                >
                  <option value="">Выберите адаптер</option>
                  {adapters(pc).map((a) => (
                    <option key={a.id} value={a.id}>
                      {a.name} · {a.description}
                    </option>
                  ))}
                </select>
              </td>
              <td>{adapter ? adapterState(adapter) : '—'}</td>
            </tr>
          ))}
        </DataTable>
      </details>
      {allChosen && mixed && <small>Выберите адаптеры с одинаковым состоянием питания.</small>}
      {warning}
      {rates && (
        <div className="traffic-inline traffic-port">
          <strong>Режим Ethernet</strong>
          {rates}
          <small>Ограничивает приём и отдачу, включая локальную сеть.</small>
        </div>
      )}
    </div>
  );
}

function Limits({
  pcs,
  busy,
  send,
  router,
  session,
  onExpire,
  revision,
}: ControlProps & PageProps & { router: boolean; revision: number }) {
  const [rate, setRate] = useState(100),
    [limits, setLimits] = useState<Record<string, Limit>>({});
  // The parent remounts this form whenever the exact list of targets changes.
  const ids = JSON.stringify(pcs.map((x) => x.id));
  useEffect(() => {
    if (!router) return;
    const controller = new AbortController(),
      signal = controller.signal;
    let timer: number;
    async function check() {
      if (!document.hidden)
        await processQueue<string>(JSON.parse(ids), 2, signal, async (id) => {
          let limit: Limit;
          try {
            limit = await readAdmin<Limit>(trafficPath(id) + '/limit', session, signal);
          } catch (e) {
            if (e instanceof ApiError && e.status === 401) {
              controller.abort();
              onExpire();
            }
            limit = { available: false, detail: messageOf(e), state: 'error', mbps: null, target: null };
          }
          if (!signal.aborted) setLimits((old) => ({ ...old, [id]: limit }));
        });
      if (!signal.aborted) timer = window.setTimeout(check, 45000);
    }
    void check();
    return () => {
      controller.abort();
      window.clearTimeout(timer);
    };
  }, [router, onExpire, session, ids, revision]);
  const records = pcs.map((pc) => {
    const l = limits[pc.id],
      mbps = router ? l?.mbps : network(pc)?.uploadLimitMbps;
    const valid = router
      ? l?.available && ['none', 'configured', 'disabled'].includes(l.state)
      : mbps != null;
    const text = router
      ? !l
        ? 'Проверка…'
        : !valid
          ? l.detail
          : l.state === 'none'
            ? 'Без лимита'
            : l.state === 'disabled'
              ? 'Отключён'
              : speed(mbps)
      : !valid
        ? 'QoS недоступна'
        : mbps
          ? 'Правило QoS: ' + speed(mbps)
          : 'Без правила QoS';
    return { pc, valid, text, canRemove: router ? l?.state !== 'none' : !!mbps };
  });
  const available = records.every((x) => x.valid);
  const same = records.every((x) => x.text === records[0].text);
  const apply = (remove: boolean) =>
    void send(
      records,
      router ? 'router' : 'limit',
      (remove ? 'Снять лимит' : 'Установить ' + speed(rate)) +
        (router ? ' в каждом направлении на маршрутизаторе' : ' на каждый исходящий поток Windows'),
      remove ? 0 : rate,
    );
  return (
    <div className="traffic-options">
      <form
        className="traffic-inline"
        onSubmit={(e) => {
          e.preventDefault();
          if (available && !busy && Number.isInteger(rate) && rate > 0 && rate <= 10000) apply(false);
        }}
      >
        <label>
          {router ? 'Приём и отдача, Мбит/с' : 'Отдача, Мбит/с'}
          <input
            type="number"
            min={1}
            max={10000}
            step={1}
            required
            value={Number.isFinite(rate) ? rate : ''}
            onChange={(e) => setRate(e.target.valueAsNumber)}
            disabled={!available || busy}
          />
        </label>
        <button disabled={!available || busy || !Number.isInteger(rate) || rate < 1 || rate > 10000}>
          {router ? 'Применить на маршрутизаторе' : 'Применить на ПК'}
        </button>
        <button
          type="button"
          className="secondary"
          disabled={!available || busy || !records.some((x) => x.canRemove)}
          onClick={() => apply(true)}
        >
          Снять
        </button>
        {same && <span className="traffic-cap">{records[0].text}</span>}
      </form>
      {!same && (
        <div className="traffic-cap-list">
          {records.map((r) => (
            <span key={r.pc.id} data-invalid={!r.valid}>
              <b>{r.pc.name}</b> · {r.text}
            </span>
          ))}
        </div>
      )}
      {(!router || available) && (
        <small>
          {router
            ? 'RouterOS · требуется статическая DHCP-привязка. Фактическая скорость зависит от маршрута.'
            : 'Windows QoS · отдельные исходящие потоки, не общий лимит ПК. Для обоих направлений используйте маршрутизатор или поддерживаемый режим Ethernet.'}
        </small>
      )}
    </div>
  );
}

export function TrafficActions({
  pcs,
  busy,
  send,
  revision,
  session,
  onExpire,
}: ControlProps & PageProps & { revision: number }) {
  const [mode, setMode] = useState<Mode>('adapters');
  return (
    <section className="panel traffic-actions">
      <header>
        <strong>{pcs.length === 1 ? pcs[0].name : 'Выбрано ПК · ' + number(pcs.length)}</strong>
        <div role="group" aria-label="Действия с сетью" className="traffic-choices">
          {controls.map(([key, label, Icon]) => (
            <button
              type="button"
              key={key}
              className="secondary"
              aria-pressed={mode === key}
              onClick={() => setMode(key)}
            >
              <Icon aria-hidden size={16} />
              {label}
            </button>
          ))}
        </div>
      </header>
      {mode === 'adapters' ? (
        <Adapters pcs={pcs} busy={busy} send={send} />
      ) : (
        <Limits
          key={mode}
          pcs={pcs}
          busy={busy}
          send={send}
          router={mode === 'router'}
          session={session}
          onExpire={onExpire}
          revision={revision}
        />
      )}
    </section>
  );
}
