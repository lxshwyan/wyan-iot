import { BootScreen, SignInScreen, AccountAccessScreen } from './components/AccountScreens';
import { PLATFORM_NAME, PlatformMark } from './components/PlatformBrand';
import './components/visualization.css';
import './components/workflow-ui.css';
import './components/operational-workflows.css';
import { lazy, Suspense, useCallback, useEffect, useMemo, useState } from 'react';
import { ApiClient, type PlatformHealth } from '@iot-platform/api-client';
import { AppShell } from '@iot-platform/app-shell';
import {
  createAnonymousSession,
  createAuthProvider,
  type AuthProvider,
  type AuthSession,
  type PublicIdentityConfiguration,
} from '@iot-platform/auth';
import { SignalRRealtimeClient, type PlatformRealtimeEvent } from '@iot-platform/realtime';
import { Button } from '@iot-platform/ui';
import { navigation, type RouteId } from './app/navigation';
import { PlatformContext, type RealtimeState, type TenantRecord } from './app/PlatformContext';
import { useHashRoute } from './app/useHashRoute';
import { usePersistedState } from './app/usePersistedState';
import { useApiQuery } from './app/useApiQuery';
import { canVisitRoute, filterNavigation, hasCapability, type ResourceCapability } from './app/capabilities';
import { EmptyState } from './components/ProductUI';
import { GlobalToolbar } from './components/GlobalToolbar';
import { WorkspaceSetup } from './components/WorkspaceSetup';

const OverviewPage = lazy(() => import('./pages/OverviewPage').then((module) => ({ default: module.OverviewPage })));
const MapPage = lazy(() => import('./pages/MapPage').then((module) => ({ default: module.MapPage })));
const VisualizationsPage = lazy(() => import('./pages/VisualizationsPage').then((module) => ({ default: module.VisualizationsPage })));
const SettingsPage = lazy(() => import('./pages/SettingsPage').then((module) => ({ default: module.SettingsPage })));
const ProductsPage = lazy(() => import('./pages/ProductsPage').then((module) => ({ default: module.ProductsPage })));
const ProductTemplatesPage = lazy(() => import('./pages/ProductTemplatesPage').then((module) => ({ default: module.ProductTemplatesPage })));
const DriverPackagesPage = lazy(() => import('./pages/DriverPackagesPage').then((module) => ({ default: module.DriverPackagesPage })));
const GeofencesPage = lazy(() => import('./pages/GeofencesPage').then((module) => ({ default: module.GeofencesPage })));
const TelemetryQueriesPage = lazy(() => import('./pages/TelemetryQueriesPage').then((module) => ({ default: module.TelemetryQueriesPage })));
const DeviceImportsPage = lazy(() => import('./pages/DeviceImportsPage').then((module) => ({ default: module.DeviceImportsPage })));
const DevicesPage = lazy(() => import('./pages/DevicesPage').then((module) => ({ default: module.DevicesPage })));
const TelemetryPage = lazy(() => import('./pages/TelemetryPage').then((module) => ({ default: module.TelemetryPage })));
const CommandsPage = lazy(() => import('./pages/CommandsPage').then((module) => ({ default: module.CommandsPage })));
const RulesPage = lazy(() => import('./pages/RulesPage').then((module) => ({ default: module.RulesPage })));
const AlarmsPage = lazy(() => import('./pages/AlarmsPage').then((module) => ({ default: module.AlarmsPage })));
const IntegrationsPage = lazy(() => import('./pages/IntegrationsPage').then((module) => ({ default: module.IntegrationsPage })));
const AccessPage = lazy(() => import('./pages/AccessPage').then((module) => ({ default: module.AccessPage })));
const AuditPage = lazy(() => import('./pages/AuditPage').then((module) => ({ default: module.AuditPage })));
const GroupsPage = lazy(() => import('./pages/GroupsPage').then((module) => ({ default: module.GroupsPage })));
const MaintenancePage = lazy(() => import('./pages/MaintenancePage').then((module) => ({ default: module.MaintenancePage })));
const ScenesPage = lazy(() => import('./pages/ScenesPage').then((module) => ({ default: module.ScenesPage })));
const NotificationChannelsPage = lazy(() => import('./pages/NotificationChannelsPage').then((module) => ({ default: module.NotificationChannelsPage })));
const NotificationsPage = lazy(() => import('./pages/NotificationsPage').then((module) => ({ default: module.NotificationsPage })));
const DriversPage = lazy(() => import('./pages/DriversPage').then((module) => ({ default: module.DriversPage })));
const DiagnosticsPage = lazy(() => import('./pages/DiagnosticsPage').then((module) => ({ default: module.DiagnosticsPage })));
const SolutionsPage = lazy(() => import('./pages/SolutionsPage').then((module) => ({ default: module.SolutionsPage })));
const AssetsPage = lazy(() => import('./pages/AssetsPage').then((module) => ({ default: module.AssetsPage })));
const VideoPage = lazy(() => import('./pages/VideoPage').then((module) => ({ default: module.VideoPage })));
const GuidePage = lazy(() => import('./pages/GuidePage').then((module) => ({ default: module.GuidePage })));

