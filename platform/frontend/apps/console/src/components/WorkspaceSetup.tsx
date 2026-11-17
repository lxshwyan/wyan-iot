import { useState } from 'react';
import { Button } from '@iot-platform/ui';
import type { ApiClient } from '@iot-platform/api-client';
import { PLATFORM_NAME, PlatformBrand } from './PlatformBrand';
import './workspace-setup.css';

export function WorkspaceSetup({ api, onCreated }: { api: ApiClient; onCreated: () => Promise<void> }) {
  const [name, setName] = useState(PLATFORM_NAME);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);

  async function create() {
    if (!name.trim()) return;
    setSubmitting(true);
    setError(null);
    try {
      await api.request('/api/v1/tenants/', {
        method: 'POST',
        headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ name: name.trim(), ownerSubjectId: null }),
      });
      await onCreated();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '平台初始化失败');
    } finally {
      setSubmitting(false);
    }
  }

  return (
    <main className="workspace-setup">
      <section className="workspace-setup__panel">
        <PlatformBrand />
        <header><h1>初始化平台</h1></header>
        <form onSubmit={(event) => { event.preventDefault(); void create(); }}>
          <label><span>组织名称</span><input autoFocus value={name} onChange={(event) => setName(event.target.value)} maxLength={80} /></label>
          {error ? <p className="workspace-setup__error">{error}</p> : null}
          <Button type="submit" disabled={!name.trim() || submitting}>{submitting ? '正在初始化…' : '进入平台'}</Button>
        </form>
      </section>
    </main>
  );
}
