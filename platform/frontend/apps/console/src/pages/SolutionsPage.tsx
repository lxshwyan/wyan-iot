import { useState } from 'react';
import { ArrowRight, CheckCircle2, Download, LayoutTemplate, PackagePlus, RefreshCw, Rocket, ShieldCheck, Upload } from 'lucide-react';
import { Button, Card } from '@iot-platform/ui';
import { usePlatform } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { EmptyState, FormField, Modal, Notice, PageHeader, StatusText } from '../components/ProductUI';

interface SolutionPackageSummary {
  packageId: string;
  version: string;
  name: string;
  category: string;
  description: string;
  productCount: number;
  groupCount: number;
  installationStatus: string | null;
  installedAt: string | null;
  source: 'BuiltIn' | 'Imported';
  kind: 'Standard' | 'CustomerOverlay';
  availableVersions: string[];
  installedVersions: string[];
  upgradeAvailable: boolean;
  installedVersion: string | null;
}

interface SolutionDriverCheck {
  driverId: string;
  status: string;
  installedVersions: string[];
}

interface SolutionPlanResource {
  stepId: string;
  resourceType: string;
  name: string;
  operation: 'Create' | 'Existing' | 'Preserve' | 'Retain';
  reason: string;
}

interface SolutionTask {
  taskId: string;
  title: string;
  description: string;
  route: string;
}

interface SolutionPlan {
  packageId: string;
  version: string;
  name: string;
  description: string;
  installationStatus: string | null;
  installable: boolean;
  preservesExistingDashboard: boolean;
  isUpgrade: boolean;
  upgradeFromVersion: string | null;
  source: string;
  kind: string;
  drivers: SolutionDriverCheck[];
  resources: SolutionPlanResource[];
  nextTasks: SolutionTask[];
}

interface SolutionInstallation {
  id: string;
  status: string;
  upgradedFromVersion: string | null;
  resources: Array<{ stepId: string; resourceType: string; resourceId: string; name: string }>;
  lastError: string | null;
  nextTasks: SolutionTask[];
}

interface SolutionArtifact {
  schemaVersion: number;
  kind: string;
  packageId: string;
  version: string;
  name: string;
  category: string;
  description: string;
  basePackageId: string | null;
  basePackageVersion: string | null;
  requiredDriverIds: string[];
  products: unknown[];
  groups: unknown[];
  dashboardName: string;
  dashboardWidgets: unknown[];
  nextTasks: unknown[];
  digestSha256: string;
}

const resourceTypeLabels: Record<string, string> = {
  'product-profile': '产品草稿',
  'device-group': '设备分组',
  dashboard: '设备看板',
};

const operationLabels: Record<SolutionPlanResource['operation'], string> = {
  Create: '新增',
  Existing: '已完成',
  Preserve: '继承现有',
  Retain: '保留退出项',
};

const initialOverlay = {
  packageId: '',
  version: '1.0.0',
  name: '',
  category: 'IDC 与数据中心',
  description: '',
  dashboardName: '',
};

