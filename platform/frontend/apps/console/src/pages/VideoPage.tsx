import { useEffect, useMemo, useRef, useState } from 'react';
import { Camera, CircleStop, Film, MonitorPlay, Play, Plus, PowerOff, RefreshCw, RotateCcw, Server, Video as VideoIcon } from 'lucide-react';
import { Button, Card } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import {
  DataTable, EmptyState, FormField, LoadingTable, MetricCard, Modal, Notice,
  PageHeader, StatusText, SubmitForm, formatDate, type TableColumn,
} from '../components/ProductUI';

interface VideoResourceRow extends DataRow {
  id: string;
  name: string;
  kind: string;
  vendor?: string | null;
  model?: string | null;
  status: string;
}

interface VideoChannelRow extends DataRow {
  id: string;
  resourceId: string;
  name: string;
  channelCode: string;
  mediaNodeId: string;
  streamPath: string;
  sourceLabel: string;
  recordingEnabled: boolean;
  status: string;
  lastError?: string | null;
  lastSynchronizedAt?: string | null;
  revision: number;
}

interface VideoCatalogue {
  resources: VideoResourceRow[];
  channels: VideoChannelRow[];
  summary: { resources: number; channels: number; readyChannels: number; recordingChannels: number; failedChannels: number };
}

interface MediaNodeRow extends DataRow {
  id: string;
  name: string;
  enabled: boolean;
  capabilities: string[];
  online: boolean;
  version?: string | null;
  error?: string | null;
}

interface RecordingRow extends DataRow {
  id: string;
  channelId: string;
  startedAt: string;
  endedAt: string;
  durationSeconds: number;
  indexedAt: string;
}

interface PlaybackGrant {
  id: string;
  channelId: string;
  recordingId?: string | null;
  protocol: 'Hls' | 'WebRtc' | 'Recording';
  playbackUrl: string;
  token: string;
  expiresAt: string;
}

type VideoTab = 'live' | 'recordings' | 'nodes';

