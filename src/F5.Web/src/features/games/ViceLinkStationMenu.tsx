import { useState } from 'react';
import { ApiError, readAdmin, writeAdmin } from '../../shared/api/api';
import { releaseVersion } from '../../config/release';
import { timing } from '../../config/runtime';
import { vendorVersions } from '../../config/vendors';
import { useMutation } from '../../shared/hooks/useMutation';
import { useFleet, useResource, type PageProps } from '../../shared/hooks/useResource';
import { linuxMode } from '../../shared/stations/LinuxStation';
import { date } from '../../shared/stations/TelemetryUi';
import type { Station } from '../../shared/stations/types';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { Feedback } from '../../shared/ui/AdminUi';
import { useCommandScope } from '../stations/commands/useCommandScope';

export const menuNames = { keep: 'Оставить как на ПК', ru: 'Русский', en: 'English', ar: 'العربية' };
export type MenuLanguage = keyof typeof menuNames;
export function menuLanguages(russian?: boolean) {
  return (Object.keys(menuNames) as MenuLanguage[]).filter(code => code !== 'ru' || russian === true);
}

type Override = MenuLanguage | 'inherit';
type Preferences = {
  stationId: string;
  stationLanguage: Override;
  viceLinkLanguage: MenuLanguage;
  effectiveLanguage: MenuLanguage;
  viceLinkRussian: boolean;
};
type AgentReport = {
  version: string;
  status: 'written' | 'unsupported' | 'error';
  language?: Exclude<MenuLanguage, 'keep'> | null;
  at: string;
};
type Pc = Station & { snapshot?: { agentVersion?: string; viceLinkMenu?: AgentReport | null } | null };
type Scope = PageProps & { clubLanguage: MenuLanguage; refreshClub: () => void };

function matchesStation(value: Preferences | null, id: string): value is Preferences {
  if (value?.stationId !== id) return false;
  const allowed = menuLanguages(value.viceLinkRussian);
  return allowed.includes(value.viceLinkLanguage) &&
    (value.stationLanguage === 'inherit' || allowed.includes(value.stationLanguage)) &&
    value.effectiveLanguage === (value.stationLanguage === 'inherit' ? value.viceLinkLanguage : value.stationLanguage);
}

/** A past write is evidence about the local configuration, never a receipt for a new selection. */
function AgentStatus({ pc }: { pc: Pc }) {
  const agent = pc.snapshot;
  const report = agent?.viceLinkMenu;
  if (agent?.agentVersion !== releaseVersion) return <small>Нет отчёта от актуального агента. Проверьте обновление F5.</small>;
  if (!report || !Number.isFinite(Date.parse(report.at)) || ![vendorVersions.viceLink, vendorVersions.viceLink + '-F5-ru.1'].includes(report.version))
    return <small>Отчёта пока нет. После запуска мультиплеера проверьте связь с агентом.</small>;

  const lang = report.language;
  const verified = report.status === 'written' && (lang === 'ar' || lang === 'en' ||
    (lang === 'ru' && report.version === vendorVersions.viceLink + '-F5-ru.1'));
  const detail = verified ? 'В настройках подтверждён язык «' + menuNames[lang] + '»'
    : report.status === 'unsupported' ? 'Русский язык недоступен в этом модуле'
    : 'Запись не подтверждена';
  return (
    <div className="gta-menu-report" data-verified={verified}>
      <strong>{detail}</strong>
      <small>Последний отчёт · {date(report.at)} · Vice Link {report.version}</small>
    </div>
  );
}

