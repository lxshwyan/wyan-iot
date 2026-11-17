import { createElement } from 'react';
import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { AlarmStatus, StatusText, statusTone } from './ProductUI';
describe('status semantics', () => {
  it('keeps partial failure, invalid data and missing dependencies distinct from success', () => {
    expect(statusTone('CompletedWithFailures')).toBe('warning');
    expect(statusTone('RequiredMissing')).toBe('danger');
    expect(statusTone('Bad')).toBe('danger');
    expect(statusTone('Inactive')).toBe('neutral');
    expect(statusTone('Completed')).toBe('healthy');
  });
  it('distinguishes an active alarm from an enabled resource', () => {
    const alarm = renderToStaticMarkup(createElement(AlarmStatus, { status: 'Active' }));
    const resource = renderToStaticMarkup(createElement(StatusText, { status: 'Active' }));
    expect(alarm).toContain('ui-status--warning');
    expect(alarm).toContain('活动');
    expect(alarm).not.toContain('启用');
    expect(resource).toContain('ui-status--healthy');
    expect(resource).toContain('启用');
  });
});
