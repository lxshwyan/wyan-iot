import { describe, expect, it } from 'vitest';
import { assetPath, buildAssetTree, rackOccupiedUnits, type AssetNodeLike } from './AssetTree';

const nodes: AssetNodeLike[] = [
  { id: 'rack', parentId: 'room', kind: 'Rack', code: 'RACK-A02', name: 'A02 机柜', rackUnits: 42 },
  { id: 'site', parentId: null, kind: 'Site', code: 'SITE-A', name: 'A 园区', rackUnits: null },
  { id: 'room', parentId: 'site', kind: 'Room', code: 'ROOM-101', name: '101 机房', rackUnits: null },
];

describe('asset tree helpers', () => {
  it('builds a stable physical hierarchy regardless of source order', () => {
    const tree = buildAssetTree(nodes);
    expect(tree[0]?.node.id).toBe('site');
    expect(tree[0]?.children[0]?.node.id).toBe('room');
    expect(tree[0]?.children[0]?.children[0]?.node.id).toBe('rack');
    expect(assetPath(nodes[0]!, nodes)).toBe('A 园区 / 101 机房 / A02 机柜');
  });

  it('counts only occupied units in the selected rack', () => {
    expect(rackOccupiedUnits('rack', [
      { nodeId: 'rack', startUnit: 1, unitHeight: 2 },
      { nodeId: 'rack', startUnit: 8, unitHeight: 1 },
      { nodeId: 'other', startUnit: 1, unitHeight: 20 },
    ])).toBe(3);
  });
});
