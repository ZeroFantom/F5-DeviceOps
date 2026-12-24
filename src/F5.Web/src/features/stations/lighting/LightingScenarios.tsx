import { commandId } from '../../../config/commands.ts';
import { submitBatch } from '../commands/batch';
import { useMutation } from '../../../shared/hooks/useMutation';
import { type PageProps, useFleet } from '../../../shared/hooks/useResource';
import { type Station } from '../../../shared/stations/types';
import { timing } from '../../../config/runtime';
import { useState } from 'react';
import { ChevronRight, Mouse, Monitor } from 'lucide-react';
import { Feedback } from '../../../shared/ui/AdminUi';
import { StationSelect } from '../../../shared/stations/TelemetryUi';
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
  const [id, select] = useState(''),
    [jobId, track] = useState('');
  const m = useMutation(props);
  const agents = useFleet<Target>(props, jobId ? timing.poll.job : timing.poll.fleet);
  const station = agents.data?.find((x) => x.id === id);
  const job = station?.jobs?.find((j) => j.id === jobId);
  const reason =
    station &&
    (!station.online
      ? 'Агент не на связи.'
      : linuxMode(station)
        ? 'Для Linux используйте OpenRGB.'
        : !station.snapshot?.rgb?.setupAvailable
          ? 'Обновите агент Windows и дождитесь отчёта о подсветке.'
          : !station.policyRgbReady
            ? 'Включите удалённые команды на станции.'
            : station.jobs?.some((j) => j.state === 'queued' || j.state === 'delivered')
              ? 'На станции есть активное задание.'
              : '');
  async function send() {
    if (!station || reason || agents.error) return;
    track('');
    await m.run(async () => {
      const [r] = await submitBatch(props.session, { agentIds: [id], kind: scenario.kind, color: null });
      if (r?.status !== 'queued' || !r.jobId) {
        m.setError('Задание не принято · ' + (r?.status || 'нет ответа'));
        return;
      }
      track(r.jobId);
      agents.refresh();
    });
  }
  return (
    <div className="settings-form">
      <p>
        {scenario.summary} На ПК нужны установленное приложение и обычный сеанс Windows. Окно может временно
        открыться.
      </p>
      <StationSelect
        history
        stations={agents.data || []}
        label="ПК для настройки"
        value={id}
        disabled={m.busy}
        onChange={(v) => {
          select(v);
          track('');
          m.setError('');
        }}
      />
      {reason && <small>{reason}</small>}
      <Feedback error={agents.error || m.error} />
      {jobId && (
        <p role="status">
          {job
            ? (states[job.state] || job.state) + (job.result ? ' · ' + job.result : '')
            : 'В очереди · ожидаем отчёт агента'}
        </p>
      )}
      <button
        disabled={!station || !!reason || !!agents.error || m.busy || (!!jobId && !job)}
        onClick={() => void send()}
      >
        Запустить настройку {scenario.name}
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
