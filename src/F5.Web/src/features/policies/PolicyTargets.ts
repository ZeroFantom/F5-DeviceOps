import type { Group } from '../../shared/stations/types';

export interface PolicyLayout {
  revision?: number;
  seats: readonly { stationId: string; x: number; y: number }[];
  zones: readonly { name: string; x: number; y: number; width: number; height: number }[];
}
export interface PolicyTarget {
  key: string;
  label: string;
  type: 'group' | 'tariff' | 'map';
  ids: string[];
}

export function policyTargets(
  stations: readonly { id: string; name: string; club: string }[],
  groups: readonly Group[],
  layout?: PolicyLayout | null,
): PolicyTarget[] {
  // Membership always comes from the current fleet. An ambiguous ID is not a safe target.
  const clubs = new Map<string, string | null>();
  for (const { id, club } of stations) {
    if (!id || !club) continue;
    clubs.set(id, clubs.has(id) && clubs.get(id) !== club ? null : club);
  }
  const showClub = new Set(stations.map((s) => s.club)).size > 1;
  const targets = new Map<string, { label: string; type: PolicyTarget['type']; members: Set<string> }>();
  function add(type: PolicyTarget['type'], club: string, identity: string, label: string, id: string) {
    const key = JSON.stringify([type, club, identity]);
    let target = targets.get(key);
    if (!target) {
      target = { label: showClub ? label + ' · ' + club : label, type, members: new Set() };
      targets.set(key, target);
    }
    target.members.add(id);
  }

  for (const group of groups) {
    const tariff = group.tariffZone?.trim().toUpperCase();
    for (const id of group.agentIds) {
      if (clubs.get(id) !== group.club) continue;
      add('group', group.club, group.id, group.name, id);
      if (tariff) add('tariff', group.club, tariff, tariff, id);
    }
  }
  if (layout) {
    // ClubMap uses whole cells. A seat on a shared edge belongs to the next zone.
    for (const zone of layout.zones) {
      for (const { stationId, x, y } of layout.seats) {
        const club = clubs.get(stationId);
        if (club && x >= zone.x && x < zone.x + zone.width && y >= zone.y && y < zone.y + zone.height)
          add('map', club, zone.name, zone.name, stationId);
      }
    }
  }
  const rank = { group: 0, tariff: 1, map: 2 };
  return Array.from(targets, ([key, { label, type, members }]) => ({
    key,
    label,
    type,
    ids: [...members],
  })).sort((a, b) => rank[a.type] - rank[b.type]);
}

export function toggleTargets(selected: string[], members: string[]): string[] {
  const ids = new Set(selected);
  const remove = members.every((id) => ids.has(id));
  for (const id of members) {
    if (remove) ids.delete(id);
    else ids.add(id);
  }
  return [...ids];
}
