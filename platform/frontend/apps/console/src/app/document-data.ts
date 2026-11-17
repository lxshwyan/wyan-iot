import type { ApiClient } from '@iot-platform/api-client';
import type { DataRow } from './PlatformContext';

export interface DocumentRow<T = DataRow> extends DataRow {
  id: string; tenantId: string; name: string; state: string; data: T; revision: number; updatedAt: string; parentId?: string | null;
}
export interface DocumentPage<T = DataRow> { items: T[]; total: number; page: number; pageSize: number; }
export async function allDocumentReferences<T>(api: ApiClient, path: string, signal?: AbortSignal): Promise<T[]> {
  const rows: T[] = [];
  for (let page = 1; ; page++) {
    const result = await api.request<DocumentPage<T>>(`${path}${path.includes('?') ? '&' : '?'}page=${page}&pageSize=100`, signal ? { signal } : {});
    if (result.items.length === 0 && rows.length < result.total) throw new Error('资源列表不完整，请重新加载。');
    rows.push(...result.items);
    if (rows.length >= result.total) return rows;
    if (page >= 1000) throw new Error('资源数量超出选择范围，请先缩小设备或分组范围。');
  }
}