export function VideoPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const [tab, setTab] = useState<VideoTab>('live');
  const [selectedResourceId, setSelectedResourceId] = useState('');
  const [selectedChannelId, setSelectedChannelId] = useState('');
  const [resourceOpen, setResourceOpen] = useState(false);
  const [channelOpen, setChannelOpen] = useState(false);
  const [disableTarget, setDisableTarget] = useState<VideoChannelRow | null>(null);
  const [playerGrant, setPlayerGrant] = useState<PlaybackGrant | null>(null);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [resourceDraft, setResourceDraft] = useState({ name: '', kind: 'Camera', vendor: '', model: '', serialNumber: '' });
  const [channelDraft, setChannelDraft] = useState({ name: '主码流', channelCode: 'CH-01', endpoint: '', username: '', password: '', recordingEnabled: false });

  const catalogue = useApiQuery<VideoCatalogue>(
    (signal) => platform.api.request(`/api/v1/video/catalogue?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId], Boolean(tenantId),
  );
  const nodes = useApiQuery<MediaNodeRow[]>(
    (signal) => platform.api.request(`/api/v1/video/media-nodes?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId], Boolean(tenantId),
  );

  const resources = catalogue.data?.resources ?? [];
  const channels = catalogue.data?.channels ?? [];
  const selectedResource = resources.find((item) => item.id === selectedResourceId) ?? resources[0] ?? null;
  const resourceChannels = channels.filter((item) => !selectedResource || item.resourceId === selectedResource.id);
  const selectedChannel = channels.find((item) => item.id === selectedChannelId)
    ?? resourceChannels[0] ?? null;
  const recordings = useApiQuery<RecordingRow[]>(
    (signal) => platform.api.request(
      `/api/v1/video/channels/${encodeURIComponent(selectedChannel?.id ?? '')}/recordings?tenantId=${encodeURIComponent(tenantId)}`,
      { signal },
    ),
    [platform.api, tenantId, selectedChannel?.id], Boolean(tenantId && selectedChannel?.id),
  );

  useEffect(() => {
    if (!selectedResourceId && resources[0]) setSelectedResourceId(resources[0].id);
  }, [resources, selectedResourceId]);
  useEffect(() => {
    if (!selectedChannelId && resourceChannels[0]) setSelectedChannelId(resourceChannels[0].id);
  }, [resourceChannels, selectedChannelId]);
  useEffect(() => {
    if (selectedChannel && !resourceChannels.some((item) => item.id === selectedChannel.id)) {
      setSelectedChannelId(resourceChannels[0]?.id ?? '');
    }
  }, [resourceChannels, selectedChannel]);

  const refresh = () => { catalogue.reload(); nodes.reload(); recordings.reload(); };

  async function createResource() {
    setSubmitting(true); setError(null);
    try {
      const created = await platform.api.request<VideoResourceRow>('/api/v1/video/resources', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ tenantId, ...resourceDraft }),
      });
      setSelectedResourceId(created.id);
      setResourceOpen(false);
      setResourceDraft({ name: '', kind: 'Camera', vendor: '', model: '', serialNumber: '' });
      catalogue.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '视频资源创建失败'); }
    finally { setSubmitting(false); }
  }

  async function createChannel() {
    if (!selectedResource) return;
    setSubmitting(true); setError(null);
    try {
      const sourceUri = buildRtspSource(channelDraft.endpoint, channelDraft.username, channelDraft.password);
      const created = await platform.api.request<VideoChannelRow>('/api/v1/video/channels', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({
          tenantId,
          resourceId: selectedResource.id,
          name: channelDraft.name.trim(),
          channelCode: channelDraft.channelCode.trim(),
          sourceUri,
          recordingEnabled: channelDraft.recordingEnabled,
        }),
      });
      setSelectedChannelId(created.id);
      setChannelOpen(false);
      setChannelDraft({ name: '主码流', channelCode: nextChannelCode(resourceChannels.length), endpoint: '', username: '', password: '', recordingEnabled: false });
      catalogue.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '视频通道创建失败'); }
    finally { setSubmitting(false); }
  }

  async function synchronizeChannel(channel: VideoChannelRow) {
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/video/channels/${encodeURIComponent(channel.id)}/synchronize?tenantId=${encodeURIComponent(tenantId)}`, { method: 'POST' });
      catalogue.reload(); nodes.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '媒体节点同步失败'); }
    finally { setSubmitting(false); }
  }

  async function synchronizeRecordings() {
    if (!selectedChannel) return;
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/video/channels/${encodeURIComponent(selectedChannel.id)}/recordings/synchronize?tenantId=${encodeURIComponent(tenantId)}`, { method: 'POST' });
      recordings.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '录像索引同步失败'); }
    finally { setSubmitting(false); }
  }

  async function disableChannel() {
    if (!disableTarget) return;
    setSubmitting(true); setError(null);
    try {
      await platform.api.request(`/api/v1/video/channels/${encodeURIComponent(disableTarget.id)}/disable`, {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ tenantId, expectedRevision: disableTarget.revision }),
      });
      setDisableTarget(null);
      catalogue.reload(); recordings.reload(); nodes.reload();
    } catch (reason) { setError(reason instanceof Error ? reason.message : '视频通道停用失败'); }
    finally { setSubmitting(false); }
  }

  async function startPlayback(protocol: 'Hls' | 'WebRtc' | 'Recording', recordingId?: string) {
    if (!selectedChannel) return;
    setSubmitting(true); setError(null);
    try {
      const grant = await platform.api.request<PlaybackGrant>(
        `/api/v1/video/channels/${encodeURIComponent(selectedChannel.id)}/playback-grants`,
        {
          method: 'POST', headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ tenantId, protocol, recordingId, lifetimeSeconds: 120 }),
        },
      );
      setPlayerGrant(grant);
    } catch (reason) { setError(reason instanceof Error ? reason.message : '播放授权创建失败'); }
    finally { setSubmitting(false); }
  }

  async function closePlayer() {
    const grant = playerGrant;
    setPlayerGrant(null);
    if (!grant) return;
    try {
      await platform.api.request(
        `/api/v1/video/playback-grants/${encodeURIComponent(grant.id)}/revoke?tenantId=${encodeURIComponent(tenantId)}`,
        { method: 'POST' },
      );
    } catch { /* Grant expires automatically; closing the player still stops local media. */ }
  }

  const summary = catalogue.data?.summary ?? { resources: 0, channels: 0, readyChannels: 0, recordingChannels: 0, failedChannels: 0 };
  return <>
    <PageHeader
      title="视频监控"
      description="摄像头资源、实时通道、录像索引与短时播放授权"
      actions={<Button variant="secondary" onClick={refresh}><RefreshCw />刷新</Button>}
    />
    <section className="summary-grid summary-grid--four video-summary">
      <MetricCard label="视频资源" value={summary.resources} icon={<Camera />} />
      <MetricCard label="可播放通道" value={summary.readyChannels} note={`共 ${summary.channels} 路`} tone={summary.readyChannels ? 'healthy' : 'neutral'} icon={<VideoIcon />} />
      <MetricCard label="录像通道" value={summary.recordingChannels} icon={<Film />} />
      <MetricCard label="同步异常" value={summary.failedChannels} tone={summary.failedChannels ? 'danger' : 'healthy'} icon={<Server />} />
    </section>
    <div className="section-tabs">
      <button data-active={tab === 'live'} onClick={() => setTab('live')}>实时通道</button>
      <button data-active={tab === 'recordings'} onClick={() => setTab('recordings')}>录像回放</button>
      <button data-active={tab === 'nodes'} onClick={() => setTab('nodes')}>媒体节点</button>
    </div>
    {error ? <Notice tone="danger">{error}</Notice> : null}

    {tab === 'live' ? <div className="video-workbench">
      <aside className="video-resource-panel">
        <header><div><strong>视频资源</strong><small>摄像头与 NVR</small></div><Button size="icon" variant="secondary" aria-label="新增视频资源" disabled={!platform.can('video.manage', 'video-resource')} onClick={() => { setError(null); setResourceOpen(true); }}><Plus /></Button></header>
        <div className="video-resource-list">
          {resources.map((resource) => <button key={resource.id} data-active={resource.id === selectedResource?.id} onClick={() => { setSelectedResourceId(resource.id); setSelectedChannelId(''); }}>
            <span>{resource.kind === 'Camera' ? <Camera /> : <Server />}</span>
            <span><strong>{resource.name}</strong><small>{[resource.vendor, resource.model].filter(Boolean).join(' · ') || resourceKindLabel(resource.kind)}</small></span>
            <b>{channels.filter((item) => item.resourceId === resource.id).length}</b>
          </button>)}
          {!resources.length ? <EmptyState label="还没有视频资源" detail="先登记摄像头或 NVR，再添加真实 RTSP 通道。" /> : null}
        </div>
      </aside>
      <section className="video-channel-stage">
        <header className="section-heading-row">
          <div><h2 className="panel-title">{selectedResource?.name ?? '实时通道'}</h2><p className="section-description">平台自动选择可用媒体节点并生成内部流路径，无需填写转码或播放参数。</p></div>
          <Button disabled={!platform.can('video.manage', 'video-channel') || !selectedResource || !(nodes.data?.some((item) => item.online && item.enabled))} onClick={() => { setError(null); setChannelDraft((current) => ({ ...current, channelCode: nextChannelCode(resourceChannels.length) })); setChannelOpen(true); }}><Plus />添加通道</Button>
        </header>
        {!nodes.loading && !(nodes.data?.some((item) => item.online && item.enabled)) ? <Notice tone="warning">当前没有在线媒体节点。无视频项目无需处理；需要视频时加载可选媒体节点配置。</Notice> : null}
        <div className="video-channel-grid">
          {resourceChannels.map((channel) => <Card key={channel.id} className="video-channel-card" data-status={channel.status.toLowerCase()}>
            <div className="video-channel-preview"><VideoIcon /><span>{channel.status === 'Ready' ? '通道已就绪' : channel.status === 'Failed' ? '等待修复' : '正在同步'}</span></div>
            <div className="video-channel-card__body">
              <header><div><strong>{channel.name}</strong><small>{channel.channelCode} · {channel.sourceLabel}</small></div><StatusText status={channel.status} /></header>
              <div className="video-channel-meta"><span>{channel.recordingEnabled ? '持续录像' : '仅实时'}</span><span>{channel.mediaNodeId}</span><span>{channel.lastSynchronizedAt ? formatDate(channel.lastSynchronizedAt) : '尚未同步'}</span></div>
              {channel.lastError ? <p className="video-channel-error">{channel.lastError}</p> : null}
              <div className="video-channel-actions">
                <Button variant="secondary" disabled={channel.status === 'Disabled' || submitting} onClick={() => void synchronizeChannel(channel)}><RotateCcw />重新同步</Button>
                <Button variant="secondary" disabled={channel.status !== 'Ready' || submitting} onClick={() => { setSelectedChannelId(channel.id); void startPlayback('Hls'); }}><MonitorPlay />兼容播放</Button>
                <Button disabled={channel.status !== 'Ready' || submitting} onClick={() => { setSelectedChannelId(channel.id); void startPlayback('WebRtc'); }}><Play />低延迟播放</Button>
                {channel.status !== 'Disabled' ? <Button variant="danger" disabled={submitting} onClick={() => setDisableTarget(channel)}><PowerOff />停用</Button> : null}
              </div>
            </div>
          </Card>)}
        </div>
        {!resourceChannels.length ? <EmptyState
          label={selectedResource ? '该资源还没有通道' : '请先创建视频资源'}
          {...(selectedResource ? { detail: '添加通道时只需填写摄像机地址和账号，媒体路径由系统生成。' } : {})}
        /> : null}
      </section>
    </div> : null}

    {tab === 'recordings' ? <RecordingWorkspace
      channels={channels}
      selectedChannel={selectedChannel}
      onSelect={setSelectedChannelId}
      recordings={recordings.data ?? []}
      loading={recordings.loading}
      error={recordings.error}
      submitting={submitting}
      onSynchronize={() => void synchronizeRecordings()}
      onPlay={(id) => void startPlayback('Recording', id)}
    /> : null}

    {tab === 'nodes' ? <MediaNodeWorkspace rows={nodes.data ?? []} loading={nodes.loading} error={nodes.error} /> : null}

    <Modal open={resourceOpen} title="新增视频资源" description="资源只描述摄像头或 NVR；取流配置在通道中维护。" onClose={() => setResourceOpen(false)} footer={<><Button variant="secondary" onClick={() => setResourceOpen(false)}>取消</Button><Button disabled={submitting || !resourceDraft.name.trim()} onClick={() => void createResource()}>创建资源</Button></>}>
      <SubmitForm onSubmit={createResource}>
        <FormField label="资源名称"><input value={resourceDraft.name} onChange={(event) => setResourceDraft({ ...resourceDraft, name: event.target.value })} /></FormField>
        <FormField label="资源类型"><select value={resourceDraft.kind} onChange={(event) => setResourceDraft({ ...resourceDraft, kind: event.target.value })}><option value="Camera">网络摄像头</option><option value="NetworkVideoRecorder">NVR 录像机</option></select></FormField>
        <FormField label="厂商"><input value={resourceDraft.vendor} onChange={(event) => setResourceDraft({ ...resourceDraft, vendor: event.target.value })} /></FormField>
        <FormField label="型号"><input value={resourceDraft.model} onChange={(event) => setResourceDraft({ ...resourceDraft, model: event.target.value })} /></FormField>
        <FormField label="序列号" wide><input value={resourceDraft.serialNumber} onChange={(event) => setResourceDraft({ ...resourceDraft, serialNumber: event.target.value })} /></FormField>
      </SubmitForm>
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>

    <Modal open={channelOpen} title="添加 RTSP 通道" description="媒体节点、内部流路径和播放地址由系统自动选择；账号密码会加密保存且不再回显。" onClose={() => setChannelOpen(false)} wide footer={<><Button variant="secondary" onClick={() => setChannelOpen(false)}>取消</Button><Button disabled={submitting || !channelDraft.endpoint.trim()} onClick={() => void createChannel()}>连接并添加</Button></>}>
      <SubmitForm onSubmit={createChannel}>
        <FormField label="通道名称"><input value={channelDraft.name} onChange={(event) => setChannelDraft({ ...channelDraft, name: event.target.value })} /></FormField>
        <FormField label="通道编号" hint="默认即可，NVR 多通道时按现场编号修改"><input value={channelDraft.channelCode} onChange={(event) => setChannelDraft({ ...channelDraft, channelCode: event.target.value })} /></FormField>
        <FormField label="RTSP 地址" wide hint="例如 rtsp://192.168.1.20:554/Streaming/Channels/101"><input type="url" placeholder="rtsp://摄像机地址/码流路径" value={channelDraft.endpoint} onChange={(event) => setChannelDraft({ ...channelDraft, endpoint: event.target.value })} /></FormField>
        <FormField label="设备账号"><input autoComplete="off" value={channelDraft.username} onChange={(event) => setChannelDraft({ ...channelDraft, username: event.target.value })} /></FormField>
        <FormField label="设备密码"><input type="password" autoComplete="new-password" value={channelDraft.password} onChange={(event) => setChannelDraft({ ...channelDraft, password: event.target.value })} /></FormField>
        <label className="confirmation-row form-field--wide"><input type="checkbox" checked={channelDraft.recordingEnabled} onChange={(event) => setChannelDraft({ ...channelDraft, recordingEnabled: event.target.checked })} /><span>在独立媒体节点保存录像（默认关闭，按项目需要启用）</span></label>
      </SubmitForm>
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>

    <Modal open={Boolean(playerGrant)} title={selectedChannel?.name ?? '视频播放'} {...(playerGrant ? { description: `授权将在 ${formatDate(playerGrant.expiresAt)} 自动失效` } : {})} onClose={() => void closePlayer()} wide footer={<Button variant="secondary" onClick={() => void closePlayer()}><CircleStop />停止播放并撤销授权</Button>}>
      {playerGrant?.protocol === 'Hls' ? <HlsPlayer grant={playerGrant} /> : null}
      {playerGrant?.protocol === 'WebRtc' ? <WhepPlayer grant={playerGrant} /> : null}
      {playerGrant?.protocol === 'Recording' ? <video className="video-player" src={playerGrant.playbackUrl} controls autoPlay playsInline /> : null}
    </Modal>

    <Modal open={Boolean(disableTarget)} title="停用视频通道" description="停止新的直播与录像访问，但保留资源档案、历史录像索引和审计记录。" onClose={() => setDisableTarget(null)} footer={<><Button variant="secondary" onClick={() => setDisableTarget(null)}>取消</Button><Button variant="danger" disabled={submitting} onClick={() => void disableChannel()}><PowerOff />{submitting ? '停用中' : '确认停用'}</Button></>}>
      <Notice tone="warning">通道“{disableTarget?.name}”将从媒体节点移除，已经签发的播放授权也会因通道状态失效。</Notice>
    </Modal>
  </>;
}

