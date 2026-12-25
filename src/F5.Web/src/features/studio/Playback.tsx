import { useEffect, useRef, useState } from 'react';
import { writeAdmin } from '../../shared/api/api';
import type { PageProps } from '../../shared/hooks/useResource';
import type { Station } from '../../shared/stations/types';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { perStation } from '../stations/commands/targets';
import { BatchProgress } from '../stations/commands/BatchProgress';
import { jobStates } from '../stations/commands/catalog';
import type { BatchResult } from '../stations/types';
import type { SavedRecording } from './RecordingPanel';

type Ticket = { id: string; path: string; leaseId: string };
type Report = { frame: { id: string; phase: string; error?: string }; completed?: number };
type Result = BatchResult & { name: string; completed?: number };
const reason: Record<string, string> = {
  expired: 'Истёк срок запуска.',
  unavailable: 'Проверьте выбранное окно и доступность элементов. Шаги не повторяются автоматически.',
  cancelled: 'Запуск отменён.',
  busy: 'Станция занята.',
};

/** Each replay has its own lease. A failed operation is never replayed automatically. */
export function usePlayback({ session, onExpire }: PageProps, refresh: () => void) {
  const [results, setResults] = useState<Result[]>([]);
  const [running, run] = useState(false);
  const owner = useRef<AbortController | null>(null);
  const leases = useRef(new Map<string, Ticket>());
  function stop() {
    owner.current?.abort();
    owner.current = null;
    run(false);
    const entries = [...leases.current.values()];
    leases.current.clear();
    for (const entry of entries)
      void writeAdmin(entry.path, session, { leaseId: entry.leaseId, command: 'stop' }).catch(() => {});
    setResults((old) =>
      old.map((r) =>
        r.status === 'queued' || r.status === 'delivered'
          ? { ...r, status: 'cancelled', detail: 'Остановка запрошена. Проверьте состояние на ПК.' }
          : r,
      ),
    );
  }
  useEffect(() => {
    window.addEventListener('pagehide', stop);
    return () => {
      window.removeEventListener('pagehide', stop);
      stop();
    };
  }, [session]);
  async function play(
    saved: SavedRecording,
    pcs: Station[],
    skipped: BatchResult[],
    omitted: string,
    stations: Station[],
  ) {
    if (owner.current || !pcs.length || saved.target.startsWith('update-')) return;
    if (
      pcs.length + skipped.length > 1 &&
      !(await askConfirm(
        'Воспроизвести «' +
          saved.name +
          '» на ' +
          pcs.map((p) => p.name).join(', ') +
          '?\nПодтвердите запуск отдельно на каждой станции.' +
          omitted,
      ))
    )
      return;
    const controller = new AbortController();
    owner.current = controller;
    run(true);
    const { signal } = controller;
    const results: Result[] = [
      ...pcs.map((pc) => ({ id: pc.id, name: pc.name, status: 'queued', jobId: null })),
      ...skipped.map((row) => ({ ...row, name: stations.find((s) => s.id === row.id)?.name || row.id })),
    ];
    setResults(results.slice());
    const tickets = pcs.map((pc) => ({
      id: pc.id,
      path: '/agents/' + encodeURIComponent(pc.id) + '/recording',
      leaseId: Array.from(crypto.getRandomValues(new Uint8Array(16)), (b) =>
        b.toString(16).padStart(2, '0'),
      ).join(''),
    }));
    function update(ticket: Ticket, status: string, detail: string, completed?: number) {
      if (signal.aborted) return;
      const row = results.findIndex((r) => r.id === ticket.id);
      results[row] = { ...results[row], status, detail, completed };
      if (status !== 'queued' && status !== 'delivered') leases.current.delete(ticket.id);
      setResults(results.slice());
    }
    const expire = () => {
      stop();
      onExpire();
    };
    async function request(ticket: Ticket, command: 'play' | 'read') {
      if (signal.aborted) return;
      if (command === 'play') leases.current.set(ticket.id, ticket);
      const response = await writeAdmin<Report>(
        ticket.path,
        session,
        {
          command,
          leaseId: ticket.leaseId,
          ...(command === 'play' ? { key: saved.key, revision: saved.revision } : {}),
        },
        AbortSignal.any([signal, AbortSignal.timeout(10000)]),
      );
      if (signal.aborted) return;
      const phase = response?.frame?.phase;
      switch (phase) {
        case 'requested':
        case 'waiting':
          update(ticket, 'queued', 'Подтвердите запуск на выбранной станции.');
          return;
        case 'playing': {
          const done = response.completed || 0;
          const step = saved.steps[done];
          const next =
            saved.target === 'free' && step?.application
              ? ' · ' +
                step.application +
                (step.windowIndex && step.windowIndex > 1 ? ' · окно ' + step.windowIndex : '')
              : '';
          update(ticket, 'delivered', 'Выполнено · ' + done + ' из ' + saved.steps.length + next, done);
          return;
        }
        case 'stopped':
          update(ticket, 'completed', 'Воспроизведение завершено');
          return;
        case 'failed':
          update(ticket, 'failed', reason[response.frame.error || ''] || 'Сеанс прерван.');
          return;
        default:
          throw Error('Не удалось подтвердить состояние записи.');
      }
    }
    function failed(ticket: Ticket, detail: string) {
      if (signal.aborted) return;
      if (leases.current.has(ticket.id))
        void writeAdmin(ticket.path, session, { command: 'stop', leaseId: ticket.leaseId }).catch(() => {});
      update(ticket, 'failed', detail);
    }
    await perStation(tickets, (ticket) => request(ticket, 'play'), failed, expire, signal);
    async function poll() {
      if (signal.aborted) return;
      if (!leases.current.size) {
        owner.current = null;
        run(false);
        refresh();
        return;
      }
      await perStation(
        [...leases.current.values()],
        (ticket) => request(ticket, 'read'),
        failed,
        expire,
        signal,
      );
      if (!signal.aborted) window.setTimeout(poll, 1500);
    }
    await poll();
  }
  return { running, play, results, stop, clear: () => setResults([]) };
}

/** Render refusals and progress alongside accepted replays. */
export function PlaybackResults({ rows }: { rows: Result[] }) {
  if (!rows.length) return null;
  return (
    <section className="panel batch-results">
      <BatchProgress states={rows.map((row) => row.status)} />
      <div className="batch-outcomes">
        {rows.map((row) => (
          <article className="batch-result" key={row.id} data-state={row.status}>
            <p>
              {row.name} · {jobStates[row.status] || row.status}
            </p>
            <small role="status">{row.detail}</small>
          </article>
        ))}
      </div>
    </section>
  );
}
