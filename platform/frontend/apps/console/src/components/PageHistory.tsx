import { useEffect, useState, type MouseEvent } from 'react';
import { X } from 'lucide-react';
import { resolveNavigationRoute, routeIds, routeTitles, type RouteId } from '../app/navigation';

const storageKey = 'iot.pageHistory.v1';
const maximumItems = 8;

export function PageHistory({ activeRoute, onNavigate }: { activeRoute: RouteId; onNavigate: (id: string) => void }) {
  const [visited, setVisited] = useState<RouteId[]>(() => readVisitedRoutes(activeRoute));

  useEffect(() => {
    setVisited((current) => appendHistoryRoute(current, activeRoute));
  }, [activeRoute]);

  useEffect(() => {
    window.localStorage.setItem(storageKey, JSON.stringify(visited));
  }, [visited]);

  function selectRoute(event: MouseEvent<HTMLAnchorElement>, route: RouteId) {
    if (event.button !== 0 || event.metaKey || event.ctrlKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    onNavigate(route);
  }

  function closeRoute(route: RouteId) {
    if (visited.length === 1) return;
    const index = visited.indexOf(route);
    const next = visited.filter((item) => item !== route);
    setVisited(next);
    if (route === activeRoute) onNavigate(next[Math.min(index, next.length - 1)] ?? 'overview');
  }

  return (
    <nav className="page-history" aria-label="已访问页面">
      <div className="page-history__track">
        {visited.map((route) => {
          const [title, description] = routeTitles[route];
          const icon = resolveNavigationRoute(route).item?.icon;
          const active = route === activeRoute;
          return <span className="page-history__item" data-active={active} key={route}>
            <a href={`#/${route}`} aria-current={active ? 'page' : undefined} title={description} onClick={(event) => selectRoute(event, route)}>
              <span className="page-history__icon" aria-hidden="true">{icon}</span>
              <span>{title}</span>
            </a>
            {visited.length > 1 ? <button type="button" aria-label={`关闭${title}`} onClick={() => closeRoute(route)}><X aria-hidden="true" /></button> : null}
          </span>;
        })}
      </div>
    </nav>
  );
}

export function appendHistoryRoute(routes: readonly RouteId[], route: RouteId): RouteId[] {
  const canonicalRoute = normalizeHistoryRoute(route);
  const canonicalRoutes = routes.map(normalizeHistoryRoute).filter((item, index, values) => values.indexOf(item) === index);
  return canonicalRoutes.includes(canonicalRoute) ? canonicalRoutes : [...canonicalRoutes, canonicalRoute].slice(-maximumItems);
}

function normalizeHistoryRoute(route: RouteId): RouteId {
  return route === 'thing-models' ? 'products' : route;
}

function readVisitedRoutes(activeRoute: RouteId): RouteId[] {
  try {
    const stored = JSON.parse(window.localStorage.getItem(storageKey) ?? '[]') as unknown;
    if (Array.isArray(stored)) {
      const routes = stored.filter((item): item is RouteId => typeof item === 'string' && routeIds.has(item as RouteId));
      return appendHistoryRoute(routes, activeRoute);
    }
  } catch {
    // Start with the current page when stored navigation history is unavailable.
  }
  return [activeRoute];
}