export function SolutionsPage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const [selected, setSelected] = useState<SolutionPackageSummary | null>(null);
  const [plan, setPlan] = useState<SolutionPlan | null>(null);
  const [installation, setInstallation] = useState<SolutionInstallation | null>(null);
  const [previewing, setPreviewing] = useState(false);
  const [submitting, setSubmitting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [importOpen, setImportOpen] = useState(false);
  const [importPayload, setImportPayload] = useState('');
  const [importResult, setImportResult] = useState<string | null>(null);
  const [overlayBase, setOverlayBase] = useState<SolutionPackageSummary | null>(null);
  const [overlayDraft, setOverlayDraft] = useState(initialOverlay);
  const packages = useApiQuery<SolutionPackageSummary[]>(
    (signal) => platform.api.request(`/api/v1/solutions/packages?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId],
    Boolean(tenantId),
  );

  async function loadPlan(item: SolutionPackageSummary, version = item.version) {
    setSelected(item);
    setPlan(null);
    setInstallation(null);
    setError(null);
    setPreviewing(true);
    try {
      const response = await platform.api.request<SolutionPlan>(
        `/api/v1/solutions/packages/${encodeURIComponent(item.packageId)}/plan?tenantId=${encodeURIComponent(tenantId)}&version=${encodeURIComponent(version)}`,
      );
      setPlan(response);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '模板预检失败');
    } finally {
      setPreviewing(false);
    }
  }

  async function install() {
    if (!selected || !plan?.installable) return;
    setSubmitting(true);
    setError(null);
    try {
      const response = await platform.api.request<SolutionInstallation>(
        `/api/v1/solutions/packages/${encodeURIComponent(selected.packageId)}/install?tenantId=${encodeURIComponent(tenantId)}&version=${encodeURIComponent(plan.version)}`,
        { method: 'POST' },
      );
      setInstallation(response);
      setPlan(await platform.api.request<SolutionPlan>(
        `/api/v1/solutions/packages/${encodeURIComponent(selected.packageId)}/plan?tenantId=${encodeURIComponent(tenantId)}&version=${encodeURIComponent(plan.version)}`,
      ));
      packages.reload();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '模板安装失败');
    } finally {
      setSubmitting(false);
    }
  }

  async function exportPackage(item: SolutionPackageSummary, version = item.version) {
    setError(null);
    try {
      const artifact = await platform.api.request<SolutionArtifact>(
        `/api/v1/solutions/packages/${encodeURIComponent(item.packageId)}/export?tenantId=${encodeURIComponent(tenantId)}&version=${encodeURIComponent(version)}`,
      );
      const url = URL.createObjectURL(new Blob([JSON.stringify(artifact, null, 2)], { type: 'application/json' }));
      const anchor = document.createElement('a');
      anchor.href = url;
      anchor.download = `${artifact.packageId}-${artifact.version}.iot-solution.json`;
      anchor.click();
      URL.revokeObjectURL(url);
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '模板导出失败');
    }
  }

  async function readImportFile(file: File | undefined) {
    if (!file) return;
    if (file.size > 512 * 1024) {
      setError('模板文件不能超过 512 KiB');
      return;
    }
    setImportPayload(await file.text());
    setImportResult(null);
    setError(null);
  }

  async function importPackage() {
    setSubmitting(true);
    setError(null);
    setImportResult(null);
    try {
      const artifact = JSON.parse(importPayload) as SolutionArtifact;
      const response = await platform.api.request<{ packageId: string; version: string; name: string; digestSha256: string }>(
        '/api/v1/solutions/packages/import',
        { method: 'POST', body: JSON.stringify({ tenantId, artifact }) },
      );
      setImportResult(`${response.name} v${response.version} 已导入，摘要 ${response.digestSha256.slice(0, 12)}…`);
      packages.reload();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '模板 JSON 无效或导入失败');
    } finally {
      setSubmitting(false);
    }
  }

  function openOverlay(item: SolutionPackageSummary) {
    setOverlayBase(item);
    setOverlayDraft({
      packageId: `${item.packageId}-customer`,
      version: '1.0.0',
      name: `${item.name} · 客户版`,
      category: item.category,
      description: `基于 ${item.name} v${item.version} 的客户差异包`,
      dashboardName: `${item.name}运维总览`,
    });
    setError(null);
  }

  async function createOverlay() {
    if (!overlayBase) return;
    setSubmitting(true);
    setError(null);
    try {
      await platform.api.request<SolutionArtifact>(
        `/api/v1/solutions/packages/${encodeURIComponent(overlayBase.packageId)}/overlays`,
        {
          method: 'POST',
          body: JSON.stringify({
            tenantId,
            baseVersion: overlayBase.version,
            ...overlayDraft,
            products: [],
            groups: [],
          }),
        },
      );
      setOverlayBase(null);
      packages.reload();
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : '客户差异包创建失败');
    } finally {
      setSubmitting(false);
    }
  }

  const close = () => {
    if (submitting) return;
    setSelected(null);
    setPlan(null);
    setInstallation(null);
    setError(null);
  };

  return <>
    <PageHeader
      title="方案模板"
      description="复用项目资源、分组与设备看板；行业内容按需安装"
      actions={<>
        <Button variant="secondary" onClick={() => { setImportOpen(true); setError(null); }}><Upload />导入模板</Button>
        <Button variant="secondary" onClick={packages.reload}><RefreshCw />刷新</Button>
      </>}
    />
    <Notice>升级只自动新增资源；已有产品、分组和看板一律继承，退出项保留，不覆盖现场修改。导入文件必须通过格式、引用和 SHA-256 摘要校验，且不能携带地址或密钥。</Notice>
    {error && !selected && !importOpen && !overlayBase ? <Notice tone="danger">{error}</Notice> : null}
    {packages.loading ? <div className="solution-package-grid" aria-label="加载中"><span className="solution-package-skeleton" /></div> : null}
    {packages.error ? <EmptyState label="模板加载失败" detail={packages.error} tone="danger" /> : null}
    {!packages.loading && !packages.error && (packages.data?.length ?? 0) === 0 ? <EmptyState label="暂无模板" detail="可导入平台导出的接入或看板模板包；核心平台不预设具体行业业务。" /> : null}
    <div className="solution-package-grid">
      {(packages.data ?? []).map((item) => <Card
        key={`${item.packageId}@${item.version}`}
        className="solution-package-card"
        title={item.name}
        description={`${item.category} · v${item.version}`}
        actions={item.upgradeAvailable
          ? <StatusText status="可升级" />
          : item.installationStatus ? <StatusText status={item.installationStatus} /> : <span className="solution-package-card__state">未安装</span>}
      >
        <p>{item.description}</p>
        <div className="solution-package-card__counts">
          <span><strong>{item.productCount}</strong> 个产品草稿</span>
          <span><strong>{item.groupCount}</strong> 个设备分组</span>
        </div>
        <div className="solution-package-card__meta">
          <span>{item.source === 'BuiltIn' ? '平台内置' : '组织导入'}</span>
          <span>{item.kind === 'CustomerOverlay' ? '客户差异包' : `${item.availableVersions.length} 个可用版本`}</span>
          {item.installedVersion ? <span>已安装 v{item.installedVersion}</span> : null}
        </div>
        <div className="solution-package-card__actions">
          <Button variant="secondary" size="small" onClick={() => void exportPackage(item)}><Download />导出</Button>
          {item.kind === 'Standard' ? <Button variant="secondary" size="small" onClick={() => openOverlay(item)}><PackagePlus />客户差异包</Button> : null}
          <Button variant={item.upgradeAvailable || !item.installationStatus ? 'primary' : 'secondary'} onClick={() => void loadPlan(item)}>
            {item.upgradeAvailable ? <Rocket /> : item.installationStatus === 'Completed' ? <CheckCircle2 /> : <LayoutTemplate />}
            {item.upgradeAvailable ? '预检升级' : item.installationStatus === 'Completed' ? '查看交付清单' : '预览并安装'}
          </Button>
        </div>
      </Card>)}
    </div>

    <Modal
      open={Boolean(selected)}
      title={selected?.name ?? ''}
      description={plan ? `${plan.kind === 'CustomerOverlay' ? '客户差异包' : plan.source === 'BuiltIn' ? '平台内置' : '组织导入'} · v${plan.version}` : ''}
      onClose={close}
      wide
      footer={<>
        <Button variant="secondary" onClick={close} disabled={submitting}>关闭</Button>
        {selected && plan ? <Button variant="secondary" onClick={() => void exportPackage(selected, plan.version)}><Download />导出此版本</Button> : null}
        {plan?.installable ? <Button onClick={() => void install()} disabled={submitting || previewing}>
          <Rocket />{submitting ? '正在执行' : plan.isUpgrade ? `升级到 v${plan.version}` : '安装到当前组织'}
        </Button> : null}
      </>}
    >
      {selected && selected.availableVersions.length > 1 ? <FormField label="目标版本" hint="切换版本会重新计算资源变化">
        <select value={plan?.version ?? selected.version} onChange={(event) => void loadPlan(selected, event.target.value)}>
          {selected.availableVersions.map((version) => <option key={version} value={version}>v{version}</option>)}
        </select>
      </FormField> : null}
      {previewing ? <div className="solution-preview-loading">正在检查版本、资源与驱动…</div> : null}
      {error ? <Notice tone="danger">{error}</Notice> : null}
      {plan ? <div className="solution-plan">
        {installation?.status === 'Completed' || plan.installationStatus === 'Completed'
          ? <Notice tone="success">{installation?.upgradedFromVersion ? `已从 v${installation.upgradedFromVersion} 安全升级。` : '安装已完成。'}重复执行不会创建重复资源。</Notice>
          : plan.isUpgrade
            ? <Notice tone="warning">从 v{plan.upgradeFromVersion} 升级：只创建新增项，已有资源和退出项都保留，不自动删除或覆盖。</Notice>
            : <Notice tone="warning">安装后仍需核对现场型号、发布产品、注册设备并配置告警；缺少驱动不会阻止先建立项目结构。</Notice>}

        <section>
          <header><div><strong>资源变更</strong><small>{plan.resources.length} 项；每项说明自动操作和保留原因</small></div></header>
          <div className="solution-resource-list">
            {plan.resources.map((resource) => <div key={resource.stepId}>
              <span><strong>{resource.name}</strong><small>{resourceTypeLabels[resource.resourceType] ?? resource.resourceType} · {resource.reason}</small></span>
              <StatusText status={operationLabels[resource.operation]} />
            </div>)}
          </div>
        </section>

        <section>
          <header><div><strong>驱动预检</strong><small>真实设备激活前必须具备对应 Gateway 驱动</small></div></header>
          <div className="solution-driver-list">
            {plan.drivers.map((driver) => <div key={driver.driverId}>
              <ShieldCheck />
              <span><strong className="mono-value">{driver.driverId}</strong><small>{driver.installedVersions.length ? `已上报 ${driver.installedVersions.join('、')}` : '当前没有活动 Gateway 上报此驱动'}</small></span>
              <StatusText status={driver.status} />
            </div>)}
          </div>
        </section>

        <section>
          <header><div><strong>交付后任务</strong><small>按顺序完成即可接入现场设备</small></div></header>
          <div className="solution-task-list">
            {plan.nextTasks.map((task, index) => <div key={task.taskId}>
              <b>{index + 1}</b>
              <span><strong>{task.title}</strong><small>{task.description}</small></span>
              <Button variant="ghost" size="small" onClick={() => { window.location.hash = `/${task.route}`; close(); }}>前往<ArrowRight /></Button>
            </div>)}
          </div>
        </section>
      </div> : null}
    </Modal>

    <Modal open={importOpen} title="导入模板包" description="只接受平台导出的 .iot-solution.json，服务端会重新校验摘要和所有引用。" onClose={() => !submitting && setImportOpen(false)} wide footer={<>
      <Button variant="secondary" onClick={() => setImportOpen(false)} disabled={submitting}>关闭</Button>
      <Button onClick={() => void importPackage()} disabled={submitting || !importPayload.trim()}><Upload />{submitting ? '校验中' : '校验并导入'}</Button>
    </>}>
      <div className="detail-stack">
        <FormField label="模板文件" hint="最大 512 KiB；不能覆盖平台内置版本" wide>
          <input type="file" accept="application/json,.json,.iot-solution.json" onChange={(event) => void readImportFile(event.target.files?.[0])} />
        </FormField>
        <FormField label="文件内容" hint="普通使用直接选择文件；内容仅用于审查" wide>
          <textarea className="json-editor" rows={12} value={importPayload} onChange={(event) => { setImportPayload(event.target.value); setImportResult(null); }} spellCheck={false} />
        </FormField>
        {importResult ? <Notice tone="success">{importResult}</Notice> : null}
        {error ? <Notice tone="danger">{error}</Notice> : null}
      </div>
    </Modal>

    <Modal open={Boolean(overlayBase)} title="创建客户差异包" description={overlayBase ? `继承 ${overlayBase.name} v${overlayBase.version} 的驱动、资源结构和交付流程` : ''} onClose={() => !submitting && setOverlayBase(null)} wide footer={<>
      <Button variant="secondary" onClick={() => setOverlayBase(null)} disabled={submitting}>取消</Button>
      <Button onClick={() => void createOverlay()} disabled={submitting || !overlayDraft.packageId.trim() || !overlayDraft.name.trim()}><PackagePlus />{submitting ? '创建中' : '创建差异包'}</Button>
    </>}>
      <Notice>差异包只调整业务名称、说明和默认看板名称；驱动、产品底座、组件结构和任务路由由服务端锁定，因此升级时仍能回到同一基础版本。</Notice>
      <div className="form-grid">
        <FormField label="差异包标识" hint="小写字母、数字和短横线"><input value={overlayDraft.packageId} onChange={(event) => setOverlayDraft({ ...overlayDraft, packageId: event.target.value })} /></FormField>
        <FormField label="版本"><input value={overlayDraft.version} onChange={(event) => setOverlayDraft({ ...overlayDraft, version: event.target.value })} /></FormField>
        <FormField label="名称"><input value={overlayDraft.name} onChange={(event) => setOverlayDraft({ ...overlayDraft, name: event.target.value })} /></FormField>
        <FormField label="分类"><input value={overlayDraft.category} onChange={(event) => setOverlayDraft({ ...overlayDraft, category: event.target.value })} /></FormField>
        <FormField label="默认看板名称"><input value={overlayDraft.dashboardName} onChange={(event) => setOverlayDraft({ ...overlayDraft, dashboardName: event.target.value })} /></FormField>
        <FormField label="说明" wide><textarea rows={3} value={overlayDraft.description} onChange={(event) => setOverlayDraft({ ...overlayDraft, description: event.target.value })} /></FormField>
      </div>
      {error ? <Notice tone="danger">{error}</Notice> : null}
    </Modal>
  </>;
}
