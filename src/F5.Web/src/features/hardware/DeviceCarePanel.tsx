import { useResource, type PageProps, useFleet } from '../../shared/hooks/useResource';
import { type Station } from '../../shared/stations/types';
import { timing } from '../../config/runtime';
import { CheckCircle2, CircleHelp, TriangleAlert, Mouse, Keyboard, Activity } from 'lucide-react';
import { askConfirm } from '../../shared/ui/ActionDialog';
import { ActionLink } from '../../shared/ui/PanelCard';
import { PeripheralInstrument } from './peripherals/PeripheralInstrument';
import './peripherals/device-care.css';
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
type TransitionMetric={control:string;presses:number;releases:number;rapid:number;holdDrops:number;rapidMinutes:number;holdDropMinutes:number};
type TransitionCoverage={samples:number;coveredMilliseconds:number;minutes:number;latest:number};
type Review={control:string;evidence:number;reviewedAt:number;outcome:string};
interface StationUse {
  id: string;
  name: string;
  enabled: boolean;
  samples: number;
  controls: Metric[];
  alerts: Alert[];
  transitionEnabled?:boolean;
  transitionCoverage?:TransitionCoverage|null;
  transitions?:TransitionMetric[];
  reviews?:Review[];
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
  'keyboard-group': 'Группа служебных клавиш',
};
function label(control: string) {
  const key = control.replace(/^(test-|transition-)/, '');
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
  const scope=props.stationId?stations.filter(s=>s.id===props.stationId):stations;
  const reviews=scope.flatMap(s=>(s.reviews??[]).map(r=>({...r,station:s}))).sort((a,b)=>b.reviewedAt-a.reviewedAt).slice(0,10);
  const visibleData=!!report.data&&!report.error;
  const selectedCoverage=visibleData&&pc?.transitionEnabled?pc.transitionCoverage:null;
  const metrics=pc?.transitionEnabled&&selectedCoverage?pc.transitions??[]:[];
  const selectedAlerts=pc?.alerts??[];
  const groupMetric=metrics.find(m=>m.control==='keyboard-group');
  async function checked(a:Alert&{station:StationUse}){
    if(busy||report.error)return;
    if(await askConfirm('Вы лично проверили '+label(a.control)+' на '+a.station.name+' и не обнаружили неисправности? Сохранится дата вашего осмотра, а новые признаки останутся видимыми.'))
      await change('/agents/'+a.station.id+'/device-care/dismiss',{control:a.control,evidence:a.evidence,checkedOk:true});
  }
  return (
    <section className="panel device-care">
      <div className="section-heading">
        <div>
          <span className="care-eyebrow">F5 · диагностика оборудования</span>
          <h2>Проверка устройств за 24 часа</h2>
          <p className="care-muted">Наблюдения по ПК, признаки для осмотра и подтверждённые проверки оператора. Не привязаны к гостю или паспорту конкретного физического устройства.</p>
        </div>
      </div>
      {report.error || error ? <p role="alert">{error || report.error}</p> : null}
      <div className="care-overview" aria-label="Сводка периферии">
        <div><small>ПК с наблюдениями</small><strong>{visibleData?scope.filter(s=>s.samples>0||s.transitionCoverage).length:'—'}</strong></div>
        <div className="care-warn"><small>Нужно проверить</small><strong>{visibleData?alerts.length:'—'}</strong></div>
        <div className="care-reviewed"><small>Сохранённые осмотры</small><strong>{visibleData?scope.reduce((n,s)=>n+(s.reviews??[]).length,0):'—'}</strong></div>
      </div>
      {!report.data&&!report.error&&<p role="status">Загрузка наблюдений…</p>}
      {visibleData&&(!alerts.length?<p>Предупреждений за сутки нет. Отсутствие признаков не подтверждает исправность.</p>:
      <div className="care-alert-list">
        {alerts.map(a=><article className="care-alert" data-priority={a.priority} key={a.station.id+a.control}>
          <header><strong>{a.station.name} · {label(a.control)}</strong><span className="care-badge attention"><TriangleAlert size={14} aria-hidden="true"/>{a.priority==='urgent'?'Срочно':'Планово'}</span></header>
          <p>{a.reason}</p>
          <time dateTime={new Date(a.evidence).toISOString()}>Последний признак · {new Date(a.evidence).toLocaleString('ru-RU')}</time>
          <div className="care-actions">
            <ActionLink href={'#stations?pc='+encodeURIComponent(a.station.id)+'&view=commands'}>Открыть команды ПК</ActionLink>
            <button type="button" className="secondary" disabled={busy||!!report.error} onClick={()=>void checked(a)}>Проверено, исправно</button>
            <button type="button" className="secondary" disabled={busy||!!report.error} onClick={()=>void change('/agents/'+a.station.id+'/device-care/dismiss',{control:a.control,evidence:a.evidence})}>Снять предупреждение</button>
          </div>
          <small className="care-muted">В командах выберите «Локальная диагностика периферии». Снятие без проверки не означает исправность.</small>
        </article>)}
      </div>)}
      {visibleData&&reviews.length>0&&<div className="care-review" aria-label="История подтверждённых осмотров">
        <h3>Последние осмотры</h3>
        {reviews.map(r=><article key={r.station.id+r.control+r.evidence}>
          <span><CheckCircle2 size={16} aria-hidden="true"/> {r.station.name} · {label(r.control)}</span>
          <span className="care-badge checked">Оператор проверил, замечаний не выявил</span>
          <time dateTime={new Date(r.reviewedAt).toISOString()}>{new Date(r.reviewedAt).toLocaleString('ru-RU')}</time>
        </article>)}
      </div>}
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
      <details className="care-settings">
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
            <label>
              <input type="checkbox" checked={pc.transitionEnabled===true} disabled={busy||report.loading||!pc.enabled||!available(pc.id)||!!report.error}
                onChange={async e=>{const enabled=e.target.checked;if(enabled&&!(await askConfirm('Включить частые выборочные замеры только в поддерживаемых играх на этом ПК? Убедитесь, что гости уведомлены; текста и истории ввода нет.')))return;void change('/agents/'+pc.id+'/device-use',{enabled:true,transitions:enabled});}}/>
              Частые наблюдения переходов кнопок (отдельное разрешение)
            </label>
            <div className="care-coverage">
              <strong><Activity size={16} aria-hidden="true"/> Выборочные наблюдения переходов</strong>
              <p className="care-muted">Замер примерно раз в 25 мс. Это наблюдаемые переходы, а не аппаратные клики: короткие события могут быть пропущены. Суммы по станции за 24 часа, без привязки к конкретному гостю или физическому свитчу.</p>
              {selectedCoverage?<>
                <div className="care-badge">{selectedCoverage.samples.toLocaleString('ru-RU')} замеров · {number(selectedCoverage.coveredMilliseconds/60000)} мин. непрерывного покрытия</div>
                <small className="care-muted">Последняя завершённая минута · {new Date(selectedCoverage.latest).toLocaleString('ru-RU')} · {Date.now()-selectedCoverage.latest>180000?'исторические данные':'недавняя выборка'}</small>
              </>:<span className="care-badge"><CircleHelp size={14} aria-hidden="true"/>{report.error?'Не удалось обновить наблюдения':pc.transitionEnabled?'Пока нет данных (возможен старый Agent)':'Частые наблюдения отключены'}</span>}
              <div className="care-devices">
                <article className="care-device">
                  <PeripheralInstrument kind="mouse"/><h3><Mouse size={18} aria-hidden="true"/> Кнопки мыши</h3>
                  <span className={'care-badge '+(selectedAlerts.some(a=>a.control.startsWith('transition-mouse-'))?'attention':'')}>{selectedAlerts.some(a=>a.control.startsWith('transition-mouse-'))?'Нужна проверка':selectedCoverage?'Идут наблюдения':'Нет данных'}</span>
                  <dl>{['mouse-left','mouse-right','mouse-middle','mouse-side1','mouse-side2'].map(key=>{
                    const metric=metrics.find(m=>m.control===key);
                    return <div key={key}><dt>{label(key)}</dt><dd>{metric?metric.presses+' ↓ / '+metric.releases+' ↑ · '+metric.rapid+' повт. / '+metric.holdDrops+' срыв.':'—'}</dd></div>;
                  })}</dl>
                  <p className="care-muted">↓ наблюдаемое нажатие, ↑ отпускание; повт. / срыв. — кандидаты, не подтверждённые дефекты.</p>
                </article>
                <article className="care-device">
                  <PeripheralInstrument kind="keyboard"/><h3><Keyboard size={18} aria-hidden="true"/> Клавиатура</h3>
                  <span className={'care-badge '+(selectedAlerts.some(a=>a.control==='transition-keyboard-group')?'attention':'')}>{selectedAlerts.some(a=>a.control==='transition-keyboard-group')?'Нужна проверка':selectedCoverage?'Идут наблюдения':'Нет данных'}</span>
                  <p>Только общая группа: пробел, Shift, Ctrl, Esc, Tab; без распределения частых переходов по отдельным клавишам.</p>
                  <dl><div><dt>Нажато / отпущено</dt><dd>{groupMetric?groupMetric.presses+' / '+groupMetric.releases:'—'}</dd></div><div><dt>Кандидаты повторов</dt><dd>{groupMetric?.rapid??'—'}</dd></div><div><dt>Кандидаты срыва</dt><dd>{groupMetric?.holdDrops??'—'}</dd></div></dl>
                </article>
                <article className="care-device"><PeripheralInstrument kind="wheel"/><h3>Колесо</h3><span className="care-badge"><CircleHelp size={14} aria-hidden="true"/> Только локально</span><p>Фоновая прокрутка не отслеживается. В Agent есть намеренный тест движения вверх/вниз, обратных событий и удержания кнопки.</p><ActionLink href={'#stations?pc='+encodeURIComponent(pc.id)+'&view=commands'}>Открыть команды диагностики</ActionLink></article>
              </div>
            </div>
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
