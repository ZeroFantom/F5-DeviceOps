import { commandId } from '../../../config/commands.ts';
import { submitBatch } from '../commands/batch';
import { useMutation } from '../../../shared/hooks/useMutation';
import { type PageProps, useFleet } from '../../../shared/hooks/useResource';
import { type Station } from '../../../shared/stations/types';
import { timing } from '../../../config/runtime';
import { useState } from 'react';
import { ChevronRight, Mouse, Monitor } from 'lucide-react';
import { Feedback } from '../../../shared/ui/AdminUi';

import { linuxMode } from '../../../shared/stations/LinuxStation';

const scenarios = [
  {
    name: 'G HUB',
    kind: commandId.RgbSetupGhub,
    icon: Mouse,
    summary: 'Включить управление подсветкой и снять постоянный профиль. Может открыться окно G HUB.',
  },
  {
    name: 'MSI Center',
    kind: commandId.RgbSetupMsi,
    icon: Monitor,
    summary: 'Включить Mystic Light и отключить перезапись стороннего RGB после перезагрузки.',
  },
];
interface Target extends Station {
  snapshot?: { rgb?: { setupAvailable?: boolean } } | null;
  jobs?: { id: string; state: string; result?: string }[];
}
const states: Record<string, string> = {
  queued: 'В очереди',
  delivered: 'Выполняется',
  completed: 'Выполнено',
  declined: 'Отклонено',
  cancelled: 'Отменено',
  expired: 'Истекло время',
  failed: 'Ошибка',
};
function Setup({ scenario, ...props }: PageProps & { scenario: (typeof scenarios)[number] }) {
  const [ids, select] = useState<string[]>([]);
  const [results, track] = useState<{id: string; status: string; jobId?: string | null}[]>([]);
  const m = useMutation(props);
  const agents = useFleet<Target>(props, results.length ? timing.poll.job : timing.poll.fleet);
  const stations = agents.data || [];
  const ready = (station: Target) => station.online && !linuxMode(station) &&
    !!station.snapshot?.rgb?.setupAvailable && !!station.policyRgbReady &&
    !station.jobs?.some(j => j.state === 'queued' || j.state === 'delivered');
  async function send() {
    if (!ids.length || agents.error || m.busy) return;
    await m.run(async () => {
      track(await submitBatch(props.session, { agentIds: ids, kind: scenario.kind, color: null }));
      agents.refresh();
    });
  }
  return (
    <div className="settings-form">
      <p>{scenario.summary} Выберите до 100 ПК с готовым агентом Windows.</p>
      <button type="button" className="secondary" disabled={m.busy}
        onClick={() => select(stations.filter(ready).slice(0,100).map(s => s.id))}>Выбрать все готовые ПК</button>
      <button type="button" className="secondary" disabled={m.busy} onClick={() => select([])}>Снять выбор</button>
      <div role="group" aria-label="ПК для настройки">
        {stations.map(s => <label key={s.id}>
          <input type="checkbox" checked={ids.includes(s.id)}
            disabled={m.busy || (!ids.includes(s.id) && (!ready(s) || ids.length >= 100))}
            onChange={e => select(old => e.target.checked ? [...old,s.id] : old.filter(id => id !== s.id))} />
          {s.name}{!ready(s) ? ' · не готов' : ''}
        </label>)}
      </div>
      <Feedback error={agents.error || m.error} />
      {results.map(r => {
        const station = stations.find(s => s.id === r.id);
        const job = station?.jobs?.find(j => j.id === r.jobId);
        const state = job?.state || r.status;
        return <p role="status" key={r.id}>{station?.name || r.id} · {states[state] || state}{job?.result ? ' · ' + job.result : ''}</p>;
      })}
      <button disabled={!ids.length || !!agents.error || m.busy} onClick={() => void send()}>
        Запустить настройку {scenario.name} ({ids.length})
      </button>
    </div>
  );
}
export function LightingScenarios({ filter, ...props }: PageProps & { filter: string }) {
  const [active, setActive] = useState('');
  const visible = scenarios.filter((x) =>
    ('Подсветка ' + x.name + ' ' + x.summary).toLowerCase().includes(filter.trim().toLowerCase()),
  );
  if (!visible.length) return null;
  return (
    <div className="lighting-scenarios">
      {visible.map((s) => (
        <section className="settings-card" key={s.kind}>
          <button
            className="secondary"
            aria-expanded={active === s.kind}
            onClick={() => setActive(active === s.kind ? '' : s.kind)}
          >
            <s.icon size={18} />
            Настроить {s.name}
            <ChevronRight size={16} />
          </button>
          {active === s.kind ? <Setup {...props} scenario={s} /> : <small>{s.summary}</small>}
        </section>
      ))}
    </div>
  );
}
