import { useEffect } from 'react';
import { Globe } from 'lucide-react';
import { timing } from '../../config/runtime';
import { ApiError, writeAdmin } from '../../shared/api/api';
import { useMutation } from '../../shared/hooks/useMutation';
import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { Feedback } from '../../shared/ui/AdminUi';
import { FeatureSwitch } from '../../shared/ui/WorkspaceUi';
import './guest-internet.css';

interface InternetPolicy {
  revision: number;
  enabled: boolean;
  canEdit: boolean;
  overrides: Record<string, boolean>;
}
interface RuleProps extends PageProps {
  club: string;
  locked: boolean;
  selection?: {
    stations: { id: string; name: string }[];
    complete: boolean;
    verify: () => Promise<void>;
    network: (enabled: boolean) => void;
  };
  station?: { id: string; name: string; accounts: boolean; network: boolean };
}
type Choice = 'inherit' | 'allow' | 'deny';
const path = '/guest-support/internet';
const labels = { inherit: 'Как в клубе', allow: 'Разрешить', deny: 'Запретить' } as const;

function valid(policy: InternetPolicy | null): policy is InternetPolicy {
  return !!policy && Number.isSafeInteger(policy.revision) && policy.revision >= 0 &&
    typeof policy.enabled === 'boolean' && typeof policy.canEdit === 'boolean' &&
    !!policy.overrides && typeof policy.overrides === 'object' && !Array.isArray(policy.overrides) &&
    Object.entries(policy.overrides).every(([id, value]) => /^[a-f0-9]{32}$/i.test(id) && typeof value === 'boolean');
}

/** One revision covers both the club default and the exceptions. Never merge a stale edit automatically. */
export function GuestInternetRule({ station, selection, locked, club, ...props }: RuleProps) {
  const policy = useResource<InternetPolicy>(path, props, timing.poll.operations);
  const change = useMutation(props);
  const { data } = policy;
  const { notice, setNotice } = change;
  useEffect(() => {
    if (!notice) return;
    const id = window.setTimeout(() => setNotice(''), 3500);
    return () => window.clearTimeout(id);
  }, [notice, setNotice]);
  if (policy.error || !valid(data)) {
    if (policy.loading) return <small role="status">Проверяем доступ без входа…</small>;
    return <Feedback error={policy.error || 'Не удалось прочитать настройку интернета без входа.'} />;
  }

  const override = station ? data.overrides[station.id] : undefined;
  const choice: Choice = override == null ? 'inherit' : override ? 'allow' : 'deny';
  const count = Object.keys(data.overrides).length;
  const disabled = !data.canEdit || locked || change.busy || policy.loading || !club;
  const prerequisites = station && (!station.accounts || !station.network);
  const note = station
    ? prerequisites && (override ?? data.enabled)
      ? 'Для доступа включите гостевые аккаунты и сетевую диагностику.'
      : 'В клубе ' + (data.enabled ? 'разрешено' : 'запрещено') + ' · Zapret и Zapret + WARP'
    : 'Zapret и Zapret + WARP на ПК с гостевыми аккаунтами и сетевой диагностикой.' +
      (count ? ' Исключений · ' + count : '');

  const permitted = selection?.stations.filter(({ id }) => data.overrides[id] ?? data.enabled).length;
  const batchLocked = disabled || !selection?.complete || !selection.stations.length;
  function save(next: Choice, batch = false) {
    if (disabled || !data) return;
    const { revision, overrides: current } = data;
    const overrides = { ...current };
    if (batch && batchLocked) return;
    const targets = station ? [station] : batch && selection ? selection.stations : [];
    const enabled = targets.length ? data.enabled : next === 'allow';
    for (const { id } of targets) {
      if (next === 'inherit') delete overrides[id];
      else overrides[id] = next === 'allow';
    }
    const question = targets.length
      ? 'Интернет без входа на ' + (batch ? targets.length + ' ПК · ' : '') +
        targets.map((pc) => pc.name).join(', ') + ' · «' + labels[next] + '»? Остальные ПК сохранят свои настройки.'
      : (enabled ? 'Разрешить' : 'Запретить') + ' интернет без входа в клубе «' + club + '»? Исключения для отдельных ПК сохранятся.';
    const currentPage = location.hash;
    void change.run(async () => {
      if (!(await askConfirm(question)) || currentPage !== location.hash) return;
      try {
        if (batch && selection) await selection.verify();
        if (currentPage !== location.hash) return;
        const saved = await writeAdmin<InternetPolicy>(path, props.session, { revision, enabled, overrides, confirm: true });
        if (!valid(saved) || saved.enabled !== enabled || targets.some(({ id }) => saved.overrides[id] !== overrides[id]))
          throw new Error('Сохранение не подтверждено. Проверьте настройку.');
        setNotice(batch ? 'Сохранено · ' + targets.length + ' ПК' : 'Сохранено');
      } catch (e) {
        if (e instanceof ApiError && e.status === 409)
          throw new Error('Настройки изменились. Проверьте обновлённое правило и повторите выбор.');
        throw e;
      } finally {
        policy.refresh();
      }
    });
  }

  return (
    <div className="guest-internet">
      <section aria-label="Интернет без входа" className="guest-internet-row">
        <Globe size={18} aria-hidden />
        <div>
          <strong>Интернет без входа</strong>
          {notice && <span role="status" className="online">{notice}</span>}
          <small>{note}</small>
        </div>
        {station ? (
          <select aria-label={'Интернет без входа на ' + station.name} value={choice}
            disabled={disabled} onChange={(e) => save(e.target.value as Choice)}>
            {Object.entries(labels).map(([key, text]) => <option key={key} value={key}>{text}</option>)}
          </select>
        ) : (
          <FeatureSwitch label="Интернет без входа в клубе" checked={data.enabled} disabled={disabled}
            onChange={(value) => save(value ? 'allow' : 'deny')} />
        )}
        {selection && (
          <div className="guest-internet-batch">
            <strong>По правилу разрешено · {permitted} из {selection.stations.length} ПК</strong>
            <select aria-label="Сетевая диагностика на выбранных ПК" value="" disabled={batchLocked}
              onChange={(e) => selection.network(e.target.value === 'allow')}>
              <option value="" disabled>Сетевая диагностика</option>
              <option value="allow">Включить</option>
              <option value="deny">Выключить</option>
            </select>
            <select aria-label="Интернет без входа на выбранных ПК" value="" disabled={batchLocked}
              onChange={(e) => save(e.target.value as Choice, true)}>
              <option value="" disabled>Интернет без входа</option>
              {Object.entries(labels).map(([key, text]) => <option key={key} value={key}>{text}</option>)}
            </select>
          </div>
        )}
      </section>
      <Feedback error={change.error} />
    </div>
  );
}
