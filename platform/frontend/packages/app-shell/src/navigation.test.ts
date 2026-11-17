import { describe, expect, it } from 'vitest';
import { validateNavigation, validateNavigationGroups } from './navigation';

describe('validateNavigation', () => {
  it('accepts unique, named entries', () => {
    expect(() => validateNavigation([{ id: 'devices', label: '设备', description: '' }])).not.toThrow();
  });

  it('rejects duplicate ids', () => {
    expect(() => validateNavigation([
      { id: 'devices', label: '设备', description: '' },
      { id: 'devices', label: '另一个设备入口', description: '' },
    ])).toThrow('Duplicate navigation id: devices');
  });

  it('accepts grouped navigation and rejects duplicate ids across groups', () => {
    expect(() => validateNavigationGroups([
      { id: 'monitor', label: '监控', items: [{ id: 'overview', label: '概览', description: '' }] },
      { id: 'device', label: '设备', items: [{ id: 'devices', label: '设备', description: '' }] },
    ])).not.toThrow();

    expect(() => validateNavigationGroups([
      { id: 'monitor', label: '监控', items: [{ id: 'devices', label: '设备', description: '' }] },
      { id: 'device', label: '设备', items: [{ id: 'devices', label: '设备', description: '' }] },
    ])).toThrow('Duplicate navigation id: devices');
  });
});
