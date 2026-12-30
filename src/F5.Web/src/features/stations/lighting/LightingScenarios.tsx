import { commandId } from '../../../config/commands.ts';
import { ghubSetupHelp } from '../commands/approval';
import { submitBatch } from '../commands/batch';
import { useMutation } from '../../../shared/hooks/useMutation';
import { type PageProps, useFleet } from '../../../shared/hooks/useResource';
import { type Pc, type BatchResult } from '../types';
import { prepareTargets } from '../commands/targets';
import { ScenarioTargets } from '../../studio/ScenarioTargets';
import { BatchProgress } from '../commands/BatchProgress';
import { resolveOutcome } from '../commands/outcomes';
import { jobStatus, active } from '../jobs';
import { askConfirm } from '../../../shared/ui/ActionDialog';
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
    summary: ghubSetupHelp,
  },
  {
    name: 'MSI Center',
    kind: commandId.RgbSetupMsi,
    icon: Monitor,
    summary: 'Включить Mystic Light и отключить перезапись стороннего RGB после перезагрузки.',
  },
];
/** Фиксирует получателей перед подтверждением и сопоставляет квитанции с фактическими заданиями. */
function Setup({ scenario, ...props }: PageProps & { scenario: (typeof scenarios)[number] }) {
  const [ids, select] = useState<string[]>([]);
  const [{ rows: results, runId }, track] = useState<{ rows: BatchResult[]; runId: number }>({ rows: [], runId: 0 });
  const m = useMutation(props);
  const agents = useFleet<Pc>(props, results.length ? timing.poll.job : timing.poll.fleet);
  const stations = agents.data || [];
  const outcomes = results.map((row) => {
    const station = stations.find((s) => s.id === row.id);
    const { job, state } = resolveOutcome(row, scenario.kind, station?.jobs || [], !agents.error, true);
    const detail = job?.result || job?.progress || row.detail;
    return {
      id: row.id,
      name: station?.name,
      state,
      label: job && jobStatus(job),
      detail: detail && <small>{detail}</small>,
    };
  });
  const waiting = new Set(
    outcomes.filter((x) => x.state === 'queued' || x.state === 'delivered').map((x) => x.id),
  );
  function issue(pc: Pc) {
    if (!pc.online) return 'Агент не в сети.';
    if (linuxMode(pc) || !pc.snapshot?.rgb?.setupAvailable)
      return 'Нужен агент Windows с поддержкой настройки.';
    if (!pc.policyRgbReady) return 'Настройка подсветки недоступна.';
    if (active(pc) || waiting.has(pc.id)) return 'ПК выполняет задание.';
    return null;
  }
  const plan = prepareTargets(ids, stations, issue);
  async function send() {
    if (!plan.ids.length || agents.error || m.busy) return;
    if (
      ids.length > 1 &&
      !(await askConfirm(
        'Настроить ' + scenario.name + ' · ' + plan.names + '?\n' + scenario.summary + plan.omitted,
      ))
    )
      return;
    await m.run(async () => {
      const rows = await submitBatch(props.session, { agentIds: plan.ids, kind: scenario.kind, color: null });
      track((previous) => ({ rows: [...rows, ...plan.skipped], runId: previous.runId + 1 }));
      agents.refresh();
    });
  }
  return (
    <div className="settings-form">
      <p>{scenario.summary}</p>
      <ScenarioTargets
        {...props}
        label="ПК для настройки"
        stations={stations}
        selected={ids}
        change={select}
        disabled={m.busy || !!agents.error}
        allowed={(pc) => !issue(pc)}
      />
      <Feedback error={agents.error || m.error} />
      <button disabled={!plan.ids.length || !!agents.error || m.busy} onClick={() => void send()}>
        Запустить настройку {scenario.name}
        {plan.ids.length > 1 && ' · ' + plan.ids.length + ' ПК'}
      </button>
      {outcomes.length > 0 && (
        <div className="batch-results">
          <BatchProgress key={runId} rows={outcomes} />
        </div>
      )}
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
