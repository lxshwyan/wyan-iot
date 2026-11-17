import { describe, expect, it } from 'vitest';
import { normalizePlatformRealtimeEvent } from './index';

describe('normalizePlatformRealtimeEvent', () => {
  it('maps the backend SignalR eventType and payload contract', () => {
    const event = normalizePlatformRealtimeEvent({
      tenantId: 'tenant-1',
      eventType: 'telemetry.updated',
      resourceType: 'device',
      resourceId: 'device-1',
      correlationId: 'message-1',
      occurredAt: '2026-10-18T01:00:00Z',
      payload: { deviceId: 'device-1', temperature: 23.5 },
    });

    expect(event.type).toBe('telemetry.updated');
    expect(event.data).toEqual({ deviceId: 'device-1', temperature: 23.5 });
  });

  it('keeps the legacy frontend type and data shape compatible', () => {
    const event = normalizePlatformRealtimeEvent({
      tenantId: 'tenant-1',
      type: 'command.updated',
      resourceType: 'command',
      resourceId: 'command-1',
      correlationId: 'command-1',
      occurredAt: '2026-10-18T01:00:00Z',
      data: { deviceId: 'device-1' },
    });

    expect(event.type).toBe('command.updated');
    expect(event.data).toEqual({ deviceId: 'device-1' });
  });
});
