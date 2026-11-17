import { describe, expect, it } from 'vitest';
import { appendHistoryRoute } from './PageHistory';

describe('appendHistoryRoute', () => {
  it('keeps an existing page in place when it is revisited', () => {
    expect(appendHistoryRoute(['devices', 'guide'], 'devices')).toEqual(['devices', 'guide']);
  });

  it('migrates the legacy thing-model route without showing a duplicate product tab', () => {
    expect(appendHistoryRoute(['thing-models', 'devices', 'products'], 'products')).toEqual(['products', 'devices']);
  });

  it('keeps only the eight most recent distinct pages', () => {
    expect(appendHistoryRoute([
      'overview', 'products', 'devices', 'groups', 'telemetry', 'commands', 'alarms', 'rules',
    ], 'guide')).toEqual([
      'products', 'devices', 'groups', 'telemetry', 'commands', 'alarms', 'rules', 'guide',
    ]);
  });
});
