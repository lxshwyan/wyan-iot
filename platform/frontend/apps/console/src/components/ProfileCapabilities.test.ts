import { describe, expect, it } from 'vitest';
import {
  commandRiskLabel,
  numericProfilePoints,
  pointLabel,
  pointObjectSchema,
  profileFunctions,
  profileForDevice,
  profilePoints,
  remoteConfigurationFunctions,
  writableProfileProperties,
} from './ProfileCapabilities';

const profile = {
  id: 'profile-1',
  properties: [
    { pointId: 'power.enabled', name: '电源开关', dataType: 'Boolean', accessMode: 'ReadWrite' },
    { pointId: 'mode', name: '运行模式', dataType: 'Enumeration', accessMode: 'Write', enumMap: { auto: '自动', manual: '手动' } },
    { pointId: 'temperature', name: '温度', dataType: 'Decimal', accessMode: 'Read', unit: '°C', minimum: -40, maximum: 120 },
  ],
  functions: [
    { functionId: 'power.set', name: '设置电源', inputSchema: '{}', riskLevel: 'High' },
    { functionId: '', name: '无效功能' },
  ],
};

describe('Profile capability helpers', () => {
  it('filters numeric or writable properties', () => {
    expect(profilePoints(profile).map((point) => point.pointId)).toEqual(['power.enabled', 'mode', 'temperature']);
    expect(numericProfilePoints(profile).map((point) => point.pointId)).toEqual(['temperature']);
    expect(writableProfileProperties(profile).map((point) => point.pointId)).toEqual(['power.enabled', 'mode']);
  });

  it('returns only valid functions and resolves a device profile', () => {
    expect(profileFunctions(profile).map((item) => item.functionId)).toEqual(['power.set']);
    expect(profileForDevice({ productProfileId: 'profile-1' }, new Map([['profile-1', profile]]))).toBe(profile);
    expect(profileForDevice({ productProfileId: 'missing' }, new Map())).toBeNull();
  });

  it('keeps remote configuration separate from ordinary control functions', () => {
    const functions = remoteConfigurationFunctions({
      functions: [
        { functionId: 'door.open', name: '开门' },
        { functionId: 'configuration.apply', name: '应用配置' },
        { functionId: 'config.network.set', name: '设置网络' },
      ],
    });
    expect(functions.map((item) => item.functionId)).toEqual(['configuration.apply', 'config.network.set']);
  });

  it('builds human-readable labels and a writable state schema', () => {
    const temperature = numericProfilePoints(profile)[0]!;
    expect(pointLabel(temperature)).toBe('温度 · temperature · °C');
    expect(commandRiskLabel('High')).toBe('高风险');
    expect(pointObjectSchema(writableProfileProperties(profile))).toEqual({
      type: 'object',
      properties: {
        'power.enabled': { type: 'boolean', title: '电源开关' },
        mode: { type: 'string', title: '运行模式', enum: ['auto', 'manual'] },
      },
    });
  });
});
