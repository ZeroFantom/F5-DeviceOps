import { CircleAlert, CircleCheck, CircleHelp, Info } from 'lucide-react';
import { timing } from '../../config/runtime';
import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { date } from '../../shared/stations/TelemetryUi';
import { ActionLink } from '../../shared/ui/PanelCard';
import { LegacyTransitionReport, useLegacyTransition } from '../hardware/HardwarePanel';
import { updateDiagnosis, type UpdateReleases, type UpdateStation } from './updateDiagnosis';

interface SafetyReport {
  persistence?: {
    decision: { allowed: boolean; state: string; reason: string; until?: string | null; eventCorroborated?: boolean };
    observation?: { context: { volumes: string[] }; at: string } | null;
    ssh?: { state: string; observedAt: string } | null;
  } | null;
}

const icons = { warning: CircleAlert, ok: CircleCheck, unknown: CircleHelp, info: Info };

/** Уточняет допуск и совместимый переход только для выбранного ПК. */
export function UpdateSummary({ station, releases, ...props }: PageProps & {
  station: UpdateStation & { name: string };
  releases: UpdateReleases;
}) {
  const id = station.id;
  const policy = useResource<SafetyReport>('/station-compatibility/' + encodeURIComponent(id) + '/policy', props, timing.poll.operations);
  const legacy = useLegacyTransition(id, props);
  const safety = policy.error ? null : policy.data?.persistence;
  const pending = (policy.loading && !policy.data) || (legacy.loading && !legacy.data);
  const diagnosis = updateDiagnosis({
    station, releases, stale: !!policy.error || !!legacy.error || !policy.data || !legacy.data,
    decision: safety?.decision, transition: legacy.error ? null : legacy.data, now: Date.now(),
  });
  const Icon = pending ? Info : icons[diagnosis.level];
  return (
    <section className="update-summary" aria-label="Диагностика обновления">
      <div className="update-diagnosis" role="status" data-level={pending ? 'info' : diagnosis.level}>
        <Icon size={20} aria-hidden />
        <div>
          <strong>{station.name} · {pending ? 'Сверяем отчёты…' : diagnosis.title}</strong>
          {!pending && <p>{diagnosis.next}</p>}
        </div>
      </div>
      <div className="update-evidence">
        <div className="rollout-safety">
          <strong>Сохранность обновления · {station.name}</strong>
          <p>{policy.error || safety?.decision.reason || (policy.loading ? 'Получаем состояние станции…' : 'Нет свежего отчёта о режиме диска.')}</p>
          {safety?.observation && <small>Тома: {safety.observation.context.volumes.join(', ')} · наблюдение {date(safety.observation.at)}</small>}
          {safety?.decision.eventCorroborated && <small>Автоматическая краткая сверка до {date(safety.decision.until)}. Будет повторена перед записью.</small>}
          {safety?.ssh && <small>Дополнительное SSH-наблюдение {date(safety.ssh.observedAt)} · не самостоятельный допуск.</small>}
          <ActionLink href={'#stations?pc=' + encodeURIComponent(id) + '&tab=equipment'}>Открыть карточку ПК для проверки допуска</ActionLink>
        </div>
        <LegacyTransitionReport {...props} id={id} status={legacy} readOnly />
      </div>
    </section>
  );
}
