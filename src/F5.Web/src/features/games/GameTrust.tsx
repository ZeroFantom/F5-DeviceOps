import { useMutation } from '../../shared/hooks/useMutation';
import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { timing } from '../../config/runtime';
import { panelVersion } from '../../config/compatibility';
import { GtaClub } from './GtaClub';
import { useLayoutEffect, useRef } from 'react';
import { BadgeCheck, RefreshCw, ShieldCheck } from 'lucide-react';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { Feedback } from '../../shared/ui/AdminUi';
import { ApiError, readAdmin, writeAdmin } from '../../shared/api/api';

type Trust = {
  owner: boolean;
  observed: string | null;
  approved: string | null;
  sourceId: string | null;
  matched: boolean;
  configured: boolean;
};
type Props = PageProps & {
  pc: Station & { serviceVersion?: string | null; serverHost?: boolean };
  complete: boolean;
  fresh: boolean;
  busy: boolean;
  launching: boolean;
};
const sha = (value: unknown): value is string => typeof value === 'string' && /^[0-9A-F]{64}$/.test(value);
const same = (a: Trust, b: Trust) =>
  a.owner === b.owner &&
  a.observed === b.observed &&
  a.approved === b.approved &&
  a.sourceId === b.sourceId &&
  a.matched === b.matched &&
  a.configured === b.configured;
function valid(t: Trust | null): t is Trust {
  if (
    !t ||
    typeof t.owner !== 'boolean' ||
    typeof t.configured !== 'boolean' ||
    typeof t.matched !== 'boolean' ||
    (t.matched && !t.configured)
  )
    return false;
  if (!t.owner) return true;
  return (
    (t.observed == null || sha(t.observed)) &&
    (t.configured ? sha(t.approved) : t.approved == null) &&
    t.matched === !!(t.observed && t.approved && t.observed === t.approved)
  );
}

