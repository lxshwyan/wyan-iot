import { User, UserManager, type UserManagerSettings } from 'oidc-client-ts';

export interface AuthSession {
  subject: string | null;
  displayName: string;
  permissions: ReadonlySet<string>;
  authenticated: boolean;
}

export interface PublicIdentityConfiguration {
  identityProvider: 'Development' | 'Casdoor' | string;
  authority: string | null;
  clientId: string | null;
  metadataUrl?: string | null;
  scope: string;
}

export interface AuthProvider {
  initialize(): Promise<AuthSession>;
  getSession(): Promise<AuthSession>;
  getAccessToken(): Promise<string>;
  signIn(returnUrl: string): Promise<void>;
  signOut(returnUrl: string): Promise<void>;
  subscribe(listener: (session: AuthSession) => void): () => void;
}

export function createAnonymousSession(): AuthSession {
  return {
    subject: null,
    displayName: '未登录',
    permissions: new Set<string>(),
    authenticated: false,
  };
}

export function createDevelopmentAuthProvider(): AuthProvider {
  const session: AuthSession = {
    subject: 'development-admin',
    displayName: '系统管理员',
    permissions: new Set<string>(['platform.admin']),
    authenticated: true,
  };
  return {
    initialize: async () => session,
    getSession: async () => session,
    getAccessToken: async () => '',
    signIn: async () => undefined,
    signOut: async () => undefined,
    subscribe: () => () => undefined,
  };
}

export function createAuthProvider(configuration: PublicIdentityConfiguration): AuthProvider {
  if (configuration.identityProvider.toLowerCase() === 'casdoor') return createOidcAuthProvider(configuration);
  if (configuration.identityProvider.toLowerCase() === 'development') return createDevelopmentAuthProvider();
  throw new Error('登录配置不可用，请联系管理员。');
}

export function createOidcAuthProvider(configuration: PublicIdentityConfiguration): AuthProvider {
  if (!configuration.authority || !configuration.clientId)
    throw new Error('Casdoor OIDC authority/clientId 未配置。');
  return new OidcAuthProvider({
    authority: configuration.authority,
    ...(configuration.metadataUrl ? { metadataUrl: configuration.metadataUrl } : {}),
    client_id: configuration.clientId,
    redirect_uri: `${window.location.origin}/auth/callback`,
    silent_redirect_uri: `${window.location.origin}/auth/silent-callback`,
    post_logout_redirect_uri: `${window.location.origin}/auth/logout-callback`,
    response_type: 'code',
    response_mode: 'query',
    ui_locales: 'zh-CN',
    scope: configuration.scope || 'openid profile email',
    automaticSilentRenew: true,
    monitorSession: true,
    loadUserInfo: true,
  });
}

class OidcAuthProvider implements AuthProvider {
  private readonly manager: UserManager;
  private readonly listeners = new Set<(session: AuthSession) => void>();

  constructor(settings: UserManagerSettings) {
    this.manager = new UserManager(settings);
    this.manager.events.addUserLoaded((user) => this.publish(toSession(user)));
    this.manager.events.addUserUnloaded(() => this.publish(createAnonymousSession()));
    this.manager.events.addUserSignedOut(() => this.publish(createAnonymousSession()));
    this.manager.events.addAccessTokenExpired(() => this.publish(createAnonymousSession()));
  }

  async initialize(): Promise<AuthSession> {
    await this.manager.clearStaleState();
    const path = window.location.pathname;
    if (path === '/auth/callback') {
      const user = await this.manager.signinRedirectCallback();
      replaceWithSafeReturnUrl(user.state);
      return toSession(user);
    }
    if (path === '/auth/logout-callback') {
      const response = await this.manager.signoutRedirectCallback();
      replaceWithSafeReturnUrl(response.state);
      return createAnonymousSession();
    }
    if (path === '/auth/silent-callback') {
      await this.manager.signinSilentCallback();
      return this.getSession();
    }
    return this.getSession();
  }

  async getSession(): Promise<AuthSession> {
    const user = await this.manager.getUser();
    if (!user || user.expired) return createAnonymousSession();
    return toSession(user);
  }

  async getAccessToken(): Promise<string> {
    const user = await this.manager.getUser();
    return user && !user.expired ? user.access_token : '';
  }

  async signIn(returnUrl: string): Promise<void> {
    await this.manager.signinRedirect({ state: { returnUrl: safeReturnUrl(returnUrl) } });
  }

  async signOut(returnUrl: string): Promise<void> {
    await this.manager.signoutRedirect({ state: { returnUrl: safeReturnUrl(returnUrl) } });
  }

  subscribe(listener: (session: AuthSession) => void): () => void {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  }

  private publish(session: AuthSession) {
    for (const listener of this.listeners) listener(session);
  }
}

function toSession(user: User): AuthSession {
  const profile = user.profile as Record<string, unknown>;
  const values = [profile.roles, profile.permissions, profile.role]
    .flatMap((value) => Array.isArray(value) ? value : typeof value === 'string' ? [value] : [])
    .filter((value): value is string => typeof value === 'string');
  return {
    subject: user.profile.sub,
    displayName: stringClaim(profile.name) ?? stringClaim(profile.preferred_username) ?? user.profile.sub,
    permissions: new Set(values),
    authenticated: !user.expired,
  };
}

function stringClaim(value: unknown): string | null {
  return typeof value === 'string' && value.trim() ? value : null;
}

function safeReturnUrl(value: string): string {
  try {
    const url = new URL(value, window.location.origin);
    return url.origin === window.location.origin ? `${url.pathname}${url.search}${url.hash}` : '/';
  } catch {
    return '/';
  }
}

function replaceWithSafeReturnUrl(state: unknown) {
  const returnUrl = typeof state === 'object' && state !== null && 'returnUrl' in state
    ? String((state as { returnUrl?: unknown }).returnUrl ?? '/')
    : '/';
  window.history.replaceState({}, document.title, safeReturnUrl(returnUrl));
  window.dispatchEvent(new Event('hashchange'));
}
