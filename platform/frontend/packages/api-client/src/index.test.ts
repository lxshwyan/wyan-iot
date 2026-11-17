import { afterEach, describe, expect, it, vi } from 'vitest';

import { ApiClient } from './index';

describe('ApiClient', () => {
  afterEach(() => {
    vi.unstubAllGlobals();
  });

  it('marks string request bodies as JSON when the caller omits the content type', async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response('{}', {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
    }));
    vi.stubGlobal('fetch', fetchMock);

    const client = new ApiClient({ baseUrl: 'http://localhost' });
    await client.request('/packages', { method: 'POST', body: JSON.stringify({ name: 'IDC' }) });

    const init = fetchMock.mock.calls[0]?.[1] as RequestInit;
    const headers = init.headers as Headers;
    expect(headers.get('Accept')).toBe('application/json');
    expect(headers.get('Content-Type')).toBe('application/json');
  });

  it('keeps an explicit content type', async () => {
    const fetchMock = vi.fn().mockResolvedValue(new Response('{}', {
      status: 200,
      headers: { 'Content-Type': 'application/json' },
    }));
    vi.stubGlobal('fetch', fetchMock);

    const client = new ApiClient({ baseUrl: 'http://localhost' });
    await client.request('/documents', {
      method: 'POST',
      headers: { 'Content-Type': 'text/plain' },
      body: 'plain text',
    });

    const init = fetchMock.mock.calls[0]?.[1] as RequestInit;
    expect((init.headers as Headers).get('Content-Type')).toBe('text/plain');
  });

  it('continues reference queries beyond the first server page', async () => {
    const fetchMock = vi.fn()
      .mockResolvedValueOnce(Response.json({ items: [{ id: 'first' }], nextCursor: 'cursor+2=', hasMore: true }))
      .mockResolvedValueOnce(Response.json({ items: [{ id: 'last' }], nextCursor: null, hasMore: false }));
    vi.stubGlobal('fetch', fetchMock);
    const result = await new ApiClient({ baseUrl: '' }).requestAll('/devices?tenantId=t1&limit=200');
    expect(result).toEqual([{ id: 'first' }, { id: 'last' }]);
    const request = new URL(String(fetchMock.mock.calls[1]?.[0]), 'http://localhost');
    expect(request.searchParams.get('tenantId')).toBe('t1');
    expect(request.searchParams.get('cursor')).toBe('cursor+2=');
  });

  it('rejects a stalled cursor instead of reporting an incomplete collection', async () => {
    vi.stubGlobal('fetch', vi.fn().mockImplementation(() => Promise.resolve(Response.json({ items: [], hasMore: true, nextCursor: 'same' }))));
    await expect(new ApiClient({ baseUrl: '' }).requestAll('/devices')).rejects.toThrow('分页未前进');
  });

  it('does not start a reference query that was already cancelled', async () => {
    const fetchMock = vi.fn();
    vi.stubGlobal('fetch', fetchMock);
    await expect(new ApiClient({ baseUrl: '' }).requestAll('/devices', { signal: AbortSignal.abort() })).rejects.toThrow();
    expect(fetchMock).not.toHaveBeenCalled();
  });
});
