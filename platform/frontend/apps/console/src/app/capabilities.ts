import type { NavigationGroup } from '@iot-platform/app-shell';
import type { RouteId } from './navigation';
export interface ResourceCapability { action: string; resourceType: string; }
const routes: Partial<Record<RouteId, readonly [string, string]>> = {
  map: ['devices.read', 'device'], visualizations: ['dashboard.read', 'dashboard'],
  overview: ['dashboard.read', 'dashboard'], products: ['products.read', 'product-profile'], 'thing-models': ['products.read', 'product-profile'],
  'product-templates': ['products.read', 'product-template'], devices: ['devices.read', 'device'], groups: ['devices.read', 'device-group'],
  telemetry: ['telemetry.read', 'device'], commands: ['devices.read', 'command'], alarms: ['alarms.read', 'alarm'], rules: ['rules.manage', 'rule'],
  'driver-packages': ['runtime.manage', 'driver-package'],
  geofences: ['devices.read', 'geofence'],
  'telemetry-queries': ['dashboard.read', 'telemetry-query'],
  'device-imports': ['devices.write', 'fleet-import'],
  scenes: ['rules.manage', 'automation-scene'], 'notification-channels': ['integrations.manage', 'notification-channel'],
  notifications: ['operations.read', 'operations-notification'], maintenance: ['devices.read', 'maintenance-task'], diagnostics: ['diagnostics.read', 'device'],
  solutions: ['products.read', 'solution-package'], video: ['video.read', 'video-resource'], assets: ['assets.read', 'asset-node'],
  drivers: ['devices.read', 'driver'], integrations: ['integrations.manage', 'api-client'], access: ['access.manage', 'tenant-membership'], audit: ['audit.read', 'audit-event'],
};
export function hasCapability(permissions: readonly ResourceCapability[], action: string, resourceType: string): boolean {
  return permissions.some((item) => item.action === action && item.resourceType === resourceType);
}
export function canVisitRoute(permissions: readonly ResourceCapability[], route: RouteId): boolean {
  const requirement = routes[route];
  return !requirement || hasCapability(permissions, ...requirement);
}
export function filterNavigation(groups: readonly NavigationGroup[], permissions: readonly ResourceCapability[]): NavigationGroup[] {
  return groups.map((group) => ({ ...group, items: group.items.filter((item) => canVisitRoute(permissions, item.id as RouteId)) })).filter((group) => group.items.length > 0);
}
