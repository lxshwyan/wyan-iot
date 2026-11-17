import { useCallback, useEffect, useRef, useState } from 'react';

export interface QueryState<T> {
  data: T | null;
  loading: boolean;
  error: string | null;
  reload: () => void;
}
export function useApiQuery<T>(
  load: (signal: AbortSignal) => Promise<T>,
  dependencies: readonly unknown[],
  enabled = true,
): QueryState<T> {
  const [data, setData] = useState<T | null>(null);
  const [loading, setLoading] = useState(enabled);
  const [error, setError] = useState<string | null>(null);
  const [revision, setRevision] = useState(0);
  const source = useRef(dependencies);
  const sameSource = source.current.length === dependencies.length && source.current.every((value, index) => Object.is(value, dependencies[index]));
  const reload = useCallback(() => setRevision((current) => current + 1), []);

  useEffect(() => {
    if (source.current.length !== dependencies.length || source.current.some((value, index) => !Object.is(value, dependencies[index]))) {
      setData(null);
      setError(null);
    }
    source.current = dependencies;
    if (!enabled) {
      setData(null);
      setLoading(false);
      setError(null);
      return;
    }
    const controller = new AbortController();
    setLoading(true);
    load(controller.signal)
      .then((result) => {
        if (!controller.signal.aborted) {
          setData(result);
          setError(null);
        }
      })
      .catch((reason: unknown) => {
        if (!controller.signal.aborted) setError(reason instanceof Error ? reason.message : '请求失败');
      })
      .finally(() => {
        if (!controller.signal.aborted) setLoading(false);
      });
    return () => controller.abort();
    // Callers own dependency stability; revision is the explicit refresh trigger.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [...dependencies, enabled, revision]);

  // Polling preserves its own snapshot; a different tenant/filter never renders the previous source's data.
  return { data: enabled && sameSource ? data : null, loading: enabled && (!sameSource || loading), error: enabled && sameSource ? error : null, reload };
}
