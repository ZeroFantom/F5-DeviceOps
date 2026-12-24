import { commandId } from '../../../config/commands.ts';
import { useEffect, useRef, useState } from 'react';
import { date } from '../../../shared/stations/TelemetryUi';

export interface ScanSource {
  serviceLastSeen: string | null;
  jobs: {
    id: string;
    kind: string;
    state: string;
    result?: string | null;
    created?: string;
    updated?: string | null;
  }[];
}
interface Receipt {
  at: string;
  scanJobId?: string | null;
}

// A scheduled inventory or an RGB heartbeat can arrive before the requested scan.
export function useSoftwareScan(pc: ScanSource, sample: Receipt | null | undefined, refresh: () => void) {
  const [id, request] = useState(''),
    [expired, setExpired] = useState('');
  const latest = useRef(refresh);
  useEffect(() => {
    latest.current = refresh;
  }, [refresh]);
  const active = pc.jobs.some(
    (j) => j.kind === commandId.UpdateSoftwareScan && ['queued', 'delivered'].includes(j.state),
  );
  const state = pc.jobs.find((j) => j.id === id)?.state;
  const failed = state && ['failed', 'declined', 'cancelled', 'expired'].includes(state);
  const confirmed = !!id && sample?.scanJobId === id;
  const pending = !!id && !confirmed && !failed && expired !== id;
  useEffect(() => {
    if (!pending) return;
    latest.current();
    const poll = window.setInterval(() => latest.current(), 3000);
    const limit = window.setTimeout(() => setExpired(id), 60000);
    return () => {
      window.clearInterval(poll);
      window.clearTimeout(limit);
    };
  }, [pending, id]);
  const notice = confirmed
    ? 'Опись ПО обновлена · ' + date(sample.at)
    : pending || active
      ? 'Ожидаем отчёт службы…'
      : '';
  const error = failed
    ? 'Проверка ПО не завершена. Подробности в истории команд.'
    : !confirmed && id && expired === id
      ? 'Служба ещё не подтвердила опись. Проверьте связь и историю команд.'
      : '';
  return { request, busy: pending || active, notice, error };
}
