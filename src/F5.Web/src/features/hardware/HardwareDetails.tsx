import {
  Activity,
  AppWindow,
  CircuitBoard,
  Cpu,
  Database,
  Gauge,
  Gpu,
  HardDrive,
  MemoryStick,
  Monitor,
  Network,
  PlugZap,
  ScanLine,
  Thermometer,
  type LucideIcon,
} from 'lucide-react';
import type { ReactNode } from 'react';
import { DataTable } from '../../shared/ui/DataTable';
import { Trend, bytes, date, number } from '../../shared/stations/TelemetryUi';
import type { Hardware, Sample } from './HardwarePanel';
import { diskWear } from './readings';
import './hardware-details.css';

type HardwareProps = { hardware: Hardware };
type SampleProps = { sample: Sample };

function Heading({ icon: Icon, title, children }: { icon: LucideIcon; title: string; children?: ReactNode }) {
  return (
    <header className="hw-heading">
      <h3>
        <Icon size={18} aria-hidden />
        {title}
      </h3>
      {children}
    </header>
  );
}

function Status({ tone, children }: { tone?: 'ok' | 'attention' | 'urgent'; children: ReactNode }) {
  return (
    <span className="monitor-status" data-tone={tone}>
      {children}
    </span>
  );
}

const hours = (seconds?: number | null) =>
  seconds == null
    ? '—'
    : seconds > 0 && seconds < 3600
      ? number(seconds / 60, ' мин')
      : number(seconds / 3600, ' ч');

function ThermalHistory({ report }: { report: NonNullable<Hardware['maintenance']> }) {
  const { days, signals } = report;
  const coverage = { 'maintenance-cpu-heat-coverage': 'CPU', 'maintenance-gpu-heat-coverage': 'GPU' };
  const waiting = signals.flatMap((x) =>
    x.code === 'maintenance-cpu-heat-coverage' || x.code === 'maintenance-gpu-heat-coverage'
      ? [coverage[x.code]]
      : [],
  );
  const alerts = signals.filter((x) => !Object.hasOwn(coverage, x.code));
  const measured = days.some((x) => x.cpuTemperature != null || x.gpuTemperature != null);
  return (
    <>
      {alerts.map((x, i) => (
        <details className="hw-alert" key={x.code + i}>
          <summary>
            <Status
              tone={x.severity === 'error' ? 'urgent' : x.severity === 'warning' ? 'attention' : undefined}
            >
              {x.severity === 'error' ? 'Срочно' : x.severity === 'warning' ? 'Проверить' : 'Сведения'}
            </Status>
            {x.evidence}
          </summary>
          <p>{x.action}</p>
          <small>{date(x.at)}</small>
        </details>
      ))}
      {waiting.length > 0 && (
        <div className="hw-notice">
          <Status>Сбор данных</Status>
          <span>{waiting.join(' и ')} · мало дней для сравнения температур</span>
        </div>
      )}
      {!signals.length && <Status>Предупреждений нет</Status>}
      {measured && (
        <Trend
          title="Средняя температура при нагрузке от 80%, °C"
          points={days}
          compact
          daily
          gapMs={86400001}
          series={[
            { label: 'CPU', read: (x) => x.cpuTemperature },
            { label: 'GPU', read: (x) => x.gpuTemperature },
          ]}
        />
      )}
      {days.length > 0 && (
        <details className="hw-expand">
          <summary>Замеры по дням · {days.length}</summary>
          <DataTable listOnly columns={['Дата UTC', 'CPU, °C / замеры', 'GPU, °C / замеры']}>
            {days
              .slice()
              .reverse()
              .map((x) => (
                <tr key={x.at}>
                  <td>{x.at.slice(0, 10)}</td>
                  <td>
                    {number(x.cpuTemperature)} / {number(x.cpuSamples)}
                  </td>
                  <td>
                    {number(x.gpuTemperature)} / {number(x.gpuSamples)}
                  </td>
                </tr>
              ))}
          </DataTable>
        </details>
      )}
    </>
  );
}

