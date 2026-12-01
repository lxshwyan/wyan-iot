import { describe, expect, it } from 'vitest';
import { filterTelemetryRows, resolveTimeRange } from './data-control-filters';

describe('data and control filters', () => {
  it('builds preset and custom telemetry time ranges', () => {
    const anchor = Date.parse('2026-10-19T10:00:00.000Z');
    expect(resolveTimeRange('6h', anchor, '', '')).toEqual({
      from: '2026-10-19T04:00:00.000Z', to: '2026-10-19T10:00:00.000Z', valid: true,
    });
    expect(resolveTimeRange('custom', anchor, '2026-10-19T12:00', '2026-10-19T11:00').valid).toBe(false);
  });

  it('filters telemetry by model point, quality, and source', () => {
    const rows = [
      { id: '1', pointId: 'temperature', quality: 'Good', source: 'Driver' },
      { id: '2', pointId: 'humidity', quality: 'Good', source: 'Device' },
    ];
    expect(filterTelemetryRows(rows, 'temperature', 'Good', 'Driver')).toEqual([rows[0]]);
  });

  it('supports a 30-day history window', () => {
    const anchor = Date.parse('2026-12-01T08:00:00Z');
    expect(resolveTimeRange('30d', anchor, '', '').from).toBe('2026-11-01T08:00:00.000Z');
  });
});
