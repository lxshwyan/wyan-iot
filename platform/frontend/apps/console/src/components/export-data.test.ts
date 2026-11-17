import { describe, expect, it } from 'vitest';
import { csvText } from './export-data';
describe('telemetry CSV export', () => {
  it('preserves numeric measurements, escapes quotes, and neutralizes spreadsheet formulas in text', () => {
    const csv = csvText([{ value: -2.5, label: '=HYPERLINK("x")', name: '温度,"北区"' }], [{ key: 'value', label: '值' }, { key: 'label', label: '标签' }, { key: 'name', label: '名称' }]);
    expect(csv).toContain('"-2.5"');
    expect(csv).toContain('"\'=HYPERLINK(""x"")"');
    expect(csv).toContain('"温度,""北区"""');
  });
});