function RecordingWorkspace({ channels, selectedChannel, onSelect, recordings, loading, error, submitting, onSynchronize, onPlay }: {
  channels: VideoChannelRow[];
  selectedChannel: VideoChannelRow | null;
  onSelect: (id: string) => void;
  recordings: RecordingRow[];
  loading: boolean;
  error: string | null;
  submitting: boolean;
  onSynchronize: () => void;
  onPlay: (id: string) => void;
}) {
  const columns = useMemo<readonly TableColumn<RecordingRow>[]>(() => [
    { key: 'startedAt', label: '开始时间', width: '30%', render: (row) => formatDate(row.startedAt) },
    { key: 'endedAt', label: '结束时间', width: '30%', render: (row) => formatDate(row.endedAt) },
    { key: 'durationSeconds', label: '时长', width: '18%', render: (row) => formatDuration(Number(row.durationSeconds)) },
    { key: 'indexedAt', label: '最近同步', width: '22%', render: (row) => formatDate(row.indexedAt) },
  ], []);
  return <section className="video-recording-workspace">
    <header className="section-heading-row"><div><h2 className="panel-title">录像索引</h2><p className="section-description">索引来自媒体节点，播放使用 2 分钟短期授权，不复制录像文件到 IoT Core。</p></div><div className="inline-actions"><select className="table-filter" aria-label="选择录像通道" value={selectedChannel?.id ?? ''} onChange={(event) => onSelect(event.target.value)}>{channels.filter((item) => item.recordingEnabled).map((item) => <option key={item.id} value={item.id}>{item.name} · {item.channelCode}</option>)}</select><Button variant="secondary" disabled={!selectedChannel?.recordingEnabled || submitting} onClick={onSynchronize}><RefreshCw />同步索引</Button></div></header>
    <LoadingTable loading={loading} error={error}><DataTable rows={recordings} columns={columns} onRowClick={(row) => onPlay(row.id)} empty={selectedChannel?.recordingEnabled ? '媒体节点暂未返回录像' : '请选择已启用录像的通道'} /></LoadingTable>
  </section>;
}