function CollectionNotices({ items }: { items: string[] }) {
  if (!items.length) return null;
  const notices = new Map([
    [
      'CPU temperature: compatible sensor unavailable',
      'Температура CPU недоступна. Совместимый датчик не найден.',
    ],
    ['Detailed inventory refresh pending', 'Ожидаем обновления состава ПК.'],
    ['Physical disks: Storage provider unavailable', 'Windows не передала состояние накопителей.'],
    ['Volumes: CIM unavailable', 'Windows не передала сведения о томах.'],
    ['NVIDIA SMI: unavailable', 'Нет связи с NVIDIA SMI.'],
    ['NVIDIA SMI: no readings', 'Нет показаний NVIDIA SMI.'],
    ['NVIDIA SMI: not installed', 'NVIDIA SMI не установлена.'],
  ]);
  return (
    <details className="hw-expand">
      <summary>Недоступные данные · {items.length}</summary>
      {items.map((item, i) => (
        <small key={i}>{notices.get(item) || item}</small>
      ))}
    </details>
  );
}

export function Diagnostics({ hardware: { health, maintenance, usage, latest } }: HardwareProps) {
  const factors = health?.factors || [];
  const sample = latest?.sample;
  const measured = new Map([
    ['cpu-temp', number(sample?.cpuTemperature, ' °C')],
    ['gpu-temp', sample?.gpus?.map((x) => number(x.temperature, ' °C')).join(' / ')],
    ['wear', sample && diskReadings(sample).map(({metric, part}) => wearLabel(metric?.wear, part?.bus)).join(' / ')],
    ['ram', bytes(sample?.ramFree)],
  ]);
  return (
    <div className="hw-stack hw-diagnostics">
      <div className="hw-pair">
        <div className="hw-stack">
          <section className="panel hw-panel">
            <Heading title="Профилактическая диагностика" icon={Thermometer}>
              {maintenance && <small>{date(maintenance.evaluatedAt)}</small>}
            </Heading>
            {maintenance ? <ThermalHistory report={maintenance} /> : <small>Ожидаем первые измерения</small>}
            <CollectionNotices items={sample?.warnings || []} />
          </section>
          <section className="panel hw-panel">
            <Heading title="Нагрузка и наработка" icon={Activity}>
              {usage && <small>{number(usage.observations)} замеров</small>}
            </Heading>
            {usage ? (
              <>
                <dl className="hw-stats">
                  <div>
                    <dt>Время наблюдения</dt>
                    <dd>{hours(usage.observedSeconds)}</dd>
                  </div>
                  <div>
                    <dt>После перезагрузки</dt>
                    <dd>{hours(usage.lastUptimeSeconds)}</dd>
                  </div>
                </dl>
                <DataTable listOnly columns={['Узел', 'Нагрузка ≥ 80%', 'Измерено', 'Пик']}>
                  <tr>
                    <td>CPU</td>
                    <td>{hours(usage.cpuHighSeconds)}</td>
                    <td>{hours(usage.cpuMeasuredSeconds)}</td>
                    <td>{number(usage.cpuPeakTemperature, ' °C')}</td>
                  </tr>
                  <tr>
                    <td>GPU</td>
                    <td>{hours(usage.gpuHighSeconds)}</td>
                    <td>{hours(usage.gpuMeasuredSeconds)}</td>
                    <td>{number(usage.gpuPeakTemperature, ' °C')}</td>
                  </tr>
                </DataTable>
                <small>
                  {date(usage.firstAt)} — {date(usage.lastAt)}
                </small>
              </>
            ) : (
              <small>Пока нет замеров</small>
            )}
          </section>
        </div>
        <section className="panel hw-panel hw-factors">
          <Heading title="Факторы состояния" icon={Gauge}>
            {health && (
              <Status
                tone={
                  health.state === 'poor'
                    ? 'urgent'
                    : health.state === 'attention'
                      ? 'attention'
                      : health.state === 'good'
                        ? 'ok'
                        : undefined
                }
              >
                {health.score != null ? 'Индекс ' + number(health.score, '%') : 'Мало данных'}
              </Status>
            )}
          </Heading>
          {factors.length ? (
            <DataTable listOnly columns={['Проверка', 'Оценка', 'Полнота']}>
              {factors.map((f) => (
                <tr key={f.key}>
                  <td>
                    {f.detail ? (
                      <details>
                        <summary>
                          {f.label}
                          {f.score != null && measured.has(f.key) && <b>{measured.get(f.key)}</b>}
                        </summary>
                        <small>{f.detail}</small>
                      </details>
                    ) : (
                      f.label
                    )}
                  </td>
                  <td>
                    <b data-concern={f.score != null && f.score < 85}>{number(f.score, '%')}</b>
                  </td>
                  <td>{number(f.coverage, '%')}</td>
                </tr>
              ))}
            </DataTable>
          ) : (
            <small>Нет диагностических данных</small>
          )}
        </section>
      </div>
    </div>
  );
}

