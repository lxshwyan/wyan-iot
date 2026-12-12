import type { ReactNode } from 'react';
import { BellRing, Boxes, Cable, CheckCircle2, ChevronRight, Cpu, Gauge, Network, RadioTower, Route, ShieldCheck, TerminalSquare, Video, Workflow, Wrench } from 'lucide-react';
import { Card } from '@iot-platform/ui';
import { usePlatform, type DataRow } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import type { RouteId } from '../app/navigation';
import { LoadingTable, MetricCard, PageHeader } from '../components/ProductUI';

interface GuideStep {
  route: RouteId;
  label: string;
  output: string;
  icon: ReactNode;
}

interface GuideJourney {
  role: string;
  goal: string;
  accent: 'brand' | 'positive' | 'warning';
  steps: readonly GuideStep[];
}

const journeys: readonly GuideJourney[] = [
  {
    role: '设备开发者',
    goal: '把一种真实设备接进平台，并验证上下行',
    accent: 'brand',
    steps: [
      { route: 'product-templates', label: '选择接入模板', output: '匹配协议、点表与驱动', icon: <Cpu /> },
      { route: 'products', label: '发布产品版本', output: '核对物模型和连接参数', icon: <Boxes /> },
      { route: 'devices', label: '注册设备', output: '身份、凭证、连接配置', icon: <RadioTower /> },
      { route: 'diagnostics', label: '联调与预检', output: '报文、转换、耗时、错误', icon: <Network /> },
      { route: 'telemetry', label: '核对首次上报', output: '上报时间、属性值与质量', icon: <Gauge /> },
      { route: 'commands', label: '核对下行回执', output: '命令执行结果与设备回读', icon: <TerminalSquare /> },
    ],
  },
  {
    role: '项目实施人员',
    goal: '把 IDC 客户项目快速搭起来并形成运维闭环',
    accent: 'positive',
    steps: [
      { route: 'solutions', label: '安装方案模板', output: '项目资源与默认规则', icon: <Route /> },
      { route: 'assets', label: '导入 IDC 资产', output: '园区、机房、机柜、U 位', icon: <Cable /> },
      { route: 'devices', label: '绑定现场设备', output: 'UPS、空调、配电、传感器', icon: <RadioTower /> },
      { route: 'video', label: '接入视频资源', output: '通道、播放、录像、授权', icon: <Video /> },
      { route: 'rules', label: '配置联动规则', output: '告警、控制、通知', icon: <Workflow /> },
    ],
  },
  {
    role: '运维值班人员',
    goal: '从发现异常到确认恢复，保留完整证据',
    accent: 'warning',
    steps: [
      { route: 'overview', label: '发现设备异常', output: '离线、数据与实时事件', icon: <Gauge /> },
      { route: 'alarms', label: '确认告警', output: '级别、对象、升级策略', icon: <BellRing /> },
      { route: 'devices', label: '执行设备控制', output: '确认、超时、回执、回读', icon: <TerminalSquare /> },
      { route: 'maintenance', label: '完成运维处置', output: '配置、升级与任务记录', icon: <Wrench /> },
      { route: 'audit', label: '复核完整链路', output: '人员、时间、结果、关联 ID', icon: <ShieldCheck /> },
    ],
  },
];

export function GuidePage() {
  const platform = usePlatform();
  const tenantId = platform.tenantId;
  const summary = useApiQuery<DataRow>(
    (signal) => platform.api.request(`/api/v1/operations/summary?tenantId=${encodeURIComponent(tenantId)}`, { signal }),
    [platform.api, tenantId], Boolean(tenantId));
  const resources = summary.data?.resources as DataRow | undefined;
  const queues = summary.data?.queues as DataRow | undefined;

  return <>
    <PageHeader title="帮助中心" description="按角色查看设备接入、IDC 项目交付与运维闭环" actions={<a className="ui-button ui-button--primary" href="#/product-templates">选择接入模板</a>} />
    <LoadingTable loading={summary.loading} error={summary.error} onRetry={summary.reload}>
      <div className="guide-status-grid">
        <MetricCard label="已发布产品模型" value={String(resources?.publishedProducts ?? 0)} note="设备能力定义" tone="neutral" icon={<Boxes />} />
        <MetricCard label="已激活设备" value={String(resources?.activeDevices ?? 0)} note={`共 ${String(resources?.devices ?? 0)} 台`} tone="info" icon={<RadioTower />} />
        <MetricCard label="当前在线" value={String(resources?.onlineDevices ?? 0)} note={`离线 ${String(resources?.offlineDevices ?? 0)}`} tone="healthy" icon={<Gauge />} />
        <MetricCard label="待完成命令" value={String(Number(queues?.acceptedCommands ?? 0) + Number(queues?.runningCommands ?? 0))} note={`失败 ${String(queues?.failedCommands ?? 0)}`} tone={Number(queues?.failedCommands ?? 0) > 0 ? 'warning' : 'healthy'} icon={<TerminalSquare />} />
      </div>
    </LoadingTable>

    <section className="journey-grid" aria-label="平台业务流程">
      {journeys.map((journey) => <Card className="journey-card" key={journey.role}>
        <header className="journey-card__header" data-accent={journey.accent}>
          <span>{journey.role}</span>
          <strong>{journey.goal}</strong>
        </header>
        <ol className="journey-flow">
          {journey.steps.map((step, index) => <li key={`${step.route}-${index}`}>
            <a href={`#/${step.route}`}>
              <span className="journey-flow__icon">{step.icon}</span>
              <span><b>{index + 1}</b><strong>{step.label}</strong><small>{step.output}</small></span>
            </a>
            {index < journey.steps.length - 1 ? <ChevronRight aria-hidden="true" /> : <CheckCircle2 className="journey-flow__done" aria-hidden="true" />}
          </li>)}
        </ol>
      </Card>)}
    </section>

    <Card className="acceptance-map" title="交付完成的判断标准" description="不是页面能打开，而是四条链路都有真实结果">
      <a href="#/devices"><CheckCircle2 /><span><strong>设备可识别</strong><small>身份、产品、驱动、连接和在线状态明确</small></span></a>
      <a href="#/telemetry"><CheckCircle2 /><span><strong>上行可验证</strong><small>实时属性、历史数据、事件和原始来源可追溯</small></span></a>
      <a href="#/commands"><CheckCircle2 /><span><strong>下行可确认</strong><small>命令受理、设备回执、超时和失败原因完整</small></span></a>
      <a href="#/alarms"><CheckCircle2 /><span><strong>异常可闭环</strong><small>告警、通知、工单、恢复验证和审计相互关联</small></span></a>
    </Card>
  </>;
}
