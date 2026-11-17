import type { DataRow } from '../app/PlatformContext';
import type { JsonSchemaNode } from './SchemaForm';

export interface ProfilePointDefinition extends DataRow {
  pointId: string;
  name: string;
  dataType?: string;
  accessMode?: string;
  unit?: string | null;
  minimum?: number | null;
  maximum?: number | null;
  enumMap?: Record<string, string> | null;
}

export interface ProfileFunctionDefinition extends DataRow {
  functionId: string;
  name: string;
  inputSchema?: unknown;
  riskLevel?: unknown;
  timeoutMilliseconds?: unknown;
  offlinePolicy?: unknown;
  successCriterion?: unknown;
  readbackExpression?: unknown;
}

export function profilePoints(profile: DataRow | null | undefined): ProfilePointDefinition[] {
  return pointArray(profile?.properties);
}

export function numericProfilePoints(profile: DataRow | null | undefined): ProfilePointDefinition[] {
  return profilePoints(profile).filter((point) => ['Integer', 'Decimal'].includes(String(point.dataType)));
}

export function writableProfileProperties(profile: DataRow | null | undefined): ProfilePointDefinition[] {
  return pointArray(profile?.properties).filter((point) => String(point.accessMode).includes('Write'));
}

export function profileFunctions(profile: DataRow | null | undefined): ProfileFunctionDefinition[] {
  if (!Array.isArray(profile?.functions)) return [];
  return profile.functions.filter((item): item is ProfileFunctionDefinition => isObject(item)
    && typeof item.functionId === 'string'
    && item.functionId.length > 0
    && typeof item.name === 'string'
    && item.name.length > 0);
}

export function remoteConfigurationFunctions(profile: DataRow | null | undefined): ProfileFunctionDefinition[] {
  return profileFunctions(profile).filter((item) =>
    item.functionId.startsWith('configuration.') || item.functionId.startsWith('config.'));
}

export function profileForDevice(device: DataRow | null | undefined, profilesById: ReadonlyMap<string, DataRow>): DataRow | null {
  if (!device?.productProfileId) return null;
  return profilesById.get(String(device.productProfileId)) ?? null;
}

export function pointLabel(point: ProfilePointDefinition): string {
  const unit = point.unit ? ` · ${point.unit}` : '';
  return `${point.name} · ${point.pointId}${unit}`;
}

export function commandRiskLabel(value: unknown): string {
  return ({ Low: '低风险', Medium: '中风险', High: '高风险', Critical: '关键操作' } as Record<string, string>)[String(value)] ?? String(value || '未声明');
}

export function isHighRiskFunction(item: ProfileFunctionDefinition | null | undefined): boolean {
  return ['High', 'Critical'].includes(String(item?.riskLevel));
}

export function pointObjectSchema(points: readonly ProfilePointDefinition[]): JsonSchemaNode {
  return {
    type: 'object',
    properties: Object.fromEntries(points.map((point) => [point.pointId, pointSchema(point)])),
  };
}

function pointArray(value: unknown): ProfilePointDefinition[] {
  if (!Array.isArray(value)) return [];
  return value.filter((item): item is ProfilePointDefinition => isObject(item)
    && typeof item.pointId === 'string'
    && item.pointId.length > 0
    && typeof item.name === 'string'
    && item.name.length > 0);
}

function pointSchema(point: ProfilePointDefinition): JsonSchemaNode {
  const description = point.unit ? `单位 ${point.unit}` : '';
  const common = {
    title: point.name,
    ...(description ? { description } : {}),
    ...(typeof point.minimum === 'number' ? { minimum: point.minimum } : {}),
    ...(typeof point.maximum === 'number' ? { maximum: point.maximum } : {}),
  };
  switch (point.dataType) {
    case 'Boolean': return { ...common, type: 'boolean' };
    case 'Integer': return { ...common, type: 'integer' };
    case 'Decimal': return { ...common, type: 'number' };
    case 'Enumeration': {
      const values = point.enumMap && isObject(point.enumMap) ? Object.keys(point.enumMap) : [];
      return { ...common, type: 'string', ...(values.length ? { enum: values } : {}) };
    }
    default: return { ...common, type: 'string' };
  }
}

function isObject(value: unknown): value is DataRow {
  return typeof value === 'object' && value !== null && !Array.isArray(value);
}