function Spec({
  icon: Icon,
  label,
  children,
  extra,
}: {
  icon: LucideIcon;
  label: string;
  children: ReactNode;
  extra?: ReactNode;
}) {
  return (
    <div>
      <dt>
        <Icon size={16} aria-hidden />
        {label}
      </dt>
      <dd>
        {children || '—'}
        {extra && <small>{extra}</small>}
      </dd>
    </div>
  );
}

// Windows reports names and hardware identifiers in separate inventories. Match only a unique pair.
function pairByModel<T, U>(
  items: T[],
  metrics: U[],
  modelOf: (item: T) => string,
  nameOf: (metric: U) => string,
) {
  const name = (v: string) => v.trim().toLowerCase();
  const paired = new Set<U>();
  const rows: { model: string; part?: T; metric?: U }[] = items.map((part) => {
    const model = modelOf(part),
      key = name(model);
    const hits = metrics.filter((x) => name(nameOf(x)) === key);
    const metric =
      key && hits.length === 1 && items.filter((x) => name(modelOf(x)) === key).length === 1
        ? hits[0]
        : undefined;
    if (metric) paired.add(metric);
    return { model, part, metric };
  });
  for (const metric of metrics) if (!paired.has(metric)) rows.push({ model: nameOf(metric), metric });
  return rows;
}

