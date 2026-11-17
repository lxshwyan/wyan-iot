import { describe, expect, it } from 'vitest';
import { navigation, resolveNavigationRoute, routeIds } from './navigation';

describe('main navigation', () => {
  it('keeps one visible entry for each management page', () => {
    const visibleRoutes = navigation.flatMap((group) => group.items.map((item) => item.id));
    expect(new Set(visibleRoutes).size).toBe(visibleRoutes.length);
    for (const route of visibleRoutes) expect(routeIds.has(route as never)).toBe(true);
    expect(visibleRoutes).toContain('map');
    expect(visibleRoutes).toContain('visualizations');
    expect(visibleRoutes).toContain('devices');
    expect(visibleRoutes).toContain('products');
    expect(visibleRoutes).toContain('product-templates');
    expect(visibleRoutes).not.toContain('thing-models');
    expect(visibleRoutes).toContain('commands');
    expect(visibleRoutes).toContain('notifications');
    expect(visibleRoutes).toContain('telemetry');
    expect(visibleRoutes).not.toContain('assets');
  });

  it('keeps generic device data visible and industry assets outside the core navigation', () => {
    const visibleRoutes = navigation.flatMap((group) => group.items.map((item) => item.id));
    expect(routeIds.has('telemetry')).toBe(true);
    expect(routeIds.has('assets')).toBe(true);
    expect(visibleRoutes).toContain('telemetry');
    expect(visibleRoutes).not.toContain('assets');
  });

  it('resolves the parent group and item used by breadcrumbs', () => {
    expect(resolveNavigationRoute('devices').group?.label).toBe('设备接入');
    expect(resolveNavigationRoute('devices').item?.label).toBe('设备管理');
    expect(resolveNavigationRoute('thing-models').item?.label).toBe('产品管理');
    expect(resolveNavigationRoute('products').item?.label).toBe('产品管理');
    expect(resolveNavigationRoute('product-templates').item?.label).toBe('产品模板');
    expect(resolveNavigationRoute('assets')).toEqual({});
  });
});
