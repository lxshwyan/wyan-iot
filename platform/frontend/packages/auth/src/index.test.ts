import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

const fixture = vi.hoisted(() => ({ settings: {} as Record<string, unknown>, callback: { state: { returnUrl: '/#/devices' }, profile: { sub: 'account-1', name: '微言账号' }, expired: false, access_token: 'isolated-test-token' } }));
vi.mock('oidc-client-ts', () => ({
  User: class {},
  UserManager: class {
    constructor(settings: Record<string, unknown>) { fixture.settings = settings; }
    events = { addUserLoaded() {}, addUserUnloaded() {}, addUserSignedOut() {}, addAccessTokenExpired() {} };
    async clearStaleState() {}
    async signinRedirectCallback() { return fixture.callback; }
    async getUser() { return null; }
  },
}));
import { createAuthProvider, createOidcAuthProvider } from './index';

describe('Casdoor browser authentication', () => {
  const replaceState = vi.fn(); const dispatchEvent = vi.fn();
  beforeEach(() => {
    vi.stubGlobal('window', { location: { origin: 'https://iot.example.test', pathname: '/' }, history: { replaceState }, dispatchEvent });
    vi.stubGlobal('document', { title: '微言物联网平台' });
    fixture.callback.state.returnUrl = '/#/devices'; replaceState.mockClear(); dispatchEvent.mockClear();
  });
  afterEach(() => vi.unstubAllGlobals());

  it('uses dedicated application discovery and authorization code without exposing a secret', () => {
    createOidcAuthProvider({ identityProvider: 'Casdoor', authority: 'https://auth.example.test', clientId: 'public-iot-client', metadataUrl: 'https://auth.example.test/.well-known/app-iot/openid-configuration', scope: 'openid profile email' });
    expect(fixture.settings.authority).toBe('https://auth.example.test');
    expect(fixture.settings.metadataUrl).toContain('/.well-known/app-iot/');
    expect(fixture.settings.response_type).toBe('code');
    expect(fixture.settings.redirect_uri).toBe('https://iot.example.test/auth/callback');
    expect(fixture.settings.post_logout_redirect_uri).toBe('https://iot.example.test/auth/logout-callback');
    expect(fixture.settings.client_secret).toBeUndefined();
    expect(fixture.settings.disablePKCE).not.toBe(true);
  });

  it('restores the business route after callback and notifies hash routing', async () => {
    vi.stubGlobal('window', { location: { origin: 'https://iot.example.test', pathname: '/auth/callback' }, history: { replaceState }, dispatchEvent });
    const provider = createOidcAuthProvider({ identityProvider: 'Casdoor', authority: 'https://auth.example.test', clientId: 'iot-client', scope: 'openid' });
    expect((await provider.initialize()).displayName).toBe('微言账号');
    expect(replaceState).toHaveBeenCalledWith({}, '微言物联网平台', '/#/devices');
    expect(dispatchEvent.mock.calls[0]?.[0].type).toBe('hashchange');
  });

  it('rejects external return URLs and never falls back to development administrator for unknown providers', async () => {
    vi.stubGlobal('window', { location: { origin: 'https://iot.example.test', pathname: '/auth/callback' }, history: { replaceState }, dispatchEvent });
    fixture.callback.state.returnUrl = 'https://untrusted.example.test/';
    await createOidcAuthProvider({ identityProvider: 'Casdoor', authority: 'https://auth.example.test', clientId: 'iot-client', scope: 'openid' }).initialize();
    expect(replaceState).toHaveBeenCalledWith({}, '微言物联网平台', '/');
    expect(() => createAuthProvider({ identityProvider: 'unknown', authority: null, clientId: null, scope: '' })).toThrow('登录配置不可用');
  });
});