export function App() {
  const { route, navigate } = useHashRoute();
  const [tenantId, setTenantId] = usePersistedState('iot.tenantId', '');
  const [theme, setTheme] = usePersistedState('iot.theme', 'light');
  const [density, setDensity] = usePersistedState('iot.density', 'comfortable');
  const [productName, setProductName] = usePersistedState('iot.productName', PLATFORM_NAME);
  const [account, setAccount] = useState<{ platformAdministrator: boolean } | null>(null);
  const [accessToken, setAccessToken] = useState('');
  const [authProvider, setAuthProvider] = useState<AuthProvider | null>(null);
  const [session, setSession] = useState<AuthSession>(() => createAnonymousSession());
  const [authReady, setAuthReady] = useState(false);
  const [authError, setAuthError] = useState<string | null>(null);
  const [identityProvider, setIdentityProvider] = useState('');
  const [tenants, setTenants] = useState<TenantRecord[]>([]);
  const [tenantsLoading, setTenantsLoading] = useState(true);
  const [health, setHealth] = useState<PlatformHealth | null>(null);
  const [healthError, setHealthError] = useState<string | null>(null);
  const [realtimeState, setRealtimeState] = useState<RealtimeState>('idle');
  const [events, setEvents] = useState<PlatformRealtimeEvent[]>([]);

  const api = useMemo(() => new ApiClient({
    baseUrl: import.meta.env.VITE_API_BASE_URL ?? '',
    accessToken: () => accessToken,
  }), [accessToken]);

  const capabilities = useApiQuery<{ permissions: ResourceCapability[] }>((signal) => api.request(`/api/v1/tenants/${encodeURIComponent(tenantId)}/capabilities`, { signal }), [api, tenantId], session.authenticated && Boolean(tenantId));
  const permissions = capabilities.data?.permissions ?? [];
  const visibleNavigation = useMemo(() => filterNavigation(navigation, permissions), [capabilities.data]);
  const can = (action: string, resource: string) => hasCapability(permissions, action, resource);

  const refreshTenants = useCallback(async () => {
    if (!session.authenticated) {
      setTenants([]);
      setTenantsLoading(false);
      return;
    }
    setTenantsLoading(true);
    try {
      const [result, currentAccount] = await Promise.all([api.request<TenantRecord[]>('/api/v1/tenants/'), api.request<{ platformAdministrator: boolean }>('/api/v1/account')]);
      setAccount(currentAccount);
      setTenants(result);
      setTenantId(result.some((tenant) => tenant.id === tenantId) ? tenantId : (result[0]?.id ?? ''));
    } finally {
      setTenantsLoading(false);
    }
  }, [api, session.authenticated, setTenantId, tenantId]);

  useEffect(() => {
    if (!productName.trim() || productName === 'IoT Platform' || productName === 'IoT Platform Console') setProductName(PLATFORM_NAME);
    document.title = productName && productName !== 'IoT Platform' ? productName : PLATFORM_NAME;
  }, [productName, setProductName]);

  useEffect(() => {
    document.documentElement.dataset.theme = theme;
    document.documentElement.dataset.density = density;
  }, [theme, density]);

  useEffect(() => {
    const controller = new AbortController();
    let unsubscribe: () => void = () => undefined;
    let disposed = false;
    const baseUrl = (import.meta.env.VITE_API_BASE_URL ?? '').replace(/\/$/, '');
    void fetch(`${baseUrl}/api/v1/configuration/public`, { signal: controller.signal })
      .then(async (response) => {
        if (!response.ok) throw new Error(`身份配置加载失败（HTTP ${response.status}）`);
        const configuration = await response.json() as PublicIdentityConfiguration;
        setIdentityProvider(configuration.identityProvider);
        const provider = createAuthProvider(configuration);
        unsubscribe = provider.subscribe((next) => {
          if (disposed) return;
          setSession(next);
          void provider.getAccessToken().then((token) => { if (!disposed) setAccessToken(token); });
        });
        const initialized = await provider.initialize();
        if (disposed) return;
        setAuthProvider(provider);
        setSession(initialized);
        setAccessToken(await provider.getAccessToken());
        setAuthReady(true);
        setAuthError(null);
      })
      .catch((reason: unknown) => {
        if (controller.signal.aborted || disposed) return;
        setAuthReady(true);
        setAuthError(reason instanceof Error ? reason.message : '身份初始化失败');
      });
    return () => {
      disposed = true;
      controller.abort();
      unsubscribe();
    };
  }, []);

  useEffect(() => {
    if (!authReady) return;
    void refreshTenants().catch((reason: unknown) => {
      setAuthError(reason instanceof Error ? reason.message : '平台访问状态加载失败');
    });
  }, [authReady, refreshTenants]);

  useEffect(() => {
    let disposed = false;
    const load = () => api.getHealth()
      .then((result) => { if (!disposed) { setHealth(result); setHealthError(null); } })
      .catch((reason: unknown) => { if (!disposed) setHealthError(reason instanceof Error ? reason.message : '无法连接平台 API'); });
    void load();
    const timer = window.setInterval(() => void load(), 30_000);
    return () => { disposed = true; window.clearInterval(timer); };
  }, [api]);

  useEffect(() => {
    if (!tenantId || !authReady || !session.authenticated) {
      setRealtimeState('idle');
      return;
    }
    const controller = new AbortController();
    const realtime = new SignalRRealtimeClient({
      baseUrl: import.meta.env.VITE_API_BASE_URL ?? '',
      tenantId,
      accessToken: () => accessToken,
      onStateChange: setRealtimeState,
    });
    let disposed = false;
    void realtime.subscribe('*', (event) => setEvents((current) => [event, ...current].slice(0, 20)))
      .then(() => realtime.connect(controller.signal))
      .catch(() => { if (!disposed) setRealtimeState('disconnected'); });
    return () => {
      disposed = true;
      controller.abort();
      void realtime.disconnect();
    };
  }, [tenantId, accessToken, authReady, session.authenticated]);

  const toggleAuthentication = useCallback(async () => {
    if (!authProvider) return;
    setAuthError(null);
    try {
      if (session.authenticated) await authProvider.signOut(window.location.href);
      else await authProvider.signIn(window.location.href);
    } catch (reason) {
      setAuthError(reason instanceof Error ? reason.message : '身份操作失败');
    }
  }, [authProvider, session.authenticated]);

  if (!authReady || tenantsLoading) return <BootScreen message={!authReady ? '正在验证身份' : '正在加载平台'} error={authError} />;
  if (!session.authenticated) return <SignInScreen error={authError} onSignIn={toggleAuthentication} />;
  if (authError && !account) return <BootScreen message="" error={authError} />;
  if (tenants.length === 0) return account?.platformAdministrator ? <WorkspaceSetup api={api} onCreated={refreshTenants} /> : <AccountAccessScreen name={session.displayName} onSignOut={toggleAuthentication} />;

  const tenant = tenants.find((item) => item.id === tenantId) ?? tenants[0] ?? null;
  const context = {
    api, permissions, can, tenantId, tenant, tenants, setTenantId, refreshTenants,
    health, healthError, realtimeState, events, session, authProvider, authReady,
    identityProvider, toggleAuthentication, theme, setTheme, density, setDensity,
    productName, setProductName,
  };

  return (
    <PlatformContext.Provider value={context}>
      <AppShell
        productName={productName === 'IoT Platform' ? PLATFORM_NAME : productName || PLATFORM_NAME}
        productMark={<PlatformMark />}
        navigation={visibleNavigation}
        activeId={route}
        onNavigate={navigate}
        userLabel={session.displayName}
        footer={<span className="shell-version">v{health?.version ?? '0.1.0'}</span>}
      >
        <GlobalToolbar activeRoute={route} onNavigate={navigate} />
        {authError ? <div className="global-error" role="alert">{authError}</div> : null}
        <div className="route-stage"><Suspense fallback={<PageLoading />}><>{capabilities.loading ? <PageLoading /> : capabilities.error ? <EmptyState label="权限加载失败" detail={capabilities.error} action={<Button onClick={capabilities.reload}>重试</Button>} /> : canVisitRoute(permissions, route) ? <RouteContent key={`${tenantId}:${route}`} route={route} /> : <EmptyState label="没有此页面的访问权限" action={<a className="ui-button ui-button--secondary" href="#/guide">打开帮助中心</a>} />}</></Suspense></div>
      </AppShell>
    </PlatformContext.Provider>
  );
}

