import { describe, expect, it } from 'vitest';
import { filterCommandRecords, filterTelemetryRows, resolveTimeRange } from './data-control-filters';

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

  it('filters single and batch command records through device metadata', () => {
    const devices = new Map([
      ['d1', { id: 'd1', name: '一号温控器', externalId: 'env-001', productProfileId: 'p1' }],
      ['d2', { id: 'd2', name: '二号门禁', externalId: 'door-002', productProfileId: 'p2' }],
    ]);
    const rows = [
      { id: 'c1', deviceId: 'd1', commandType: 'set.temperature', status: 'Succeeded', createdAt: '2026-10-19T09:00:00.000Z' },
      { id: 'b1', items: [{ deviceId: 'd2' }], commandType: 'door.open', status: 'Running', createdAt: '2026-10-19T09:30:00.000Z' },
    ];
    const result = filterCommandRecords(rows, devices, {
      search: '门禁', status: 'Running', productProfileId: 'p2', deviceId: '', timeWindow: '24h',
    }, Date.parse('2026-10-19T10:00:00.000Z'));
    expect(result).toEqual([rows[1]]);
  });
});
