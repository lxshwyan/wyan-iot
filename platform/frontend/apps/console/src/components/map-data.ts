import type { DataRow } from '../app/PlatformContext';
export function hasCoordinates(row: DataRow): boolean {
  return typeof row.longitude === 'number' && Number.isFinite(row.longitude) && Math.abs(row.longitude) <= 180
    && typeof row.latitude === 'number' && Number.isFinite(row.latitude) && Math.abs(row.latitude) <= 90
    && ['Fixed', 'Live', 'Stale'].includes(String(row.status));
}
export function mapFeatures(rows: DataRow[]) {
  return { type: 'FeatureCollection' as const, features: rows.filter(hasCoordinates).map((row) => ({
    type: 'Feature' as const, geometry: { type: 'Point' as const, coordinates: [Number(row.longitude), Number(row.latitude)] },
    properties: { deviceId: String(row.deviceId), name: String(row.name), status: String(row.status), connectivity: String(row.connectivity) },
  })) };
}
export function locationStatus(status: unknown): string {
  return ({ Fixed: '固定坐标', Live: '实时位置', Stale: '位置已过期', Missing: '等待经纬度上报', Invalid: '坐标或采集质量无效', Restricted: '无位置数据权限' } as Record<string, string>)[String(status)] ?? '未配置';
}