export function Components({ sample: s }: SampleProps) {
  const cpus = s.parts?.processors || [],
    memory = s.parts?.memory || [];
  const adapters = pairByModel(
    s.parts?.network || [],
    s.wiredAdapters || [],
    (x) => x.model,
    (x) => x.name,
  );
  const stale = !s.detailedAt || Date.now() - Date.parse(s.detailedAt) > 900000;
  const lms = {
    running: 'Запущена',
    stopped: 'Остановлена',
    'not-detected': 'Не найдена',
    other: 'Другое состояние',
    unknown: '—',
  };
  const mei = s.manageability?.meiDetected;
  return (
    <div className="hw-stack hw-components">
      <div className="hw-pair">
        <section className="panel hw-panel">
          <Heading icon={Cpu} title="Система">
            {s.detailedAt && (
              <small>
                {stale ? 'Старый снимок · ' : ''}
                {date(s.detailedAt)}
              </small>
            )}
          </Heading>
          <dl className="hw-spec">
            {cpus.length ? (
              cpus.map((x, i) => (
                <Spec
                  key={i}
                  label="Процессор"
                  icon={Cpu}
                  extra={'Ядра ' + number(x.cores) + ' · Потоки ' + number(x.threads)}
                >
                  {x.model}
                </Spec>
              ))
            ) : (
              <Spec label="Процессор" icon={Cpu}>
                {s.cpu}
              </Spec>
            )}
            {s.gpus?.length ? (
              s.gpus.map((x, i) => (
                <Spec
                  key={i}
                  label="Видеокарта"
                  icon={Gpu}
                  extra={
                    <>
                      Драйвер {x.driver || '—'} · Видеопамять {number(x.usedMiB)} /{' '}
                      {number(x.totalMiB, ' МиБ')}
                    </>
                  }
                >
                  {x.name}
                </Spec>
              ))
            ) : (
              <Spec label="Видеокарта" icon={Gpu}>
                —
              </Spec>
            )}
            <Spec label="Плата" icon={CircuitBoard} extra={'BIOS ' + (s.bios || '—')}>
              {s.board}
            </Spec>
            <Spec label="ОС" icon={AppWindow}>
              {s.windows}
            </Spec>
            <Spec label="Питание" icon={PlugZap}>
              {s.configuration?.powerSchemeName || s.configuration?.powerScheme}
            </Spec>
          </dl>
        </section>
        <div className="hw-stack">
          <section className="panel hw-panel">
            <Heading icon={MemoryStick} title="Оперативная память">
              <b>
                {bytes(
                  memory.length && memory.every((x) => x.capacity != null)
                    ? memory.reduce((total, x) => total + (x.capacity || 0), 0)
                    : s.ramTotal,
                )}
              </b>
            </Heading>
            {memory.length ? (
              <DataTable listOnly columns={['Модуль', 'Объём', 'Скорость']}>
                {memory.map((x, i) => (
                  <tr key={i}>
                    <td>
                      {[x.manufacturer, x.partNumber].filter(Boolean).join(' ') || '—'}
                      <small>{x.slot || 'Слот неизвестен'}</small>
                    </td>
                    <td>{bytes(x.capacity)}</td>
                    <td>{number(x.configuredSpeed, ' MT/s')}</td>
                  </tr>
                ))}
              </DataTable>
            ) : (
              <small>Модули не определены</small>
            )}
          </section>
          <section className="panel hw-panel">
            <Heading title="Сетевые адаптеры" icon={Network} />
            {adapters.length ? (
              <DataTable listOnly columns={['Модель', 'MAC-адрес']}>
                {adapters.map((x, i) => (
                  <tr key={i}>
                    <td>{x.model}</td>
                    <td>{x.metric?.mac || '—'}</td>
                  </tr>
                ))}
              </DataTable>
            ) : (
              <small>Адаптеры не определены</small>
            )}
            <details className="hw-expand">
              <summary>Wake-on-LAN и Intel AMT</summary>
              <dl className="hw-facts">
                <div>
                  <dt>Intel MEI</dt>
                  <dd>{mei == null ? '—' : mei ? 'Обнаружен' : 'Не обнаружен'}</dd>
                </div>
                <div>
                  <dt>Служба LMS</dt>
                  <dd>{lms[s.manageability?.lmsState || 'unknown'] || '—'}</dd>
                </div>
              </dl>
              <small>
                Для пробуждения проверьте Ethernet и UEFI. Наличие MAC или Intel MEI не подтверждает поддержку
                WoL или активацию AMT.
              </small>
            </details>
          </section>
        </div>
      </div>
    </div>
  );
}

function DiskStatus({ status }: { status?: string }) {
  switch (status?.toLowerCase()) {
    case 'healthy':
      return <Status tone="ok">В норме</Status>;
    case 'unhealthy':
      return <Status tone="urgent">Ошибка</Status>;
    case 'warning':
      return <Status tone="attention">Проверить</Status>;
    case 'unknown':
      return <Status>Неизвестно</Status>;
    default:
      return status || '—';
  }
}
function wearLabel(wear?: number | null, bus?: string | null) {
  const value = diskWear(wear, bus);
  return value == null ? 'Нет данных' : number(value, '%');
}

function diskReadings(s: Sample) {
  return pairByModel(
    s.parts?.storage || [],
    s.disks || [],
    (x) => x.model,
    (x) => x.name,
  );
}