function MediaNodeWorkspace({ rows, loading, error }: { rows: MediaNodeRow[]; loading: boolean; error: string | null }) {
  return <section className="media-node-workspace"><header className="section-heading-row"><div><h2 className="panel-title">可选媒体节点</h2><p className="section-description">媒体节点独立承担取流、WebRTC/HLS、转码、录像与回放；未加载时核心平台不产生媒体负载。</p></div></header><LoadingTable loading={loading} error={error}><div className="media-node-grid">{rows.map((node) => <Card key={node.id} className="media-node-card"><header><span><Server /></span><div><strong>{node.name}</strong><small>{node.id}</small></div><StatusText status={node.online ? 'Online' : node.enabled ? 'Offline' : 'Disabled'} /></header><div className="token-list">{node.capabilities.map((item) => <span key={item}>{mediaCapabilityLabel(item)}</span>)}</div><p>{node.online ? `运行正常${node.version ? ` · ${node.version}` : ''}` : node.error ?? '节点未启用'}</p></Card>)}{!rows.length ? <EmptyState label="未配置媒体节点" detail="这是正常的小服务器模式；有视频项目时再加载 compose.media.yaml。" /> : null}</div></LoadingTable></section>;
}

function HlsPlayer({ grant }: { grant: PlaybackGrant }) {
  const ref = useRef<HTMLVideoElement>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    const video = ref.current;
    if (!video) return undefined;
    let disposed = false;
    let destroyPlayer: (() => void) | undefined;
    void import('hls.js').then(({ default: Hls }) => {
      if (disposed) return;
      if (!Hls.isSupported()) {
        if (video.canPlayType('application/vnd.apple.mpegurl')) video.src = appendGrant(grant.playbackUrl, grant.token);
        else setError('当前浏览器不支持 HLS 播放。');
        return;
      }
      const player = new Hls({
        xhrSetup: (xhr, url) => {
          xhr.open('GET', appendMediaCookieCheck(url), true);
          xhr.setRequestHeader('Authorization', `Bearer ${grant.token}`);
        },
        fetchSetup: (context, init) => {
          const headers = new Headers(init.headers);
          headers.set('Authorization', `Bearer ${grant.token}`);
          return new Request(appendMediaCookieCheck(context.url), { ...init, headers });
        },
      });
      destroyPlayer = () => player.destroy();
      player.loadSource(grant.playbackUrl);
      player.attachMedia(video);
      player.on(Hls.Events.ERROR, (_event, data) => {
        if (!data.fatal) return;
        if (data.type === Hls.ErrorTypes.MEDIA_ERROR) player.recoverMediaError();
        else setError(data.type === Hls.ErrorTypes.NETWORK_ERROR ? '视频流暂时不可达，请检查摄像机和媒体节点。' : '浏览器无法继续播放当前码流。');
      });
    }).catch(() => {
      if (disposed) return;
      if (video.canPlayType('application/vnd.apple.mpegurl')) video.src = appendGrant(grant.playbackUrl, grant.token);
      else setError('HLS 播放组件加载失败，请刷新后重试。');
    });
    return () => {
      disposed = true;
      destroyPlayer?.();
      video.removeAttribute('src');
      video.load();
    };
  }, [grant]);
  return <div className="video-player-shell"><video ref={ref} className="video-player" controls autoPlay muted playsInline />{error ? <Notice tone="danger">{error}</Notice> : null}</div>;
}

