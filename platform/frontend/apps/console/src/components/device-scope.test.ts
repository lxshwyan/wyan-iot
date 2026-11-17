import { describe, expect, it } from 'vitest';
import { deviceGroupPaths, filterDevicesByScope, resolveGroupDeviceIds } from './device-scope';

const groups = [
  { id: 'root', name: '园区', parentGroupId: null, deviceIds: ['d1'] },
  { id: 'room', name: '机房 A', parentGroupId: 'root', deviceIds: ['d2'] },
  { id: 'rack', name: '机柜 01', parentGroupId: 'room', deviceIds: ['d3'] },
];
const devices = [
  { id: 'd1', name: '网关', externalId: 'gateway-1', productProfileId: 'p1', connectivity: 'Online', lifecycleStatus: 'Active', kind: 'Gateway' },
  { id: 'd2', name: '温湿度', externalId: 'sensor-2', productProfileId: 'p2', connectivity: 'Offline', lifecycleStatus: 'Active', kind: 'Device' },
  { id: 'd3', name: '门禁', externalId: 'door-3', productProfileId: 'p2', connectivity: 'Online', lifecycleStatus: 'Active', kind: 'Device' },
];

describe('device scope helpers', () => {
  it('resolves all descendant members for a multi-level group', () => {
    expect([...resolveGroupDeviceIds(groups, 'root')!].sort()).toEqual(['d1', 'd2', 'd3']);
  });

  it('combines product, group, connectivity, and keyword filters', () => {
    expect(filterDevicesByScope(devices, groups, {
      search: 'door', productProfileId: 'p2', groupId: 'root', connectivity: 'Online', lifecycleStatus: 'Active',
    }).map((device) => device.id)).toEqual(['d3']);
  });

  it('keeps direct group paths for display', () => {
    expect(deviceGroupPaths(groups).get('d3')).toEqual(['园区 / 机房 A / 机柜 01']);
  });

  it('does not repeat a parent prefix stored in a child group name', () => {
    const prefixed = [{ id: 'a', name: '设备', parentGroupId: null, deviceIds: [] }, { id: 'b', name: '设备 / 01', parentGroupId: 'a', deviceIds: ['d1'] }];
    expect(deviceGroupPaths(prefixed).get('d1')).toEqual(['设备 / 01']);
  });
});
