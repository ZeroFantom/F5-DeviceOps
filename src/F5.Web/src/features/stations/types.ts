import { type Station } from '../../shared/stations/types';
import type { NetworkReport } from '../network/NetworkBadges';
import type { PeripheralLinks } from '../hardware/peripherals/PeripheralLinks';
import type { LightingCheck, SdkReport } from './StationReadiness';

/** One server command, including cancellation state and an optional follow-up action. */
export interface Job {
  waitForDesktop?: boolean;
  mouseAfterGHub?: { jobId: string; color: string } | null;
  cancelRequested?: boolean;
  cancelledBy?: string | null;
  operatorNote?: string | null;
  id: string;
  kind: string;
  state: string;
  created: string;
  updated?: string;
  result?: string;
  progress?: string;
  origin?: string | null;
  actor?: string | null;
  restartConsent?: string | null;
  restartReason?: string | null;
  findings?: { key: string; state: string }[];
}
/** An SDK acknowledgement is historical. Direct mode can report more than one LED colour. */
export type PeripheralLight =
  | { source: 'ghub'; color: string; acceptedAt: string; zones: number }
  | { source: 'ucal'; color: string }
  | { source: 'openrgb'; color: string | null };

/** Snapshot used by the station list. Agent and Service can be connected independently. */
export interface Pc extends Station {
  agentImageState?: string | null;
  serviceScmState?: string | null;
  peripheralLinks?: PeripheralLinks | null;
  updater?: { version?: string | null; state: string; target?: string | null } | null;
  serverHost?: boolean;
  networkBadges?: NetworkReport | null;
  zapretAllowed?: boolean;
  firmwareRestartReady?: boolean;
  apexNetworkReady?: boolean;
  warpFallbackReady?: boolean;
  networkIssues?: { zapret?: string | null; warp?: string | null } | null;
  remoteCommands?: boolean;
  policyRgbReady?: boolean;
  browserRollbackReady?: boolean;
  desiredRgb?: { pc?: string; dram?: string; mouse?: string; keyboard?: string } | null;
  browserModes?: { key: string; state: string; override?: string | null; clubState?: string | null }[];
  lastSeen: string | null;
  serviceLastSeen: string | null;
  serviceVersion: string | null;
  automationReady: boolean;
  adminPinConfigured: boolean;
  adminPinReady: boolean;
  health?: { score: number | null; coverage: number; state: string };
  snapshot?: {
    machine: string;
    os: string;
    agentVersion?: string;
    maintenanceAllowed?: boolean;
    elevated?: boolean;
    inventoryError?: string;
    elfInstance?: string | null;
    devices: { class: string; name: string; status: string }[];
    rgb?: {
      at: string;
      setupAvailable?: boolean;
      mouse?: PeripheralLight | null;
      keyboard?: PeripheralLight | null;
      pcLighting?: {
        mode: 'msi' | 'openrgb';
        package: 'preparing' | 'ready' | 'reboot' | 'driver' | 'failed';
      };
      ghubSettings?: LightingCheck | null;
      sdks?: SdkReport[] | null;
      processes?: { key: string; state: string }[];
      openRgb?: { name: string; type: number; direct: boolean; leds?: number; target?: string | null }[];
    };
  };
  jobs: Job[];
}
export interface BatchResult {
  id: string;
  status: string;
  jobId: string | null;
  detail?: string;
}
export type CancelJob = (pc: Pc, job: Job) => Promise<void>;
