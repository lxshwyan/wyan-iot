import { describe, expect, it } from 'vitest';
import { buildRtspSource } from './VideoPage';

describe('buildRtspSource', () => {
  it('combines user-facing endpoint and credentials without asking for an internal stream path', () => {
    const value = buildRtspSource('rtsp://camera.local:554/Streaming/Channels/101', 'operator', 'p@ss word');
    expect(value).toContain('operator:p%40ss%20word@camera.local:554');
    expect(value).toContain('/Streaming/Channels/101');
  });

  it('rejects non RTSP sources', () => {
    expect(() => buildRtspSource('https://camera.local/live', '', '')).toThrow(/rtsp/);
  });
});