function StationLanguage({ pc, clubLanguage, refreshClub, ...props }: Scope & { pc: Pc }) {
  const path = '/gta6?stationId=' + encodeURIComponent(pc.id);
  const preference = useResource<Preferences>(path, props, timing.poll.background);
  const save = useMutation(props);
  const current = preference.data;
  const scope = useCommandScope(props.session, JSON.stringify([pc.id, pc.name, pc.club, clubLanguage, current?.stationLanguage]));
  if (preference.error) return <small role="alert">Настройки ПК недоступны. Проверьте доступ владельца и регистрацию ПК.</small>;
  if (!current && preference.loading) return <small>Чтение настроек ПК…</small>;
  if (!matchesStation(current, pc.id)) return <small role="alert">Обновите сервер для настройки языка отдельного ПК.</small>;

  const { stationLanguage, effectiveLanguage, viceLinkLanguage } = current;
  const languages = menuLanguages(current.viceLinkRussian);
  const stale = clubLanguage !== viceLinkLanguage;
  const locked = stale || save.busy || preference.loading;
  async function change(language: Override) {
    if (locked || language === stationLanguage || (language !== 'inherit' && !languages.includes(language))) return;
    await save.run(async () => {
      const action = language === 'inherit'
        ? 'Вернуть настройку клуба «' + menuNames[clubLanguage] + '»'
        : language === 'keep' ? 'Оставлять язык меню без изменений' : 'Выбрать «' + menuNames[language] + '»';
      if (!(await askConfirm(action + ' только для ' + pc.name + '? Настройка действует со следующего запуска мультиплеера. Остальные ПК не изменятся.'))) return;
      if (!scope.active) return;
      try {
        await writeAdmin('/gta6/lan/station', props.session, {
          stationId: pc.id, language, expectedLanguage: stationLanguage, expectedClubLanguage: clubLanguage, confirmed: true,
        });
        const saved = await readAdmin<Preferences>(path, props.session);
        if (!matchesStation(saved, pc.id) || saved.stationLanguage !== language)
          throw new Error('Сервер не подтвердил настройку выбранного ПК.');
        save.setNotice('Настройка ' + pc.name + ' сохранена на сервере.');
      } catch (error) {
        if (error instanceof ApiError && error.status === 409) {
          refreshClub();
          throw new Error('Язык ПК или клуба уже изменился. Проверьте текущий выбор.');
        }
        throw error;
      } finally {
        preference.refresh();
      }
    });
  }
  return (
    <>
      <div className="gta-menu-language">
        <div>
          <label htmlFor="gta-vice-station-language">Язык на {pc.name}</label>
          <small id="gta-vice-station-hint">{stale ? 'Настройка клуба изменилась. Обновите данные.'
            : effectiveLanguage === 'keep' ? 'При следующем запуске F5 оставит язык меню без изменений.'
            : 'Следующий запуск мультиплеера · ' + menuNames[effectiveLanguage]}</small>
        </div>
        <select id="gta-vice-station-language" value={stationLanguage} disabled={locked}
          aria-describedby="gta-vice-station-hint" onChange={event => void change(event.target.value as Override)}>
          <option value="inherit">Как в клубе · {menuNames[viceLinkLanguage]}</option>
          {languages.map(code => <option key={code} value={code} lang={code === 'keep' ? 'ru' : code}>{menuNames[code]}</option>)}
        </select>
      </div>
      {stale && <button className="secondary" type="button" onClick={() => { refreshClub(); preference.refresh(); }}>Обновить данные</button>}
      <div role="status"><AgentStatus pc={pc} /></div>
      <Feedback error={save.error} notice={save.notice} />
    </>
  );
}

/** Choose one registered PC, including an offline PC. LAN enablement always remains club-wide. */
export function ViceLinkStationMenu(props: Scope) {
  const fleet = useFleet<Pc>(props);
  const club = useResource<{ name?: string; conflict: boolean }>('/server-club', props, timing.poll.background);
  const [id, select] = useState('');
  const ready = club.data?.name && club.data.conflict === false && !club.error && !fleet.error && !!fleet.data;
  const stations = ready ? fleet.data!.filter(pc => pc.club === club.data?.name && /^[a-f0-9]{32}$/i.test(pc.id) && !linuxMode(pc))
    .sort((a, b) => a.name.localeCompare(b.name, 'ru', { numeric: true })) : [];
  const selected = stations.find(pc => pc.id === id);
  return (
    <section className="gta-vice-station" aria-label="Язык Vice Link на одном ПК">
      <div className="gta-menu-language">
        <div>
          <label htmlFor="gta-vice-station">Проверить на одном ПК</label>
          <small>Выберите язык для одной станции. «Как в клубе» вернёт общую настройку.</small>
        </div>
        <select id="gta-vice-station" value={selected?.id ?? ''} disabled={!stations.length} onChange={e => select(e.target.value)}>
          <option value="">{fleet.loading || club.loading ? 'Загрузка…' : !ready ? 'Нет данных клуба' :
            stations.length ? 'Выберите ПК' : 'Нет станций Windows'}</option>
          {stations.map(pc => <option key={pc.id} value={pc.id}>{pc.name}{!pc.online && ' · не в сети'}</option>)}
        </select>
      </div>
      {selected && <StationLanguage {...props} key={selected.id + props.clubLanguage} pc={selected} />}
    </section>
  );
}
