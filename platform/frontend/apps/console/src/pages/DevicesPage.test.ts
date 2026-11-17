import { describe, expect, it } from 'vitest';
import { realtimeEventAffectsDevice } from './DevicesPage';

describe('realtimeEventAffectsDevice', () => {
  it('matches telemetry and device events by resource id', () => {
    expect(realtimeEventAffectsDevice({
      tenantId: 'tenant-1', type: 'telemetry.updated', resourceType: 'device', resourceId: 'device-1',
      correlationId: 'message-1', occurredAt: '2026-10-18T01:00:00Z', data: {},
    }, 'device-1')).toBe(true);
  });

  it('matches command updates by the device id in the payload', () => {
    expect(realtimeEventAffectsDevice({
      tenantId: 'tenant-1', type: 'command.updated', resourceType: 'command', resourceId: 'command-1',
      correlationId: 'command-1', occurredAt: '2026-10-18T01:00:00Z', data: { deviceId: 'device-1' },
    }, 'device-1')).toBe(true);
  });

  it('ignores unrelated devices', () => {
    expect(realtimeEventAffectsDevice({
      tenantId: 'tenant-1', type: 'telemetry.updated', resourceType: 'device', resourceId: 'device-2',
      correlationId: 'message-2', occurredAt: '2026-10-18T01:00:00Z', data: {},
    }, 'device-1')).toBe(false);
  });
});
