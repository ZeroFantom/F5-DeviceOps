import { number } from '../../shared/stations/TelemetryUi';
export interface Adapter {
  id: string;
  name: string;
  description: string;
  enabled: boolean;
  connected: boolean;
  linkMbps?: number | null;
  linkOptions?: number[] | null;
}
export interface NetworkState {
  adapters: Adapter[];
  uploadLimitMbps: number | null;
  result?: { id: string; success: boolean; message: string };
}
interface AppTraffic {
  name: string;
  downloadMbps: number;
  uploadMbps: number;
  routing: boolean;
}
export type AdapterFlow = {
  adapter: string;
  localIp: string;
  prefix: number;
  gateway: string | null;
  linkMbps: number | null;
  downloadMbps: number | null;
  uploadMbps: number | null;
};
interface Sample {
  flows?: AdapterFlow[] | null;
  tools?: { zapret: boolean | null; warp: boolean | null; fixnet: boolean | null } | null;
  traceState?: string;
  stationNetwork?: NetworkState;
  downloadMbps: number | null;
  uploadMbps: number | null;
  localIps: string[];
  publicIp: string | null;
  applications?: AppTraffic[];
  applicationState?: string;
}
export interface Traffic {
  id: string;
  name: string;
  fresh: boolean;
  latest: { at: string; observedIp: string | null; sample: Sample } | null;
  history: { at: string; downloadMbps: number | null; uploadMbps: number | null }[];
  country: string | null;
  region: string | null;
  countryCode?: string | null;
  vpn?: boolean | null;
}
export const speed = (n: number | null | undefined) => number(n, ' Мбит/с');
export const trafficPath = (id: string) => '/network-traffic/' + encodeURIComponent(id);
export function current(pc: Traffic, now: number) {
  const age = now - Date.parse(pc.latest?.at || '');
  return pc.fresh && Number.isFinite(age) && age >= -30000 && age <= 45000;
}