export function GameTrust({ pc, complete, fresh, busy, launching, ...props }: Props) {
  const path = '/game-trust/' + encodeURIComponent(pc.id);
  const resource = useResource<Trust>(path, props, timing.poll.fleet),
    m = useMutation(props);
  const trust = !resource.error && !resource.loading && valid(resource.data) ? resource.data : null;
  const release = panelVersion();
  const current =
    release &&
    pc.serviceVersion === release &&
    pc.snapshot &&
    typeof pc.snapshot === 'object' &&
    'agentVersion' in pc.snapshot &&
    pc.snapshot.agentVersion === release;
  const reason = pc.serverHost
    ? 'Сервер не может быть источником эталона.'
    : !pc.online || !pc.serviceOnline
      ? 'Ожидаем подключения агента и службы Windows.'
      : !current
        ? 'Обновите агент и службу Windows до версии панели.'
        : !fresh
          ? 'Обновите опись ПО на этом ПК.'
          : !complete
            ? 'Для проверки нужна одна полная сборка VODKA и GTA 6 на одном диске.'
            : '';
  const ready = !!trust?.owner && !busy;
  const mayApprove = ready && !reason && !trust.matched && sha(trust.observed);
  const mayRevoke = ready && trust.configured && sha(trust.approved);
  // Never carry a reviewed digest across navigation, a different session or a new station report.
  const generation = useRef(0);
  useLayoutEffect(
    () => () => {
      generation.current++;
    },
    [
      pc.id,
      pc.name,
      props.session.token,
      reason,
      busy,
      trust?.owner,
      trust?.observed,
      trust?.approved,
      trust?.matched,
      trust?.configured,
      trust?.sourceId,
    ],
  );
  async function change(revoke: boolean) {
    if (!trust || m.busy || !(revoke ? mayRevoke : mayApprove)) return;
    const digest = revoke ? null : trust.observed,
      expected = trust.approved ?? null;
    const scope = generation.current;
    const message = revoke
      ? 'Отозвать доверие клуба к VODKA и GTA 6 для всех ПК?\n\nВыбранный ПК · ' +
        pc.name +
        '\nSHA-256 эталона\n' +
        expected +
        '\n\nЛокальные разрешения на ПК сохранятся. Запущенные игры продолжат работать.'
      : 'Сделать эталоном клуба сборку VODKA и GTA 6 с ' +
        pc.name +
        '?\n\nSHA-256 сборки\n' +
        digest +
        '\n\nКомплект без цифровой подписи. Совпадение SHA-256 не подтверждает безопасность файлов. ' +
        (expected ? 'Новый эталон заменит действующий. ' : '') +
        'На других ПК клуба разрешение получит только идентичный комплект. Игра сама не запустится.';
    await m.run(async () => {
      if (!(await askConfirm(message))) return;
      const stale = 'Данные изменились. Проверьте выбранный ПК и SHA-256 ещё раз.';
      try {
        if (scope !== generation.current) throw new Error(stale);
        const latest = await readAdmin<Trust>(path, props.session);
        if (scope !== generation.current || !valid(latest) || !same(trust, latest)) throw new Error(stale);
        const updated = await writeAdmin<Trust>(path, props.session, { digest, expected });
        if (
          !valid(updated) ||
          !updated.owner ||
          updated.configured !== !revoke ||
          (!revoke && (updated.approved !== digest || updated.sourceId !== pc.id))
        )
          throw new Error('Сервер не подтвердил изменение. Проверьте состояние доверия клуба.');
        m.setNotice(revoke ? 'Доверие клуба отозвано.' : 'Эталон клуба сохранён. Игра не запускалась.');
      } catch (e) {
        if (e instanceof ApiError && e.status === 409) throw new Error(stale);
        if (e instanceof ApiError && e.status === 403)
          throw new Error('Изменять эталон может только владелец клуба.');
        throw e;
      } finally {
        resource.refresh();
      }
    });
  }
  // A running game launch pauses inventory. A redacted hash alone never establishes a match.
  const waitingAfterLaunch =
    launching && trust?.owner && trust.configured && !trust.matched && !trust.observed;
  const title = resource.loading
    ? 'Проверяем статус…'
    : !trust
      ? 'Статус недоступен'
      : !trust.configured
        ? 'Эталон не задан'
        : reason
          ? 'Проверка недоступна'
          : trust.matched
            ? 'Сборка совпадает с эталоном'
            : !trust.owner
              ? 'Совпадение не подтверждено'
              : waitingAfterLaunch
                ? 'Идёт запуск GTA 6'
                : !trust.observed
                  ? 'Ожидаем SHA-256'
                  : 'Сборка отличается от эталона';
  const detail =
    reason ||
    (waitingAfterLaunch
      ? 'Агент временно приостановил опись ПО. Ждём свежие данные после запуска.'
      : !trust?.owner
        ? 'Изменять эталон может только владелец клуба.'
        : !trust.observed
          ? 'Ожидаем SHA-256 полного комплекта от станции.'
          : trust.matched && trust.sourceId === pc.id
            ? 'Этот ПК выбран источником эталона.'
            : '');
  return (
    <>
      {trust?.owner && <GtaClub {...props} disabled={busy || launching || m.busy} />}
      <section className="game-trust" aria-label="Доверие клуба к GTA 6">
        <header>
          <h5>
            <ShieldCheck size={17} aria-hidden />
            Доверие клуба
          </h5>
          <button
            type="button"
            className="secondary"
            aria-label="Обновить статус доверия"
            disabled={resource.loading || m.busy}
            onClick={() => {
              m.setError('');
              m.setNotice('');
              resource.refresh();
            }}
          >
            <RefreshCw size={14} aria-hidden />
            Обновить статус
          </button>
        </header>
        <div className="game-trust-state" role="status" data-match={!!trust?.matched && !reason}>
          {trust?.matched && !reason && <BadgeCheck size={16} aria-hidden />}
          {title}
        </div>
        {trust && detail && <small>{detail}</small>}
        {trust?.owner && (
          <>
            {trust.observed && (
              <small>
                SHA-256 · {pc.name}
                <code>{trust.observed}</code>
              </small>
            )}
            {trust.approved && !trust.matched && (
              <small>
                SHA-256 · Эталон клуба<code>{trust.approved}</code>
              </small>
            )}
            {mayApprove && (
              <small>
                Комплект без цифровой подписи. Эталон разрешит запуск идентичных файлов на ПК клуба.
                Назначение само игру не запускает.
              </small>
            )}
            <footer>
              {!trust.matched && (
                <button
                  type="button"
                  className="secondary"
                  disabled={m.busy || !mayApprove}
                  onClick={() => void change(false)}
                >
                  Сделать эталоном клуба
                </button>
              )}
              {trust.configured && (
                <button
                  type="button"
                  className="secondary"
                  disabled={m.busy || !mayRevoke}
                  onClick={() => void change(true)}
                >
                  Отозвать
                </button>
              )}
            </footer>
          </>
        )}
        <Feedback
          error={
            m.error ||
            resource.error ||
            (!resource.loading && !trust ? 'Нет подтверждённых данных о доверии клуба.' : '')
          }
          notice={m.notice}
        />
      </section>
    </>
  );
}
