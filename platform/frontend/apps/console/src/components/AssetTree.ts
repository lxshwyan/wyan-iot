export type AssetKind = 'Site' | 'Room' | 'Rack';

export interface AssetNodeLike {
  id: string;
  parentId: string | null;
  kind: AssetKind;
  code: string;
  name: string;
  rackUnits: number | null;
}

export interface AssetTreeNode<T extends AssetNodeLike> {
  node: T;
  children: AssetTreeNode<T>[];
}

const kindOrder: Record<AssetKind, number> = { Site: 1, Room: 2, Rack: 3 };

export function buildAssetTree<T extends AssetNodeLike>(nodes: readonly T[]): AssetTreeNode<T>[] {
  const childrenByParent = new Map<string | null, T[]>();
  nodes.forEach((node) => {
    const children = childrenByParent.get(node.parentId) ?? [];
    children.push(node);
    childrenByParent.set(node.parentId, children);
  });
  const build = (parentId: string | null, ancestors: ReadonlySet<string>): AssetTreeNode<T>[] =>
    (childrenByParent.get(parentId) ?? [])
      .filter((node) => !ancestors.has(node.id))
      .sort((left, right) => kindOrder[left.kind] - kindOrder[right.kind]
        || left.code.localeCompare(right.code, 'zh-CN', { numeric: true }))
      .map((node) => ({
        node,
        children: build(node.id, new Set([...ancestors, node.id])),
      }));
  return build(null, new Set());
}

export function assetPath(node: AssetNodeLike, nodes: readonly AssetNodeLike[]): string {
  const byId = new Map(nodes.map((item) => [item.id, item]));
  const values: string[] = [];
  let current: AssetNodeLike | undefined = node;
  const visited = new Set<string>();
  while (current && !visited.has(current.id)) {
    visited.add(current.id);
    values.unshift(current.name);
    current = current.parentId ? byId.get(current.parentId) : undefined;
  }
  return values.join(' / ');
}

export function rackOccupiedUnits(
  nodeId: string,
  placements: readonly { nodeId: string; startUnit: number | null; unitHeight: number | null }[],
): number {
  return placements
    .filter((item) => item.nodeId === nodeId && item.startUnit !== null && item.unitHeight !== null)
    .reduce((total, item) => total + (item.unitHeight ?? 0), 0);
}
