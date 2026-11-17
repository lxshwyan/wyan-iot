export interface ProblemDetails {
  type?: string;
  title?: string;
  status?: number;
  detail?: string;
  instance?: string;
  traceId?: string;
  errorCode?: string;
  issues?: Array<{
    section: string;
    row: number;
    field: string;
    errorCode: string;
    message: string;
  }>;
}

export interface PlatformHealth {
  status: string;
  service: string;
  version: string;
}

export interface CursorPage<T> {
  items: T[];
  nextCursor?: string | null;
  hasMore?: boolean;
}

export class ApiError extends Error {
  constructor(public readonly problem: ProblemDetails) {
    super(problem.detail ?? problem.title ?? 'Platform request failed.');
    this.name = 'ApiError';
  }
}

export class ApiClient {
  constructor(private readonly options: { baseUrl: string; accessToken?: () => string }) {}

  async getHealth(signal?: AbortSignal): Promise<PlatformHealth> {
    return this.request<PlatformHealth>('/health', signal ? { signal } : {});
  }

  /** Complete reference collections; interactive device lists use server paging. */
  async requestAll<T>(path: string, init: RequestInit = {}): Promise<T[]> {
    const [pathname, query = ''] = path.split('?', 2);
    const parameters = new URLSearchParams(query);
    parameters.set('limit', '500');
    const cursors = new Set<string>();
    const result: T[] = [];
    for (let pageIndex = 0; pageIndex < 1000; pageIndex++) {
      init.signal?.throwIfAborted();
      const page = await this.request<CursorPage<T>>(`${pathname}?${parameters}`, init);
      if (!Array.isArray(page.items)) throw new Error('列表响应格式无效，请重试。');
      result.push(...page.items);
      if (!page.hasMore) return result;
      if (!page.nextCursor || cursors.has(page.nextCursor)) throw new Error('列表分页未前进，请刷新后重试。');
      cursors.add(page.nextCursor);
      parameters.set('cursor', page.nextCursor);
    }
    throw new Error('查询范围过大，请缩小范围后重试。');
  }

  async request<T>(path: string, init: RequestInit = {}): Promise<T> {
    const token = this.options.accessToken?.().trim();
    const headers = new Headers(init.headers);
    headers.set('Accept', 'application/json');
    if (token) headers.set('Authorization', `Bearer ${token}`);
    if (typeof init.body === 'string' && !headers.has('Content-Type')) {
      headers.set('Content-Type', 'application/json');
    }
    const response = await fetch(`${this.options.baseUrl}${path}`, {
      ...init,
      headers,
    });

    if (!response.ok) {
      let problem: ProblemDetails = { status: response.status, title: response.statusText };
      if (response.headers.get('content-type')?.includes('application/problem+json')) {
        problem = await response.json() as ProblemDetails;
      }
      throw new ApiError(problem);
    }

    if (response.status === 204) return undefined as T;
    return response.json() as Promise<T>;
  }
}