export function Storage({ sample: s }: SampleProps) {
  const devices = diskReadings(s);
  const volumes = s.volumes || [];
  const warnings = (s.warnings || []).filter((w) =>
    /^(Volumes:|Physical disks:|Detailed inventory refresh pending)/i.test(w),
  );
  return (
    <div className="hw-stack hw-storage">
      <section className="panel hw-panel">
        <Heading icon={Database} title="Тома Windows">
          <small>Занятое место</small>
        </Heading>
        {volumes.length ? (
          <div className="hw-volumes">
            {volumes.map((v, i) => {
              const valid = v.total > 0 && v.free >= 0 && v.free <= v.total;
              const used = valid ? (100 * (v.total - v.free)) / v.total : 0;
              const tone =
                v.free < 5 * 1024 ** 3 || used > 97
                  ? 'urgent'
                  : v.free < 10 * 1024 ** 3 || used > 90
                    ? 'attention'
                    : 'ok';
              return (
                <article className="hw-volume" key={i} data-tone={valid ? tone : undefined}>
                  <div>
                    <b>{v.name}</b>
                    <strong>{valid ? number(used, '%') : '—'}</strong>
                  </div>
                  {valid && <progress value={used} max={100} aria-label={'Занято на ' + v.name} />}
                  <span>
                    Свободно <b>{valid ? bytes(v.free) : '—'}</b> из {bytes(v.total)}
                  </span>
                </article>
              );
            })}
          </div>
        ) : (
          <small>Нет данных о томах</small>
        )}
      </section>
      <section className="panel hw-panel hw-disks">
        <Heading icon={HardDrive} title="Накопители">
          <small>{date(s.detailedAt)}</small>
        </Heading>
        {devices.length ? (
          <DataTable
            listOnly
            columns={['Модель', 'Ёмкость', 'Состояние', 'Температура', 'Износ', 'Наработка']}
          >
            {devices.map(({ model, part, metric }, i) => (
              <tr key={i}>
                <td>
                  {model}
                  {part && <small>{[part.bus, part.media].filter(Boolean).join(' · ')}</small>}
                </td>
                <td data-field="Ёмкость">{bytes(part?.capacity)}</td>
                <td data-field="Состояние">
                  <DiskStatus status={metric?.health} />
                </td>
                <td data-field="Температура">{number(metric?.temperature, ' °C')}</td>
                <td data-field="Износ">{wearLabel(metric?.wear, part?.bus)}</td>
                <td data-field="Наработка">{number(metric?.powerOnHours, ' ч')}</td>
              </tr>
            ))}
          </DataTable>
        ) : (
          <small>Нет данных о накопителях</small>
        )}
        <small>
          Износ сообщает Windows (Get-StorageReliabilityCounter). Для виртуальных дисков, iSCSI
          и неизвестной шины нулевой износ не подтверждён и показан как «Нет данных».
        </small>
        <CollectionNotices items={warnings} />
      </section>
    </div>
  );
}

const labels: Record<string, string> = {
  cpu: 'Процессор',
  gpu: 'Видеокарта',
  ram: 'Оперативная память',
  board: 'Плата',
  disk: 'Накопители',
};
const classes: Record<string, string> = {
  mouse: 'Мышь',
  keyboard: 'Клавиатура',
  monitor: 'Монитор',
  display: 'Видео',
  audioendpoint: 'Аудио',
  media: 'Мультимедиа',
  hidclass: 'Устройства ввода',
};
function BaselineStatus({ state }: { state?: string }) {
  if (state === 'changed') return <Status tone="attention">Есть отличия</Status>;
  if (state === 'match') return <Status tone="ok">Совпадает</Status>;
  return <Status>{state === 'unknown' ? 'Перепроверка' : 'Нет эталона'}</Status>;
}

