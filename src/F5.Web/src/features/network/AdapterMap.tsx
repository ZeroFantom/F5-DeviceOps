import { ArrowUpRight, Cable, Router } from 'lucide-react';
import { useState } from 'react';
import { type Traffic, type AdapterFlow, speed } from './TrafficModel';
import { NetworkBadges } from './NetworkBadges';

type Port = AdapterFlow & { pc: Traffic };
function pressure(p: Port) {
  return p.linkMbps && p.downloadMbps != null && p.uploadMbps != null
    ? (Math.max(p.downloadMbps, p.uploadMbps) * 100) / p.linkMbps
    : null;
}
export function AdapterMap({ active, total }: { active: Traffic[]; total: number }) {
  const [chosen, set] = useState('');
  const ports: Port[] = active.flatMap((pc) =>
    (pc.latest?.sample.flows ?? []).map((flow) => ({ ...flow, pc })),
  );
  const gateways = new Map<string, Port[]>();
  for (const p of ports) {
    const key = p.gateway || 'Шлюз не определён';
    const values = gateways.get(key) ?? [];
    values.push(p);
    gateways.set(key, values);
  }
  const route = gateways.has(chosen) ? chosen : [...gateways.keys()][0];
  const links = (gateways.get(route) || []).sort(
    (a, b) =>
      (pressure(b) ?? -1) - (pressure(a) ?? -1) ||
      a.pc.name.localeCompare(b.pc.name, 'ru', { numeric: true }),
  );
  const usable = links.filter((p) => p.downloadMbps != null && p.uploadMbps != null);
  const sum = (key: 'downloadMbps' | 'uploadMbps') =>
    speed(usable.length ? usable.reduce((n, p) => n + p[key]!, 0) : null);
  const covered = new Set(ports.map((p) => p.pc.id));
  return (
    <section className="adapter-map panel">
      <div className="section-heading">
        <h2>Подключения к шлюзам</h2>
        <small>
          Показания с {covered.size} из {total} ПК
        </small>
      </div>
      {!links.length ? (
        <p>
          Нет свежих данных по адаптерам. Для карты нужна обновлённая служба Windows и один адрес IPv4 на
          адаптере.
        </p>
      ) : (
        <div className="adapter-graph">
          <aside>
            {[...gateways.entries()].map(([key, items]) => (
              <button
                type="button"
                className="secondary"
                aria-pressed={key === route}
                key={key}
                onClick={() => set(key)}
              >
                <Router size={23} />
                <span>
                  <b>{key}</b>
                  <small>Подключений · {items.length}</small>
                </span>
              </button>
            ))}
          </aside>
          <div>
            <header>
              <strong>Сумма по адаптерам</strong>
              <span>↓ {sum('downloadMbps')}</span>
              <span>↑ {sum('uploadMbps')}</span>
              <small>
                Замеры · {usable.length} из {links.length}
              </small>
            </header>
            <div className="adapter-branches">
              {links.map((p) => {
                const load = pressure(p),
                  data = p.pc.latest!.sample;
                return (
                  <a
                    key={p.pc.id + p.adapter}
                    className="adapter-branch"
                    href={'#traffic?pc=' + encodeURIComponent(p.pc.id)}
                    data-check={load != null && load >= 85}
                  >
                    <div>
                      <strong>{p.pc.name}</strong>
                      <small>
                        {p.localIp}/{p.prefix} · {p.adapter}
                      </small>
                    </div>
                    <div>
                      <span>↓ {speed(p.downloadMbps)}</span>
                      <small>↑ {speed(p.uploadMbps)}</small>
                    </div>
                    <div>
                      <span>
                        <Cable size={14} /> {speed(p.linkMbps)}
                      </span>
                      {load != null && (
                        <progress
                          value={Math.min(100, load)}
                          max={100}
                          aria-label={'Загрузка канала ' + p.pc.name}
                        />
                      )}
                    </div>
                    <div>
                      <span>{data.publicIp || 'Внешний IP неизвестен'}</span>
                      <NetworkBadges
                        data={{
                          ...data.tools,
                          publicIp: data.publicIp,
                          country: p.pc.country,
                          countryCode: p.pc.countryCode,
                          region: p.pc.region,
                          vpn: p.pc.vpn,
                        }}
                        compact
                      />
                    </div>
                    <ArrowUpRight size={17} />
                    {load != null && load >= 85 && (
                      <small>
                        Пик · {Math.round(load)}% скорости подключения. Откройте трафик по приложениям и
                        проверьте повторно.
                      </small>
                    )}
                  </a>
                );
              })}
            </div>
          </div>
        </div>
      )}
      <small>
        Группировка по шлюзу адаптера IPv4. Сумма включает локальный обмен и может учитывать одну передачу на
        обоих ПК. Скорость порта коммутатора и фактический путь через VPN по этим данным определить нельзя.
      </small>
    </section>
  );
}
