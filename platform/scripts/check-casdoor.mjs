#!/usr/bin/env node
// Public discovery only. Never accepts, reads or prints a client secret or account password.
if (!process.env.IOT_CASDOOR_AUTHORITY) throw new Error('请显式设置 IOT_CASDOOR_AUTHORITY 为自己的 Casdoor HTTPS 地址');
const authority = process.env.IOT_CASDOOR_AUTHORITY.replace(/\/$/, '');
const application = process.env.IOT_CASDOOR_APPLICATION_NAME || '';
const origin = new URL(authority);
if (origin.protocol !== 'https:' || origin.username || origin.password || origin.search || origin.hash) throw new Error('Casdoor Authority 必须是无凭据的 HTTPS 地址');
const metadataUrl = `${authority}/.well-known/${application ? encodeURIComponent(application) + '/' : ''}openid-configuration`;
const response = await fetch(metadataUrl, { signal: AbortSignal.timeout(10000), redirect: 'error' });
if (!response.ok) throw new Error(`Casdoor discovery HTTP ${response.status}`);
const metadata = await response.json();
if (String(metadata.issuer).replace(/\/$/, '') !== authority) throw new Error('Casdoor issuer 与 Authority 不一致');
for (const key of ['authorization_endpoint', 'token_endpoint', 'jwks_uri', 'end_session_endpoint']) {
  const endpoint = new URL(metadata[key]);
  if (endpoint.protocol !== 'https:' || endpoint.origin !== origin.origin || endpoint.username || endpoint.password) throw new Error(`Casdoor ${key} 无效`);
}
if (!metadata.code_challenge_methods_supported?.includes('S256')) throw new Error('Casdoor 未声明 PKCE S256');
const jwks = await fetch(metadata.jwks_uri, { signal: AbortSignal.timeout(10000), redirect: 'error' });
if (!jwks.ok || !(await jwks.json()).keys?.length) throw new Error('Casdoor JWKS 不可用');
console.log('PASS: Casdoor issuer、应用发现、授权/令牌/退出端点、PKCE S256 与公开签名密钥。');
console.log('此检查不执行用户登录，不代表独立 Client ID 已登记、回调已配置或业务权限已开通。');
