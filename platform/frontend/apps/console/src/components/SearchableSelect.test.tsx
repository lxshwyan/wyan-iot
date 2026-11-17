import { describe, expect, it } from 'vitest';
import { renderToStaticMarkup } from 'react-dom/server';
import { SearchableSelect, filterSelectOptions } from './SearchableSelect';

describe('searchable resource selection', () => {
  const options = Array.from({ length: 251 }, (_, index) => ({ value: `device-${index}`, label: `传感器 ${index}`, description: `SN-${index}`, keywords: index === 250 ? '园区 / 农田 East' : '' }));
  it('searches identifiers and full hierarchical context without truncating the collection', () => {
    expect(filterSelectOptions(options, 'sn-250 EAST').map((item) => item.value)).toEqual(['device-250']);
    expect(filterSelectOptions(options, '  ')).toHaveLength(251);
    expect(filterSelectOptions(options, '不存在')).toEqual([]);
  });
  it('exposes a labelled combobox and a truthful unavailable selection', () => {
    const markup = renderToStaticMarkup(<SearchableSelect label="设备" value="removed" options={options} onChange={() => {}} />);
    expect(markup).toContain('role="combobox"');
    expect(markup).toContain('aria-expanded="false"');
    expect(markup).toContain('所选项目已不可用');
    expect(markup).not.toContain('传感器 0');
  });
});
