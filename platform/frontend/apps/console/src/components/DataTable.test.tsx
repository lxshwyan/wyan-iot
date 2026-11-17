import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { DataTable } from './ProductUI';

describe('dashboard table presentation', () => {
  it('keeps every supplied row when a scoped preview disables pagination', () => {
    const rows = Array.from({ length: 17 }, (_, id) => ({ id, name: `snapshot-${id}` }));
    const html = renderToStaticMarkup(<DataTable rows={rows} columns={[{ key: 'name', label: '设备' }]} showPagination={false} />);
    expect(html).toContain('snapshot-16');
    expect((html.match(/<tr>/g) ?? []).length).toBe(18);
    expect(html).not.toContain('platform-pagination');
  });

  it('preserves the real column contract for an empty accent-header table', () => {
    const html = renderToStaticMarkup(<DataTable rows={[]} columns={[{ key: 'value', label: '数据值' }]} showPagination={false} emptyHeader headerStyle="accent" empty="暂无设备上报" />);
    expect(html).toContain('data-header-style="accent"');
    expect(html).toContain('数据值'); expect(html).toContain('暂无设备上报');
    expect(html).not.toContain('platform-pagination');
  });
});