function WhepPlayer({ grant }: { grant: PlaybackGrant }) {
  const ref = useRef<HTMLVideoElement>(null);
  const [error, setError] = useState<string | null>(null);
  useEffect(() => {
    let disposed = false;
    let sessionUrl = '';
    const connection = new RTCPeerConnection();
    connection.addTransceiver('video', { direction: 'recvonly' });
    connection.addTransceiver('audio', { direction: 'recvonly' });
    connection.ontrack = (event) => {
      if (ref.current) ref.current.srcObject = event.streams[0] ?? new MediaStream([event.track]);
    };
    connection.onconnectionstatechange = () => {
      if (!disposed && ['failed', 'disconnected'].includes(connection.connectionState)) setError('WebRTC 连接已中断，请重新播放。');
    };
    void (async () => {
      try {
        const offer = await connection.createOffer();
        await connection.setLocalDescription(offer);
        await waitForIceGathering(connection);
        const localSdp = connection.localDescription?.sdp ?? offer.sdp;
        if (!localSdp) throw new Error('浏览器没有生成可用的 WebRTC 会话描述');
        const response = await fetch(grant.playbackUrl, {
          method: 'POST',
          headers: { Authorization: `Bearer ${grant.token}`, 'Content-Type': 'application/sdp' },
          body: localSdp,
        });
        if (response.status !== 201) throw new Error(`媒体节点返回 HTTP ${response.status}`);
        sessionUrl = new URL(response.headers.get('Location') ?? '', grant.playbackUrl).toString();
        await connection.setRemoteDescription({ type: 'answer', sdp: await response.text() });
      } catch (reason) {
        if (!disposed) setError(reason instanceof Error ? reason.message : 'WebRTC 建连失败');
      }
    })();
    return () => {
      disposed = true;
      connection.close();
      if (ref.current) ref.current.srcObject = null;
      if (sessionUrl) void fetch(sessionUrl, { method: 'DELETE', headers: { Authorization: `Bearer ${grant.token}` } });
    };
  }, [grant]);
  return <div className="video-player-shell"><video ref={ref} className="video-player" controls autoPlay muted playsInline />{error ? <Notice tone="danger">{error}</Notice> : null}</div>;
}

