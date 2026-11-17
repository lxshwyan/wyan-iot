import { useEffect } from 'react';
import { usePlatform } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { EmptyState, LoadingTable } from './ProductUI';
import { MultiSeriesTrend, type ComparisonResult } from './MultiSeriesTrend';

export function SavedComparisonWidget({ queryId }: { queryId: string }) {
  const platform = usePlatform();
  const query = useApiQuery<ComparisonResult>((signal) => platform.api.request(`/api/v1/telemetry-queries/${queryId}/data?tenantId=${platform.tenantId}`, { signal }), [platform.api, platform.tenantId, queryId], Boolean(queryId));
  useEffect(() => { const timer = window.setInterval(query.reload, 30000); return () => window.clearInterval(timer); }, [query.reload]);
  if (!queryId) return <EmptyState label="请选择保存的曲线查询" />;
  return <LoadingTable loading={query.loading && !query.data} error={query.error} onRetry={query.reload}>{query.data ? <MultiSeriesTrend result={query.data} /> : null}</LoadingTable>;
}
