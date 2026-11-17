import type { DataRow } from '../app/PlatformContext';

export interface DeviceScopeFilters {
  search: string;
  productProfileId: string;
  groupId: string;
  connectivity: string;
  lifecycleStatus?: string;
}

export function flattenDeviceGroups(groups: readonly DataRow[]): DataRow[] {
  const children = new Map<string, DataRow[]>();
  for (const group of groups) {
    const parent = String(group.parentGroupId ?? '');
    children.set(parent, [...(children.get(parent) ?? []), group]);
  }
  for (const values of children.values()) {
    values.sort((left, right) => String(left.name).localeCompare(String(right.name), 'zh-CN'));
  }

  const rows: DataRow[] = [];
  const visited = new Set<string>();
  const visit = (group: DataRow, depth: number, parentPath: string) => {
    const id = String(group.id);
    if (visited.has(id)) return;
    visited.add(id);
    const name = String(group.name);
    const parentName = parentPath.split(' / ').at(-1) ?? '';
    const displayName = parentName && name.startsWith(`${parentName} / `) ? name.slice(parentName.length + 3) : name;
    const path = parentPath ? `${parentPath} / ${displayName}` : displayName;
    rows.push({ ...group, __depth: depth, __displayName: displayName, __path: path });
    for (const child of children.get(id) ?? []) visit(child, depth + 1, path);
  };

  for (const root of children.get('') ?? []) visit(root, 0, '');
  for (const orphan of groups) if (!visited.has(String(orphan.id))) visit(orphan, 0, '');
  return rows;
}

export function resolveGroupDeviceIds(groups: readonly DataRow[], groupId: string): Set<string> | null {
  if (!groupId) return null;
  const children = new Map<string, string[]>();
  const groupsById = new Map(groups.map((group) => [String(group.id), group]));
  for (const group of groups) {
    const parent = String(group.parentGroupId ?? '');
    children.set(parent, [...(children.get(parent) ?? []), String(group.id)]);
  }

  const result = new Set<string>();
  const pending = [groupId];
  const visited = new Set<string>();
  while (pending.length) {
    const current = pending.pop()!;
    if (visited.has(current)) continue;
    visited.add(current);
    const group = groupsById.get(current);
    if (!group) continue;
    if (Array.isArray(group.deviceIds)) for (const deviceId of group.deviceIds) result.add(String(deviceId));
    pending.push(...(children.get(current) ?? []));
  }
  return result;
}

export function deviceGroupPaths(groups: readonly DataRow[]): ReadonlyMap<string, string[]> {
  const paths = new Map<string, string[]>();
  for (const group of flattenDeviceGroups(groups)) {
    if (!Array.isArray(group.deviceIds)) continue;
    for (const deviceId of group.deviceIds) {
      const id = String(deviceId);
      paths.set(id, [...(paths.get(id) ?? []), String(group.__path)]);
    }
  }
  return paths;
}

export function filterDevicesByScope(
  devices: readonly DataRow[],
  groups: readonly DataRow[],
  filters: DeviceScopeFilters,
): DataRow[] {
  const keyword = filters.search.trim().toLocaleLowerCase();
  const groupDeviceIds = resolveGroupDeviceIds(groups, filters.groupId);
  return devices.filter((device) => {
    if (filters.productProfileId && String(device.productProfileId) !== filters.productProfileId) return false;
    if (filters.connectivity && String(device.connectivity) !== filters.connectivity) return false;
    if (filters.lifecycleStatus && String(device.lifecycleStatus) !== filters.lifecycleStatus) return false;
    if (groupDeviceIds && !groupDeviceIds.has(String(device.id))) return false;
    if (!keyword) return true;
    return [device.name, device.externalId, device.kind]
      .some((value) => String(value ?? '').toLocaleLowerCase().includes(keyword));
  });
}