function PageLoading() {
  return <div className="route-loading" role="status" aria-live="polite"><span />正在加载页面…</div>;
}

function RouteContent({ route }: { route: RouteId }) {
  switch (route) {
    case 'overview': return <OverviewPage />;
    case 'map': return <MapPage />;
    case 'geofences': return <GeofencesPage />;
    case 'visualizations': return <VisualizationsPage />;
    case 'solutions': return <SolutionsPage />;
    case 'thing-models':
    case 'products': return <ProductsPage />;
    case 'product-templates': return <ProductTemplatesPage />;
    case 'devices': return <DevicesPage />;
    case 'device-imports': return <DeviceImportsPage />;
    case 'assets': return <AssetsPage />;
    case 'video': return <VideoPage />;
    case 'groups': return <GroupsPage />;
    case 'maintenance': return <MaintenancePage />;
    case 'telemetry': return <TelemetryPage />;
    case 'telemetry-queries': return <TelemetryQueriesPage />;
    case 'commands': return <CommandsPage />;
    case 'rules': return <RulesPage />;
    case 'scenes': return <ScenesPage />;
    case 'alarms': return <AlarmsPage />;
    case 'notifications': return <NotificationsPage />;
    case 'notification-channels': return <NotificationChannelsPage />;
    case 'drivers': return <DriversPage />;
    case 'driver-packages': return <DriverPackagesPage />;
    case 'integrations': return <IntegrationsPage />;
    case 'access': return <AccessPage />;
    case 'audit': return <AuditPage />;
    case 'diagnostics': return <DiagnosticsPage />;
    case 'guide': return <GuidePage />;
    case 'settings': return <SettingsPage />;
    default: return <OverviewPage />;
  }
}
