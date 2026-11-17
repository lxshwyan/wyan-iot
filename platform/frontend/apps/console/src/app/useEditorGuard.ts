import { useEffect, useRef } from 'react';

const dirtyEditors = new Set<symbol>();
export function confirmEditorNavigation(): boolean {
  return dirtyEditors.size === 0 || window.confirm('有尚未保存的修改，是否放弃修改并离开？');
}
export function useEditorGuard(value: unknown | null, resetKey?: unknown): void {
  const token = useRef(Symbol('editor')); const key = useRef(resetKey); const baseline = useRef<string | null>(null); const serialized = value === null ? null : JSON.stringify(value);
  useEffect(() => {
    if (!Object.is(key.current, resetKey)) { baseline.current = serialized; key.current = resetKey; }
    if (serialized === null) { baseline.current = null; dirtyEditors.delete(token.current); }
    else { if (baseline.current === null) baseline.current = serialized; if (baseline.current !== serialized) dirtyEditors.add(token.current); else dirtyEditors.delete(token.current); }
  }, [serialized, resetKey]);
  useEffect(() => { const id = token.current; const beforeUnload = (event: BeforeUnloadEvent) => { if (dirtyEditors.has(id)) event.preventDefault(); }; window.addEventListener('beforeunload', beforeUnload); return () => { dirtyEditors.delete(id); window.removeEventListener('beforeunload', beforeUnload); }; }, []);
}