function Baseline({ hardware: { componentBaseline: base, peripheralBaseline: peripheral } }: HardwareProps) {
  const categories = base?.categories || [];
  const changes = [
    ...(peripheral?.missing || []).map((x) => ({ ...x, added: false })),
    ...(peripheral?.added || []).map((x) => ({ ...x, added: true })),
  ];
  const group = (key: string, items: string[]) =>
    items.map((x) => (key === 'ram' && /^\d+$/.test(x) ? bytes(Number(x)) : x)).join(', ') || '—';
  return (
    <section className="panel hw-panel hw-baseline">
      <Heading title="Сравнение с эталоном" icon={ScanLine} />
      <div className="hw-label">
        <strong>Комплектующие</strong>
        <BaselineStatus state={base?.state} />
      </div>
      {categories.length > 0 && (
        <details className="hw-expand" open={base?.state === 'changed'}>
          <summary>
            Состав ПК · {categories.filter((x) => x.state === 'match').length} из {categories.length}{' '}
            совпадают
          </summary>
          <DataTable listOnly columns={['Узел', 'Эталон', 'Сейчас']}>
            {categories.map((x) => (
              <tr key={x.key}>
                <td>{labels[x.key] || x.key}</td>
                <td>{group(x.key, x.expected)}</td>
                <td>
                  {x.state === 'match' ? (
                    <BaselineStatus state={x.state} />
                  ) : x.state === 'changed' ? (
                    <b data-concern>{group(x.key, x.current)}</b>
                  ) : (
                    'Нет данных'
                  )}
                </td>
              </tr>
            ))}
          </DataTable>
        </details>
      )}
      <div className="hw-label">
        <strong>Периферия</strong>
        <BaselineStatus state={peripheral?.state} />
      </div>
      {changes.length > 0 && (
        <DataTable listOnly columns={['Модель', 'Изменение']}>
          {changes.map((x, i) => (
            <tr key={i}>
              <td>
                {x.name}
                <small>{classes[x.class.toLowerCase()] || x.class}</small>
              </td>
              <td>
                <Status tone={x.added ? 'ok' : 'attention'}>
                  {x.added ? 'Добавлено' : 'Нет в последней описи'}
                </Status>
              </td>
            </tr>
          ))}
        </DataTable>
      )}
      <small>
        Сравниваем две описи Windows. После смены порта или драйвера название устройства может измениться.
        Текущее состояние смотрите в разделе «Подключение устройств».
      </small>
    </section>
  );
}

export function Peripherals({ hardware }: HardwareProps) {
  const inv = hardware.inventory,
    sample = hardware.latest?.sample;
  const devices = inv?.devices || [];
  return (
    <div className="hw-stack hw-peripherals">
      <div className="hw-pair">
        <section className="panel hw-panel">
          <Heading icon={Monitor} title="Устройства Windows">
            {inv && (
              <small>
                {inv.online ? 'В сети' : 'Нет связи'} · {date(inv.at)}
              </small>
            )}
          </Heading>
          {inv?.error && <p role="alert">{inv.error}</p>}
          {inv?.displays?.map((x, i) => (
            <div key={i} className="hw-label">
              <strong>
                {x.name}
                {x.primary && <small> · основной</small>}
              </strong>
              <span>
                {x.width} × {x.height} · {number(x.hertz, ' Гц')}
              </span>
            </div>
          ))}
          {sample?.monitors?.map((x, i) => (
            <div key={i} className="hw-label">
              <strong>{x.model}</strong>
              <small>EDID · {x.code}</small>
            </div>
          ))}
          {devices.length ? (
            <DataTable listOnly columns={['Модель', 'Тип', 'Состояние']}>
              {devices.map((x, i) => (
                <tr key={i}>
                  <td>{x.name}</td>
                  <td>{classes[x.class.toLowerCase()] || x.class}</td>
                  <td>
                    <Status
                      tone={
                        x.status?.toLowerCase() === 'ok'
                          ? 'ok'
                          : /error|degraded/i.test(x.status || '')
                            ? 'urgent'
                            : undefined
                      }
                    >
                      {x.status || '—'}
                    </Status>
                  </td>
                </tr>
              ))}
            </DataTable>
          ) : (
            !inv?.error && <small>Нет данных об устройствах</small>
          )}
        </section>
        <Baseline hardware={hardware} />
      </div>
    </div>
  );
}
