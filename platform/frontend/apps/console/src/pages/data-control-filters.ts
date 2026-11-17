import type { DataRow } from '../app/PlatformContext';
import { formatValue } from '../components/ProductUI';

export type TimeRangePreset = '1h' | '6h' | '24h' | '7d' | 'custom';

export function resolveTimeRange(
  preset: TimeRangePreset,
  anchor: number,
  customFrom: string,
  customTo: string,
): { from: string; to: string; valid: boolean } {
  if (preset === 'custom') {
    const from = new Date(customFrom);
    const to = new Date(customTo);
    const valid = Number.isFinite(from.getTime()) && Number.isFinite(to.getTime()) && from < to;
    return { from: valid ? from.toISOString() : '', to: valid ? to.toISOString() : '', valid };
  }
  const duration = ({ '1h': 1, '6h': 6, '24h': 24, '7d': 24 * 7 } as const)[preset] * 60 * 60 * 1_000;
  return { from: new Date(anchor - duration).toISOString(), to: new Date(anchor).toISOString(), valid: true };
}

export function filterTelemetryRows(
  rows: readonly DataRow[],
  pointId: string,
  quality: string,
  source: string,
): DataRow[] {
  return rows.filter((row) => (!pointId || String(row.pointId) === pointId)
    && (!quality || String(row.quality) === quality)
    && (!source || String(row.source) === source));
}

export interface CommandRecordFilters {
  search: string;
  status: string;
  productProfileId: string;
  deviceId: string;
  timeWindow: string;
}

export function filterCommandRecords(
  rows: readonly DataRow[],
  devicesById: ReadonlyMap<string, DataRow>,
  filters: CommandRecordFilters,
  anchor: number,
): DataRow[] {
  const keyword = filters.search.trim().toLocaleLowerCase();
  const cutoff = commandCutoff(filters.timeWindow, anchor);
  return rows.filter((row) => {
    if (filters.status && String(row.status) !== filters.status) return false;
    const deviceIds = commandDeviceIds(row);
    if (filters.deviceId && !deviceIds.includes(filters.deviceId)) return false;
    if (filters.productProfileId && !deviceIds.some((id) => String(devicesById.get(id)?.productProfileId) === filters.productProfileId)) return false;
    if (cutoff && new Date(String(row.createdAt)).getTime() < cutoff) return false;
    if (!keyword) return true;
    const deviceValues = deviceIds.flatMap((id) => {
      const device = devicesById.get(id);
      return [device?.name, device?.externalId];
    });
    return [row.commandType, row.status, row.resultCode, row.resultMessage, row.correlationId, row.id, ...deviceValues]
      .some((value) => formatValue(value).toLocaleLowerCase().includes(keyword));
  });
}

function commandDeviceIds(row: DataRow): string[] {
  if (row.deviceId) return [String(row.deviceId)];
  if (!Array.isArray(row.items)) return [];
  return row.items.flatMap((item) => isObject(item) && item.deviceId ? [String(item.deviceId)] : []);
}

function commandCutoff(window: string, anchor: number): number | null {
  const hours = ({ '24h': 24, '7d': 24 * 7, '30d': 24 * 30 } as Record<string, number>)[window];
  return hours ? anchor - hours * 60 * 60 * 1_000 : null;
}

function isObject(value: unknown): value is DataRow {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}
