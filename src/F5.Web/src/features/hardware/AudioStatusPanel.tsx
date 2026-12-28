import { useResource, type PageProps } from '../../shared/hooks/useResource';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { useState } from 'react';
import { Headphones, Mic, MicOff, VolumeX } from 'lucide-react';
import { writeAdmin, ApiError, messageOf } from '../../shared/api/api';
import { date } from '../../shared/stations/TelemetryUi';
import { FeatureSwitch } from '../../shared/ui/WorkspaceUi';
import type { Observation } from './peripherals/PeripheralPresencePanel';
import { HeadsetCheck } from './peripherals/HeadsetCheck';
import './audio-status.css';

interface Endpoint {
  muted: boolean;
  volume: number;
}
interface Status {
  enabled: boolean;
  state: string;
  at: string | null;
  output: Endpoint | null;
  microphone: Endpoint | null;
}

function AudioReading({ microphone = false, value }: { microphone?: boolean; value: Endpoint | null }) {
  const Icon = microphone ? (value?.muted ? MicOff : Mic) : value?.muted ? VolumeX : Headphones;
  return (
    <div className="audio-reading" data-muted={value?.muted}>
      <dt>
        <Icon aria-hidden="true" size={18} />
        {microphone ? 'Микрофон' : 'Выход'}
      </dt>
      <dd>
        {value ? (value.muted ? 'Mute включён' : 'Mute выключен') + ' · ' + value.volume + '%' : 'Нет данных'}
      </dd>
    </div>
  );
}

export function AudioStatusPanel(props: PageProps & { stationId: string; observation: Observation; online: boolean }) {
  const path = '/agents/' + encodeURIComponent(props.stationId) + '/audio-status';
  const r = useResource<Status>(props.stationId ? path : null, props, 20000),
    s = r.data;
  const [busy, setBusy] = useState(false),
    [error, setError] = useState('');
  async function change(enabled: boolean) {
    if (
      busy ||
      !props.stationId ||
      !(await askConfirm(
        enabled
          ? 'Включить мониторинг Mute и громкости? Аудио не записывается.'
          : 'Отключить мониторинг и удалить последний отчёт?',
      ))
    )
      return;
    setBusy(true);
    setError('');
    try {
      await writeAdmin(path, props.session, { enabled, confirmed: true });
      r.refresh();
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) props.onExpire();
      else setError(messageOf(e));
    } finally {
      setBusy(false);
    }
  }
  const status = r.error
    ? 'Нет связи с сервером'
    : !s
      ? 'Загрузка…'
      : !s.enabled
        ? 'Мониторинг выключен'
        : s.state === 'observed'
          ? date(s.at)
          : s.state === 'stale'
            ? 'Данные устарели'
            : 'Ожидаем отчёт';
  return (
    <section className="panel audio-status">
      <div className="audio-overview">
        <div>
          <h3>Звук Windows по умолчанию</h3>
          <small>{status}</small>
        </div>
        {s?.enabled && s.state === 'observed' && !r.error && (
          <dl>
            <AudioReading value={s.output} />
            <AudioReading microphone value={s.microphone} />
          </dl>
        )}
        {s && (
          <label className="audio-setting">
            Мониторинг Mute
            <FeatureSwitch
              label="Мониторинг Mute"
              checked={s.enabled}
              disabled={busy || r.loading}
              onChange={(enabled) => void change(enabled)}
            />
          </label>
        )}
      </div>
      <HeadsetCheck key={props.stationId} observation={props.observation} online={props.online} />
      {(error || r.error) && <p role="alert">{error || r.error}</p>}
    </section>
  );
}
