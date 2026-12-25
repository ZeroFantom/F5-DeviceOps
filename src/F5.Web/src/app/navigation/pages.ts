import type { ComponentType } from 'react';
import type { PageProps } from '../../shared/hooks/useResource';
import { searchIndex } from './Navigation';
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
import { ApiPanel } from '../../features/docs/ApiPanel';
import { AiSettingsPanel, GuestAiStations } from '../../features/ai/AiSettingsPanel';

import { StationsPanel } from '../../features/stations/StationsPanel';
import { OperationsPanel } from '../../features/diagnostics/OperationsPanel';
import { EventsPanel, DiagnosticsPanel } from '../../features/diagnostics/EventsPanel';

/** The registry feeds page rendering and section search. Editor subroutes reuse the station workspace. */
export const descriptions: Record<string, string> = {
  club: 'Группы, зоны, PIN и правила доступа.',
  admin: 'Администраторы, установка F5, NAS, Telegram и VPN LANGAME.',
  parts: 'Комплектующие, модели и распределение по ПК.',
  compare: 'Сравнить оборудование и производительность двух ПК.',
  segments: 'Подключения к шлюзам, каналы, нагрузка локальной сети и пропускная способность.',
  'stations?view=rollout': 'Применить политику к ПК, группе или всему клубу.',
  'stations?view=commands': 'Выполнить команду, изменить подсветку, отправить уведомление.',
  'stations?view=desktop': 'Эталоны, обои, блокировка и ярлыки.',
  'stations?view=pin': 'Единый код на всех ПК.',
  'stations?view=groups': 'Состав групп и тарифы.',
  remote: 'Установка на обнаруженную станцию по WinRM или SSH.',
  diagnostics: 'Ошибки станций, сервера и фоновых задач.',
  'stations?view=policies&policy=downloads': 'Списки читов из GitHub и свои названия для CS2 и Dota 2.',
  'stations?view=policies&policy=check': 'Состояние политик на ПК и проверка домена.',
  'stations?view=policies': 'Принудительное инкогнито и режимы браузеров.',
  stations: 'Состояние компьютеров, группы и команды обслуживания.',
  hardware: 'Телеметрия, диагностика и контроль комплектации.',
  incidents: 'Свидетельства перезагрузок по всему клубу.',
  network: 'Обнаружение устройств и доверенные каналы управления.',
  webrules: 'Политики доступа к сайтам для выбранных станций.',
  traffic: 'Скорость сети, история измерений и ограничения.',
  analytics: 'Использование приложений, игр и сетевых ресурсов.',
  deployment: 'Регистрация и установка компонентов F5.',
  storage: 'Подключение сетевого хранилища и управление файлами.',
  studio: 'Запись и редактирование действий на ПК.',
  operations: 'Текущие и завершённые операции сервера.',
  gamerooms: 'Создание игровых комнат на выбранном ПК, настройки и приглашения.',
  guests: 'Учётные записи клуба, текущие ПК и гостевые сеансы.',
  tickets: 'Запросы гостей и очередь обслуживания.',
  events: 'Аудит и события компонентов.',
  telegram: 'Уведомления и команды локального бота.',
  'langame-vpn': 'Локальная настройка API-токена переключателя VPN.',
  staff: 'Личные аккаунты, доступ и привязка Telegram.',
  ai: 'Admin AI · локальный помощник и настройки AI.',
  guestai: 'Модели и доступ на станциях.',
  api: 'Контракты REST API и структуры данных.',
};
export const sections = searchIndex(descriptions);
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
  api: ApiPanel,
};
