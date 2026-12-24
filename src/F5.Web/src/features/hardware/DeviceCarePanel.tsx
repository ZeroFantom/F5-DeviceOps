import { useResource, type PageProps, useFleet } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { timing } from '../../config/runtime';
import { Keyboard } from 'lucide-react';
import { DataTable } from '../../shared/ui/DataTable';
import { useState } from 'react';
import { writeAdmin, ApiError, messageOf } from '../../shared/api/api';
import { number, StationSelect } from '../../shared/stations/TelemetryUi';
import { peripheralLabels } from './peripherals/PeripheralFindings';

type Alert = { control: string; priority: 'urgent' | 'planned'; reason: string; evidence: number };
type Metric = {
  control: string;
  observations: number;
  down: number;
  affectedMinutes: number;
  episodes?: number;
  longestMinutes?: number;
};
interface StationUse {
  id: string;
  name: string;
  enabled: boolean;
  samples: number;
  controls: Metric[];
  alerts: Alert[];
}
const labels: Record<string, string> = {
  ...peripheralLabels,
  'mouse-left': 'Левая кнопка мыши',
  'mouse-right': 'Правая кнопка мыши',
  'mouse-middle': 'Средняя кнопка мыши',
  'mouse-side1': 'Боковая кнопка 1',
  'mouse-side2': 'Боковая кнопка 2',
  'key-space': 'Пробел',
  'key-shift': 'Shift',
  'key-ctrl': 'Ctrl',
  'key-esc': 'Esc',
  'key-tab': 'Tab',
  mic: 'Микрофон',
  microphone: 'Микрофон',
  peripheral: 'Периферия',
};
function label(control: string) {
  const key = control.replace(/^test-/, '');
  return labels[key] ?? (key.startsWith('pnp-') ? 'Устройство Windows' : key);
}
export function DeviceCarePanel(props: PageProps & { stationId?: string }) {
  const fleet = useFleet<Station>(props, 10000);
  const available = (id: string) => !fleet.error && fleet.data?.some((s) => s.id === id && s.online);
  const report = useResource<StationUse[]>('/device-care', props, timing.poll.fleet);
  const [selected, setSelected] = useState(''),
    [busy, setBusy] = useState(false),
    [error, setError] = useState('');
  const stations = report.data ?? [],
    id = props.stationId || selected;
  const pc = stations.find((s) => s.id === id);
  const alerts = (props.stationId ? stations.filter((s) => s.id === props.stationId) : stations)
    .flatMap((s) => s.alerts.map((a) => ({ ...a, station: s })))
    .sort(
      (a, b) => Number(b.priority === 'urgent') - Number(a.priority === 'urgent') || b.evidence - a.evidence,
    );
  async function change(path: string, body: unknown) {
    if (busy) return;
    setBusy(true);
    setError('');
    try {
      await writeAdmin(path, props.session, body);
      report.refresh();
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) props.onExpire();
      else
        setError(
          e instanceof ApiError && e.status === 409
            ? 'Поступили новые данные. Проверьте обновлённое предупреждение.'
            : messageOf(e),
        );
      report.refresh();
    } finally {
      setBusy(false);
    }
  }
  return (
    <section className="panel">
      <div className="section-heading">
        <div>
          <h2>Проверка устройств за 24 часа</h2>
        </div>
      </div>
      {report.error || error ? <p role="alert">{error || report.error}</p> : null}
      {report.data &&
        (!alerts.length ? (
          <p>Предупреждений за сутки нет.</p>
        ) : (
          <DataTable listOnly columns={['Приоритет', 'Станция', 'Что проверить', 'Последний признак', '']}>
            {alerts.map((a) => (
              <tr key={a.station.id + a.control}>
                <td>
                  <strong>{a.priority === 'urgent' ? 'Срочно' : 'Планово'}</strong>
                </td>
                <td>{a.station.name}</td>
                <td>
                  {a.control.startsWith('key-') ? (
                    <span className="care-key">
                      <Keyboard size={16} />
                      Клавиша <kbd>{label(a.control)}</kbd>
                    </span>
                  ) : (
                    <strong>{label(a.control)}</strong>
                  )}
                  <p>{a.reason}</p>
                </td>
                <td>{new Date(a.evidence).toLocaleString('ru-RU')}</td>
                <td>
                  <button
                    type="button"
                    className="secondary"
                    disabled={busy}
                    onClick={() =>
                      void change('/agents/' + a.station.id + '/device-care/dismiss', {
                        control: a.control,
                        evidence: a.evidence,
                      })
                    }
                  >
                    Снять предупреждение
                  </button>
                </td>
              </tr>
            ))}
          </DataTable>
        ))}
      <details>
        <summary>Как оцениваем залипание клавиш</summary>
        <p>
          Проверяем пробел, Shift, Ctrl, Esc и Tab. Учитываем минуты минимум с 10 замерами. Клавиша должна
          быть нажата при каждом замере 3 минуты подряд, для Shift и Ctrl — 5 минут.
        </p>
        <p>
          Для рекомендации нужны 3 эпизода с перерывами от 15 минут. В остальные 20 и более минут клавиша
          должна быть нажата реже половины замеров. Отдельный случай — клавиша не отпускалась по данным всех
          замеров за 30 и более полных минут в разных эпизодах.
        </p>
        <p>
          Это оценка по минутным суммам. Долгое удержание в игре может выглядеть как неисправность. Проверьте
          клавишу в локальном тесте.
        </p>
      </details>
      <details>
        <summary>Наблюдения и настройки по ПК</summary>
        {!props.stationId && (
          <StationSelect
            label="Станция наблюдения"
            value={id}
            onChange={setSelected}
            stations={(fleet.data ?? []).filter((s) => stations.some((row) => row.id === s.id))}
            available={(s) => !fleet.error && s.online}
          />
        )}
        {pc && (
          <>
            <p>
              {pc.name} · игровое время с наблюдениями ≈ {number(pc.samples / 12)} мин.
            </p>
            <label>
              <input
                type="checkbox"
                checked={pc.enabled}
                disabled={busy || report.loading || !available(pc.id) || !!report.error}
                onChange={(e) =>
                  void change('/agents/' + pc.id + '/device-use', { enabled: e.target.checked })
                }
              />{' '}
              Считать использование в играх на этой станции
            </label>
            <p>
              Раз в пять секунд Agent проверяет фиксированные кнопки мыши и служебные клавиши в поддерживаемых
              играх. Для микрофона проверяется доступность входа. На сервер поступают только минутные суммы.
              Отключение удаляет собранные показатели станции.
            </p>
            {pc.controls.length > 0 && (
              <DataTable listOnly columns={['Устройство или клавиша', 'Что наблюдалось']}>
                {pc.controls.map((m) => (
                  <tr key={m.control}>
                    <td>{label(m.control)}</td>
                    <td>
                      {m.control === 'microphone'
                        ? 'Вход недоступен в ' + m.down + ' из ' + m.observations + ' проверенных минут'
                        : 'Нажато в ' + m.down + ' из ' + m.observations + ' замеров'}
                      {m.control.startsWith('key-') && !!m.episodes && (
                        <small>
                          {' '}
                          · Длительных эпизодов {m.episodes} · до {m.longestMinutes} мин.
                        </small>
                      )}
                    </td>
                  </tr>
                ))}
              </DataTable>
            )}
          </>
        )}
      </details>
    </section>
  );
}
