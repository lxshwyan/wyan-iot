import { useState } from 'react';
import { ArrowRight, LogOut, RefreshCw } from 'lucide-react';
import { Button } from '@iot-platform/ui';
import { PlatformBrand, PlatformMark } from './PlatformBrand';
import './account-screens.css';

export function SignInScreen({ error, onSignIn }: { error: string | null; onSignIn: () => Promise<void> }) {
  const [pending, setPending] = useState(false);
  async function signIn() { setPending(true); try { await onSignIn(); } finally { setPending(false); } }
  return <main className="account-screen">
    <section className="account-panel">
      <div className="account-panel__identity"><PlatformBrand /><div className="account-panel__symbol" aria-hidden="true"><PlatformMark /></div></div>
      <div className="account-panel__form"><h1>登录</h1>{error ? <p className="account-error" role="alert">{error}</p> : null}<Button disabled={pending} onClick={() => void signIn()}>{pending ? '正在跳转…' : '使用微言账号登录'}<ArrowRight /></Button></div>
    </section>
  </main>;
}

export function BootScreen({ message, error }: { message: string; error: string | null }) {
  return <main className="account-screen"><section className="account-status"><PlatformBrand /><div role={error ? 'alert' : 'status'}><h1>{error ? '暂时无法打开平台' : message}</h1>{error ? <p>{error}</p> : <span className="account-progress" />}</div>{error ? <Button variant="secondary" onClick={() => window.location.reload()}><RefreshCw />重试</Button> : null}</section></main>;
}

export function AccountAccessScreen({ name, onSignOut }: { name: string; onSignOut: () => Promise<void> }) {
  return <main className="account-screen"><section className="account-status"><PlatformBrand /><h1>账号尚未获得访问权限</h1><p>{name}，请联系管理员添加此账号。</p><Button variant="secondary" onClick={() => void onSignOut()}><LogOut />切换账号</Button></section></main>;
}
