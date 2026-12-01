import type { DataRow } from '../app/PlatformContext';

export type TimeRangePreset = '1h' | '6h' | '24h' | '7d' | '30d' | 'custom';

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
  const duration = ({ '1h': 1, '6h': 6, '24h': 24, '7d': 24 * 7, '30d': 24 * 30 } as const)[preset] * 60 * 60 * 1_000;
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
