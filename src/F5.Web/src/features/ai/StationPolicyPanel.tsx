import { GuestInternetRule } from '../network/GuestInternetRule';
import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { useMutation } from '../../shared/hooks/useMutation';
import { timing } from '../../config/runtime';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { useState } from 'react';
import { MessagesSquare } from 'lucide-react';
import { PanelCard } from '../../shared/ui/PanelCard';
import { Feedback } from '../../shared/ui/AdminUi';
import { readAdmin, writeAdmin } from '../../shared/api/api';
import { saveGuestPolicy } from './GuestPolicyBatch';
import './ai-controls.css';
import { StationPolicyTable, type GuestStation } from './StationPolicyTable';
import {
  StationPolicyFilters,
  StationPolicyResults,
  StationPolicySelection,
  type PolicySummary,
} from './StationPolicyControls';

interface ClubIdentity {
  name?: string | null;
  conflict: boolean;
}
const validId = (id: string) => /^[a-f0-9]{32}$/i.test(id);
export function GuestAiStations(props: PageProps) {
  return <StationPolicyPanel {...props} mode="ai" />;
}
export function GuestModeStations(props: PageProps) {
  return <StationPolicyPanel {...props} mode="guest" />;
}
function StationPolicyPanel({ mode, ...props }: PageProps & { mode: 'ai' | 'guest' }) {
  const guest = mode === 'guest';
  const title = guest ? 'Гостевой режим' : 'Гостевой AI';
  const fleet = useResource<GuestStation[]>('/guest-support/ai-stations', props, 7000),
    club = useResource<ClubIdentity>('/server-club', props, timing.poll.fleet),
    mutation = useMutation(props);
  const [filter, setFilter] = useState('all'),
    [search, setSearch] = useState(''),
    [picked, setPicked] = useState<string[]>([]);
  const [result, setResult] = useState<PolicySummary | null>(null);
  const currentClub = club.data?.name;
  const scopeReady =
    !!currentClub &&
    club.data?.conflict === false &&
    !club.error &&
    !club.loading &&
    !!fleet.data &&
    !fleet.error &&
    !fleet.loading;
  const rows = [...(fleet.data ?? [])]
    .filter((pc) => !!currentClub && pc.club === currentClub && validId(pc.id))
    .sort((a, b) => a.name.localeCompare(b.name, 'ru', { numeric: true }));
  const state = (pc: GuestStation) => (guest ? pc.accountsEnabled : pc.enabled);
  const supported = (pc: GuestStation) =>
    typeof state(pc) === 'boolean' && (!guest || pc.guestModeSupported === true);
  const eligible = rows.filter(supported);
  const chosen = eligible.filter((pc) => picked.includes(pc.id));
  const query = search.trim().toLowerCase();
  const visible = rows.filter(
    (pc) =>
      pc.name.toLowerCase().includes(query) &&
      (filter === 'all' || (filter === 'enabled' ? state(pc) === true : pc.online)),
  );
  const blocked = (pc: GuestStation) => mutation.busy || !scopeReady || !supported(pc);
  async function verifySelection(targets: GuestStation[]) {
    const ids = targets.map((pc) => pc.id);
    const names = Object.fromEntries(targets.map((pc) => [pc.id, pc.name]));
    if (!targets.length || new Set(ids).size !== targets.length)
      throw new Error('Проверьте выбор ПК.');
    // Re-read canonical scope immediately after confirmation. The server independently checks it too.
    const [liveClub, liveRows] = await Promise.all([
      readAdmin<ClubIdentity>('/server-club', props.session),
      readAdmin<GuestStation[]>('/guest-support/ai-stations', props.session),
    ]);
    if (
      liveClub.conflict !== false ||
      liveClub.name !== currentClub ||
      ids.some(
        (id) =>
          !liveRows.some(
            (pc) => pc.id === id && pc.club === currentClub && pc.name === names[id] && supported(pc),
          ),
      )
    )
      throw new Error('Состав клуба или доступность ПК изменились. Проверьте выбор заново.');
  }
  async function apply(targets: GuestStation[], enabled: boolean, network = false) {
    if (!scopeReady || mutation.busy || !targets.length || targets.some(blocked)) return;
    const ids = targets.map((pc) => pc.id),
      names = Object.fromEntries(targets.map((pc) => [pc.id, pc.name]));
    if (new Set(ids).size !== ids.length) return;
    if (network && enabled && targets.some((pc) => !pc.accountsEnabled)) {
      mutation.setError('Сначала включите гостевые аккаунты на выбранных ПК.');
      return;
    }
    const offline = targets.filter((pc) => !pc.online).length;
    const message =
      (enabled ? 'Включить' : 'Выключить') +
      ' ' +
      (network ? 'сетевую диагностику' : guest ? 'гостевые аккаунты' : 'гостевой AI') +
      ' на ' +
      ids.length +
      ' ПК клуба «' +
      currentClub +
      '»? ' +
      targets.map((pc) => pc.name).join(', ') +
      '.' +
      (offline ? ' Без связи: ' + offline + '. Настройка сохранится до подключения.' : '') +
      (network ? ' Это влияет на сетевые инструменты профиля и доступ до входа.' : !enabled && guest ? ' Активные сеансы гостя F5 завершатся.' : '');
    if (!(await askConfirm(message))) return;
    await mutation.run(async () => {
      setResult(null);
      try {
        await verifySelection(targets);
        await saveGuestPolicy(
          ids,
          (chunk) =>
            writeAdmin('/guest-support/' + (network ? 'network' : guest ? 'accounts' : 'config'), props.session, {
              agentIds: chunk,
              enabled,
              confirmed: true,
            }),
          (batches) => setResult({ rows: names, batches }),
          props.onExpire,
        );
      } finally {
        fleet.refresh();
        club.refresh();
      }
    });
  }
  async function changeModel(pc: GuestStation, value: string) {
    if (blocked(pc) || !pc.online) return;
    await mutation.run(async () => {
      const body =
        value === 'auto'
          ? { confirm: true, automatic: true }
          : { confirm: true, profile: value, automatic: false };
      await writeAdmin('/guest-support/' + pc.id + '/ai-profile', props.session, body);
      fleet.refresh();
    });
  }

  function toggle(id: string, selected: boolean) {
    setPicked((old) => (selected ? [...new Set([...old, id])] : old.filter((current) => current !== id)));
  }
  return (
    <PanelCard
      icon={MessagesSquare}
      title={title}
      className={'ai-fleet' + (guest ? ' guest-policy-fleet' : '')}
      description={
        guest
          ? 'Доступ к профилям и игровым функциям отдельно от ИИ.'
          : 'Настройки помощника на зарегистрированных ПК.'
      }
      action={
        scopeReady && (
          <span className="ai-status" data-on={eligible.some((pc) => state(pc))}>
            Включён на {eligible.filter((pc) => state(pc)).length} из {eligible.length} ПК
          </span>
        )
      }
    >
      {guest && currentClub && club.data?.conflict === false && (
        <GuestInternetRule
          key={currentClub} {...props} club={currentClub} locked={!scopeReady || mutation.busy}
          selection={picked.length ? {
            stations: chosen,
            complete: chosen.length === picked.length,
            verify: () => verifySelection(chosen),
            network: (enabled) => void apply(chosen, enabled, true),
          } : undefined}
        />
      )}
      <StationPolicyFilters
        guest={guest}
        search={search}
        setSearch={setSearch}
        filter={filter}
        setFilter={setFilter}
      />
      <StationPolicySelection
        selected={chosen.length}
        available={eligible.length}
        picked={picked.length}
        busy={mutation.busy}
        ready={scopeReady}
        club={currentClub}
        pickAll={() => setPicked(eligible.map((pc) => pc.id))}
        clear={() => setPicked([])}
        onApply={(value) => void apply(chosen, value)}
      />
      <Feedback
        error={
          fleet.error ||
          club.error ||
          mutation.error ||
          (!scopeReady && !fleet.loading && !club.loading
            ? 'Клуб или список станций не подтверждён. Изменения недоступны.'
            : '')
        }
      />

      {result && <StationPolicyResults result={result} />}
      <StationPolicyTable
        key={filter + search}
        rows={visible}
        picked={picked}
        guest={guest}
        blocked={blocked}
        toggle={toggle}
        apply={apply}
        changeModel={changeModel}
      />
      {!visible.length && !fleet.error && (
        <p className="ai-empty" role="status">
          {fleet.loading ? 'Загружаем станции…' : 'Нет подходящих станций'}
        </p>
      )}
    </PanelCard>
  );
}
