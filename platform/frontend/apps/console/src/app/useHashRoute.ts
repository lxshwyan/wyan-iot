import { useEffect, useRef, useState } from 'react';
import { confirmEditorNavigation } from './useEditorGuard';
import { routeIds, type RouteId } from './navigation';

function routeFromHash(): RouteId {
  const id = window.location.hash.replace(/^#\/?/, '').split(/[/?]/, 1)[0] ?? '';
  return normalizeRoute(id);
}

function normalizeRoute(id: string): RouteId {
  const canonicalId = id === 'thing-models' ? 'products' : id;
  return routeIds.has(canonicalId as RouteId) ? canonicalId as RouteId : 'overview';
}

function replaceLegacyHash() {
  if (!/^#\/?thing-models(?:[/?]|$)/.test(window.location.hash)) return;
  const nextHash = window.location.hash.replace(/^#\/?thing-models/, '#/products');
  window.history.replaceState({}, '', `${window.location.pathname}${window.location.search}${nextHash}`);
}
export function useHashRoute() {
  const acceptedHash = useRef(window.location.hash);
  const [route, setRoute] = useState<RouteId>(routeFromHash);

  useEffect(() => {
    const update = () => {
      if (window.location.hash !== acceptedHash.current && !confirmEditorNavigation()) { window.history.replaceState({}, '', `${window.location.pathname}${window.location.search}${acceptedHash.current}`); return; }
      replaceLegacyHash();
      acceptedHash.current = window.location.hash;
      setRoute(routeFromHash());
    };
    window.addEventListener('hashchange', update);
    if (!window.location.hash) window.history.replaceState({}, '', `${window.location.pathname}${window.location.search}#/overview`);
    else replaceLegacyHash();
    return () => window.removeEventListener('hashchange', update);
  }, []);

  function navigate(id: string) {
    const next = normalizeRoute(id);
    if (window.location.hash === `#/${next}`) setRoute(next as RouteId);
    else window.location.hash = `/${next}`;
  }

  return { route, navigate };
}
