import { describe, expect, it } from 'vitest';
import { parseDeviceFile } from './device-import-file';
const defaults = { connectionMode: 'PlatformAuthenticated', transportConfig: {}, deviceConfig: {} };
describe('device import files', () => {
  it('reads quoted Chinese CSV, escaped JSON and embedded newlines without changing identifiers', () => {
    const rows = parseDeviceFile('\uFEFF设备名称,设备编号,设备配置\r\n"东区,传感器",000001,"{""label"":""第一行\\n第二行""}"\r\n', 'devices.csv', defaults);
    expect(rows[0]?.externalId).toBe('000001'); expect(rows[0]?.name).toBe('东区,传感器'); expect(rows[0]?.deviceConfig).toEqual({ label: '第一行\n第二行' });
  });
  it('inherits product configuration defaults and infers child devices from a parent', () => {
    expect(parseDeviceFile('[{"name":"子设备","externalId":"child","parentExternalId":"gateway"}]', 'devices.json', { ...defaults, deviceConfig: { interval: 30 } })[0]).toMatchObject({ kind: 'Child', deviceConfig: { interval: 30 } });
  });
  it('rejects malformed, ambiguous and excessive input', () => {
    expect(() => parseDeviceFile('设备名称,设备编号\n"bad,x', 'a.csv', defaults)).toThrow('引号');
    expect(() => parseDeviceFile('设备名称,设备编号,设备编号\na,b,c', 'a.csv', defaults)).toThrow('不重复');
    expect(() => parseDeviceFile(JSON.stringify(Array.from({ length: 1001 }, () => ({}))), 'a.json', defaults)).toThrow('1000');
  });
});
