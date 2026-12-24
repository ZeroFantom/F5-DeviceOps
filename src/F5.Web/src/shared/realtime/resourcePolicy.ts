import { hubEvents } from '../../config/protocol.ts';
import { timing } from '../../config/runtime.ts';
import type { Hint } from './protocol.ts';

export const fleetPath = '/agents';
const eventResources = new Set([
  '/download-alerts',
  '/events',
  '/incidents',
  '/peripheral-incidents',
  '/diagnostics/stations',
]);
const fleetResources = new Set([
  '/desktop/layouts',
  '/station-policies',
  '/lan',
  fleetPath,
  '/guest-tickets',
  '/releases',
  '/operations',
  '/operations/history',
  '/peripheral-assets',
  '/peripheral-faults',
]);
const urgentResources = new Set(['/desktop/layouts', fleetPath, '/operations']);

/**
 * Map hints to read-only resources. A station's event stream listens to both
 * groups. Query strings change the data projection, never the subscription.
 */
export function resourcePolicy(path: string) {
  const route = path.split('?', 1)[0];
  const events = eventResources.has(route) || route.endsWith('/events');
  const network = route === '/network-traffic' || route.startsWith('/network-traffic/');
  const fleet = network || fleetResources.has(route) || route.startsWith(fleetPath + '/');
  const urgent = events || network || urgentResources.has(route);
  return {
    throttle: urgent ? timing.refresh.urgent : timing.refresh.normal,
    matches: (hint: Hint) => (hint === hubEvents.events ? events : hint === hubEvents.fleet && fleet),
  };
}
