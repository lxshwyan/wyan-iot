import {
  HubConnectionBuilder,
  HubConnectionState,
  LogLevel,
  type HubConnection,
} from '@microsoft/signalr';

export interface PlatformRealtimeEvent<T = unknown> {
  tenantId: string;
  type: string;
  resourceType: string;
  resourceId: string;
  correlationId: string;
  occurredAt: string;
  data: T;
}

interface PlatformRealtimeWireEvent<T = unknown> {
  tenantId: string;
  type?: string;
  eventType?: string;
  resourceType: string;
  resourceId: string;
  correlationId: string;
  occurredAt: string;
  data?: T;
  payload?: T;
}

export function normalizePlatformRealtimeEvent<T>(event: PlatformRealtimeWireEvent<T>): PlatformRealtimeEvent<T> {
  return {
    tenantId: event.tenantId,
    type: event.type ?? event.eventType ?? 'platform.event',
    resourceType: event.resourceType,
    resourceId: event.resourceId,
    correlationId: event.correlationId,
    occurredAt: event.occurredAt,
    data: (event.data ?? event.payload) as T,
  };
}

export interface RealtimeSubscription {
  dispose(): Promise<void>;
}

export interface RealtimeClient {
  connect(signal?: AbortSignal): Promise<void>;
  subscribe<T>(topic: string, handler: (message: PlatformRealtimeEvent<T>) => void): Promise<RealtimeSubscription>;
  disconnect(): Promise<void>;
}

export interface SignalRRealtimeOptions {
  baseUrl: string;
  tenantId: string;
  accessToken: () => string;
  onStateChange?: (state: 'connecting' | 'connected' | 'reconnecting' | 'disconnected') => void;
}

export class SignalRRealtimeClient implements RealtimeClient {
  private readonly connection: HubConnection;
  private renewal: ReturnType<typeof setInterval> | undefined;
  private readonly handlers = new Map<string, Set<(event: PlatformRealtimeEvent) => void>>();

  constructor(private readonly options: SignalRRealtimeOptions) {
    this.connection = new HubConnectionBuilder()
      .withUrl(`${options.baseUrl}/hubs/platform`, { accessTokenFactory: options.accessToken })
      .withAutomaticReconnect([0, 2_000, 5_000, 10_000, 30_000])
      .configureLogging(LogLevel.Warning)
      .build();
    this.connection.on('platformEvent', (wireEvent: PlatformRealtimeWireEvent) => {
      const event = normalizePlatformRealtimeEvent(wireEvent);
      this.handlers.get(event.type)?.forEach((handler) => handler(event));
      this.handlers.get('*')?.forEach((handler) => handler(event));
    });
    this.connection.onreconnecting(() => options.onStateChange?.('reconnecting'));
    this.connection.onreconnected(async () => {
      await this.joinTenant();
      options.onStateChange?.('connected');
    });
    this.connection.onclose(() => { this.stopRenewal(); options.onStateChange?.('disconnected'); });
  }

  async connect(signal?: AbortSignal): Promise<void> {
    signal?.throwIfAborted();
    if (this.connection.state !== HubConnectionState.Disconnected) return;
    this.options.onStateChange?.('connecting');
    await this.connection.start();
    signal?.throwIfAborted();
    await this.joinTenant();
    this.options.onStateChange?.('connected');
  }

  async subscribe<T>(topic: string, handler: (message: PlatformRealtimeEvent<T>) => void): Promise<RealtimeSubscription> {
    const handlers = this.handlers.get(topic) ?? new Set<(event: PlatformRealtimeEvent) => void>();
    const wrapped = handler as (event: PlatformRealtimeEvent) => void;
    handlers.add(wrapped);
    this.handlers.set(topic, handlers);
    return {
      dispose: async () => {
        handlers.delete(wrapped);
        if (handlers.size === 0) this.handlers.delete(topic);
      },
    };
  }

  async disconnect(): Promise<void> {
    this.stopRenewal();
    if (this.connection.state !== HubConnectionState.Disconnected) await this.connection.stop();
    this.handlers.clear();
    this.options.onStateChange?.('disconnected');
  }

  private stopRenewal(): void {
    if (this.renewal) clearInterval(this.renewal);
    this.renewal = undefined;
  }

  private async joinTenant(): Promise<void> {
    await this.connection.invoke('JoinTenant', this.options.tenantId);
    this.stopRenewal();
    this.renewal = setInterval(() => {
      if (this.connection.state === HubConnectionState.Connected)
        void this.connection.invoke('JoinTenant', this.options.tenantId).catch(() => this.disconnect());
    }, 5 * 60_000);
  }
}

export class NoopRealtimeClient implements RealtimeClient {
  async connect(): Promise<void> {}
  async subscribe<T>(_topic: string, _handler: (message: PlatformRealtimeEvent<T>) => void): Promise<RealtimeSubscription> {
    return { dispose: async () => {} };
  }
  async disconnect(): Promise<void> {}
}
