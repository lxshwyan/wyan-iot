import { ChevronRight, LogIn, LogOut, Settings2 } from 'lucide-react';
import { Button, StatusBadge } from '@iot-platform/ui';
import { usePlatform } from '../app/PlatformContext';
import { resolveNavigationRoute, routeTitles, type RouteId } from '../app/navigation';
import { PageHistory } from './PageHistory';

export function GlobalToolbar({ activeRoute, onNavigate }: { activeRoute: RouteId; onNavigate: (id: string) => void }) {
  const platform = usePlatform();
  const { group: activeGroup, item: activeItem } = resolveNavigationRoute(activeRoute);
  return (
    <header className="global-toolbar">
      <div className="global-toolbar__primary">
        <nav className="route-breadcrumb" aria-label="当前位置">
          {activeGroup ? <span className="route-breadcrumb__group">
            <span aria-hidden="true">{activeGroup.icon}</span>
            <span>{activeGroup.label}</span>
          </span> : null}
          {activeGroup ? <ChevronRight className="route-breadcrumb__separator" aria-hidden="true" /> : null}
          <span className="route-breadcrumb__current" aria-current="page">
            <span aria-hidden="true">{activeItem?.icon}</span>
            <span>{activeItem?.label ?? routeTitles[activeRoute][0]}</span>
          </span>
        </nav>
        <div className="global-toolbar__actions">
          {platform.tenants.length > 1 ? <label className="tenant-switcher">
            <span>组织</span>
            <select value={platform.tenantId} onChange={(event) => platform.setTenantId(event.target.value)} aria-label="当前组织" title="切换组织">
              {platform.tenants.map((tenant) => <option key={tenant.id} value={tenant.id}>{tenant.name}</option>)}
            </select>
          </label> : null}
          <StatusBadge tone={platform.health?.status === 'Healthy' ? 'healthy' : platform.healthError ? 'danger' : 'warning'}>
            {platform.health?.status === 'Healthy' ? '服务正常' : platform.healthError ? '服务异常' : '检查中'}
          </StatusBadge>
          <a className="ui-button ui-button--ghost ui-button--icon toolbar-settings" href="#/settings" aria-label="界面设置" title="界面设置"><Settings2 /></a>
          {platform.identityProvider.toLowerCase() !== 'development' ? <Button variant="ghost" size="small" onClick={() => void platform.toggleAuthentication()} disabled={!platform.authReady || !platform.authProvider || platform.identityProvider.toLowerCase() === 'development'}>
            {platform.session.authenticated ? <LogOut /> : <LogIn />}
            {platform.identityProvider.toLowerCase() === 'development' ? '本地身份' : platform.session.authenticated ? '退出' : '登录'}
          </Button> : null}
        </div>
      </div>
      <PageHistory activeRoute={activeRoute} onNavigate={onNavigate} />
    </header>
  );
}
