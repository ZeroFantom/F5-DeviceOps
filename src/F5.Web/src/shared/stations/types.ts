import type { StationOs } from './LinuxStation';

/** Configuration shared by fleet projections. Live status is independent for Agent and Service. */
export interface Station extends StationOs {
  id: string;
  name: string;
  club: string;
  online: boolean;
  serviceOnline: boolean;
  automationReady?: boolean;
  automationStatus?: string | null;
  launcherWorkflowReady?: boolean;
  desktopAppsReady?: boolean;
  launcherOpenReady?: boolean;
  robloxLaunchReady?: boolean;
  appsStatus?: string | null;
}

export interface Group {
  id: string;
  name: string;
  club: string;
  agentIds: string[];
  tariffZone: string | null;
}
export interface Groups {
  revision: number;
  groups: Group[];
}
