import { createContext, useContext } from 'react';
import type { ApiClient, PlatformHealth } from '@iot-platform/api-client';
import type { ResourceCapability } from './capabilities';
import type { AuthProvider, AuthSession } from '@iot-platform/auth';
import type { PlatformRealtimeEvent } from '@iot-platform/realtime';

export type DataRow = Record<string, unknown>;
export type RealtimeState = 'idle' | 'connecting' | 'connected' | 'reconnecting' | 'disconnected';

export interface TenantRecord extends DataRow {
  id: string;
  name: string;
  status: string;
  createdAt: string;
}

export interface PlatformContextValue {
  api: ApiClient;
  permissions: readonly ResourceCapability[];
  can: (action: string, resourceType: string) => boolean;
  tenantId: string;
  tenant: TenantRecord | null;
  tenants: TenantRecord[];
  setTenantId: (tenantId: string) => void;
  refreshTenants: () => Promise<void>;
  health: PlatformHealth | null;
  healthError: string | null;
  realtimeState: RealtimeState;
  events: PlatformRealtimeEvent[];
  session: AuthSession;
  authProvider: AuthProvider | null;
  authReady: boolean;
  identityProvider: string;
  toggleAuthentication: () => Promise<void>;
  theme: string;
  setTheme: (theme: string) => void;
  density: string;
  setDensity: (density: string) => void;
  productName: string;
  setProductName: (name: string) => void;
}

export const PlatformContext = createContext<PlatformContextValue | null>(null);

export function usePlatform(): PlatformContextValue {
  const value = useContext(PlatformContext);
  if (!value) throw new Error('usePlatform must be used inside PlatformContext.Provider.');
  return value;
}
