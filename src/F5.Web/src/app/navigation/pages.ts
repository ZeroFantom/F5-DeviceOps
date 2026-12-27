import type { ComponentType } from 'react';
import type { PageProps } from '../../shared/hooks/useResource';
import { sectionIndex } from './routeCatalog.ts';
export { descriptions } from './routeCatalog.ts';
import { NasStoragePanel } from '../../features/storage/NasStoragePanel';
import { TelegramPanel } from '../../features/notifications/TelegramPanel';
import { StaffPanel } from '../../features/access/StaffPanel';
import { IncidentsPanel } from '../../features/diagnostics/IncidentsPanel';
import { HardwarePanel } from '../../features/hardware/HardwarePanel';
import { LanPanel } from '../../features/network/LanPanel';
import { LangameVpnPanel } from '../../features/network/LangameVpnPanel';
import { TrafficPanel } from '../../features/network/TrafficPanel';
import { AnalyticsPanel } from '../../features/analytics/AnalyticsPanel';
import { TicketsPanel } from '../../features/access/TicketsPanel';
import { GuestAccountsPanel } from '../../features/access/GuestAccountsPanel';
import { GameRoomsPanel } from '../../features/games/GameRoomsPanel';
import { ScenarioStudio } from '../../features/studio/ScenarioStudio';
import { DeploymentPanel, RemoteInstall } from '../../features/deployment/DeploymentPanel';
import { ReleasesPanel } from '../../features/deployment/ReleasesPanel';
import { ApiPanel } from '../../features/docs/ApiPanel';
import { AiSettingsPanel } from '../../features/ai/AiSettingsPanel';
import { GuestAiStations, GuestModeStations } from '../../features/ai/StationPolicyPanel';

import { StationsPanel } from '../../features/stations/StationsPanel';
import { OperationsPanel } from '../../features/diagnostics/OperationsPanel';
import { EventsPanel, DiagnosticsPanel } from '../../features/diagnostics/EventsPanel';

/** The registry feeds page rendering and section search. Editor subroutes reuse the station workspace. */
export const sections = sectionIndex;
export const pages: Record<string, ComponentType<PageProps>> = {
  stations: StationsPanel,
  parts: HardwarePanel,
  compare: HardwarePanel,
  segments: TrafficPanel,
  hardware: HardwarePanel,
  incidents: IncidentsPanel,
  network: LanPanel,
  webrules: StationsPanel,
  diagnostics: DiagnosticsPanel,
  remote: RemoteInstall,
  traffic: TrafficPanel,
  analytics: AnalyticsPanel,
  deployment: DeploymentPanel,
  releases: ReleasesPanel,
  storage: NasStoragePanel,
  studio: ScenarioStudio,
  operations: OperationsPanel,
  gamerooms: GameRoomsPanel,
  guests: GuestAccountsPanel,
  tickets: TicketsPanel,
  events: EventsPanel,
  telegram: TelegramPanel,
  'langame-vpn': LangameVpnPanel,
  staff: StaffPanel,
  ai: AiSettingsPanel,
  guestai: GuestAiStations,
  guestmode: GuestModeStations,
  api: ApiPanel,
};