function waitForIceGathering(connection: RTCPeerConnection): Promise<void> {
  if (connection.iceGatheringState === 'complete') return Promise.resolve();
  return new Promise((resolve) => {
    const timeout = window.setTimeout(done, 3_000);
    function done() {
      window.clearTimeout(timeout);
      connection.removeEventListener('icegatheringstatechange', onChange);
      resolve();
    }
    function onChange() { if (connection.iceGatheringState === 'complete') done(); }
    connection.addEventListener('icegatheringstatechange', onChange);
  });
}

export function buildRtspSource(endpoint: string, username: string, password: string): string {
  const url = new URL(endpoint.trim());
  if (!['rtsp:', 'rtsps:'].includes(url.protocol)) throw new Error('请输入以 rtsp:// 或 rtsps:// 开头的摄像机地址。');
  if (username.trim()) url.username = username.trim();
  if (password) url.password = password;
  return url.toString();
}

function appendGrant(url: string, token: string) {
  const value = new URL(url);
  value.searchParams.set('grant', token);
  value.searchParams.set('cookieCheck', '1');
  return value.toString();
}

function appendMediaCookieCheck(url: string) {
  const value = new URL(url);
  value.searchParams.set('cookieCheck', '1');
  return value.toString();
}

function nextChannelCode(count: number) { return `CH-${String(count + 1).padStart(2, '0')}`; }
function resourceKindLabel(value: string) { return value === 'NetworkVideoRecorder' ? 'NVR 录像机' : '网络摄像头'; }
function formatDuration(value: number) { const minutes = Math.floor(value / 60); const seconds = Math.round(value % 60); return minutes ? `${minutes} 分 ${seconds} 秒` : `${seconds} 秒`; }
function mediaCapabilityLabel(value: string) { return ({ 'rtsp-pull': 'RTSP 拉流', hls: 'HLS', webrtc: 'WebRTC', recording: '录像' } as Record<string, string>)[value] ?? value; }
