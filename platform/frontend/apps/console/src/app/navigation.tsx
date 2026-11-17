import {
  Activity,
  CalendarClock,
  ChartSpline,
  BellRing,
  BarChart3,
  Boxes,
  Cable,
  CircleGauge,
  Cpu,
  Database,
  BookOpenCheck,
  LayoutTemplate,
  Network,
  PlugZap,
  RadioTower,
  ScrollText,
  Video,
  Settings2,
  Tags,
  TerminalSquare,
  UsersRound,
  Workflow,
  Wrench,
  MapPinned,
  PanelsTopLeft,
} from 'lucide-react';
import type { NavigationGroup, NavigationItem } from '@iot-platform/app-shell';

export type RouteId =
  | 'overview'
  | 'geofences'
  | 'map'
  | 'visualizations'
  | 'thing-models'
  | 'products'
  | 'product-templates'
  | 'solutions'
  | 'device-imports'
  | 'devices'
  | 'assets'
  | 'video'
  | 'groups'
  | 'telemetry-queries'
  | 'telemetry'
  | 'commands'
  | 'maintenance'
  | 'rules'
  | 'alarms'
  | 'notifications'
  | 'notification-channels'
  | 'scenes'
  | 'driver-packages'
  | 'drivers'
  | 'integrations'
  | 'access'
  | 'audit'
  | 'diagnostics'
  | 'guide'
  | 'settings';

export const navigation: readonly NavigationGroup[] = [
  {
    id: 'devices', accent: 'blue', label: '设备接入', icon: <PlugZap />, items: [
      { id: 'overview', label: '设备看板', description: '在线、上报、控制与异常', icon: <CircleGauge /> },
      { id: 'map', label: '设备地图', description: '设备坐标、实时位置与分组分布', icon: <MapPinned /> },
      { id: 'visualizations', label: '可视化', description: '可配置看板、监控大屏与地图调度', icon: <PanelsTopLeft /> },
      { id: 'products', label: '产品管理', description: '产品、物模型、接入配置与版本', icon: <Boxes /> },
      { id: 'product-templates', label: '产品模板', description: '可复用物模型、驱动与接入默认值', icon: <LayoutTemplate /> },
      { id: 'devices', label: '设备管理', description: '直连设备、网关与子设备', icon: <RadioTower /> },
      { id: 'groups', label: '分组与标签', description: '多级分组、标签与设备范围', icon: <Tags /> },
    ],
  },
  {
    id: 'data', accent: 'teal', label: '数据与控制', icon: <Database />, items: [
      { id: 'telemetry', label: '设备数据', description: '最新状态、历史、聚合与影子', icon: <BarChart3 /> },
      { id: 'telemetry-queries', label: '曲线对比', description: '多设备曲线、动态分组与保存查询', icon: <ChartSpline /> },
      { id: 'commands', label: '设备控制', description: '单设备与批量功能调用回执', icon: <TerminalSquare /> },
      { id: 'alarms', label: '告警工单', description: '告警处置、升级与恢复验证', icon: <BellRing /> },
      { id: 'scenes', label: '自动化场景', description: '定时、无数据、跨设备条件与逐动作结果', icon: <CalendarClock /> },
      { id: 'rules', label: '规则联动', description: '点位条件、告警与设备动作', icon: <Workflow /> },
      { id: 'notifications', label: '通知策略', description: '通知记录、响应组与升级策略', icon: <Activity /> },
    ],
  },
  {
    id: 'operations', accent: 'amber', label: '运维与扩展', icon: <Wrench />, items: [
      { id: 'maintenance', label: '升级与配置', description: '固件、OTA 与远程配置', icon: <Wrench /> },
      { id: 'diagnostics', label: '接入诊断', description: '连接预检、设备 Trace 与现场调试', icon: <Network /> },
      { id: 'solutions', label: '方案模板', description: '项目资源包、看板与可选扩展', icon: <LayoutTemplate /> },
      { id: 'video', label: '视频服务', description: '可选媒体节点、通道、录像与播放', icon: <Video /> },
    ],
  },
  {
    id: 'connectivity', accent: 'violet', label: '接入与开放', icon: <Cable />, items: [
      { id: 'drivers', label: '驱动与协议', description: '驱动包、运行时与诊断', icon: <Cpu /> },
      { id: 'notification-channels', label: '通知渠道', description: '邮件、企业消息、短信与投递回执', icon: <BellRing /> },
      { id: 'integrations', label: '开放集成', description: 'API 客户端与 Webhook', icon: <Cable /> },
    ],
  },
  {
    id: 'system', accent: 'slate', label: '系统管理', icon: <Settings2 />, items: [
      { id: 'access', label: '成员与权限', description: '成员、角色和资源授权', icon: <UsersRound /> },
      { id: 'audit', label: '审计日志', description: '操作结果与关联链路', icon: <ScrollText /> },
      { id: 'settings', label: '系统设置', description: '品牌、主题与运行参数', icon: <Settings2 /> },
      { id: 'guide', label: '帮助中心', description: '角色流程、能力地图与交付标准', icon: <BookOpenCheck /> },
    ],
  },
] as const;

export const routeTitles: Record<RouteId, [string, string]> = {
  overview: ['设备看板', '设备在线、数据上报、控制回执与异常'],
  map: ['设备地图', '设备坐标与实时位置'],
  visualizations: ['可视化', '可配置看板与监控大屏'],
  solutions: ['方案模板', '项目资源包、看板模板与可选扩展'],
  'thing-models': ['产品管理', '旧物模型地址兼容入口'],
  products: ['产品管理', '产品、物模型、接入配置与版本'],
  'product-templates': ['产品模板', '物模型、驱动和接入默认值'],
  devices: ['设备管理', '设备、网关、子设备与连接状态'],
  assets: ['IDC 资产', '园区、机房、机柜、U 位与设备位置'],
  video: ['视频监控', '摄像头通道、实时播放、录像与短期授权'],
  groups: ['分组与标签', '多级设备范围、标签与批量选择'],
  telemetry: ['设备数据查询', '跨设备最新状态、历史、聚合与影子'],
  commands: ['设备控制', '单设备与批量任务、功能调用与执行回执'],
  maintenance: ['升级与配置', '固件包、OTA 批次与远程配置'],
  rules: ['自动化规则', '监测条件、告警和设备联动'],
  alarms: ['告警工单', '告警升级、处置工单与恢复验证'],
  'driver-packages': ['驱动包与部署', '签名、网关部署与回滚结果'],
  geofences: ['电子围栏', '位置范围与出入联动'],
  'telemetry-queries': ['曲线对比', '多设备与动态分组历史对比'],
  'device-imports': ['设备导入', '文件预检与逐行处理结果'],
  scenes: ['自动化场景', '定时、条件、多动作与执行结果'],
  'notification-channels': ['通知渠道', '渠道配置、测试与投递记录'],
  notifications: ['通知策略', '通知记录、响应组与升级策略'],
  drivers: ['驱动与协议', '协议适配、插件清单与运行诊断'],
  integrations: ['开放集成', '客户端凭证、Scope 与可靠推送'],
  access: ['组织与权限', '成员、角色及资源级访问控制'],
  audit: ['审计日志', '关键操作、授权结果与关联链路'],
  diagnostics: ['接入诊断', '连接预检、限时设备 Trace 与现场调试'],
  guide: ['帮助中心', '角色流程、能力地图与交付标准'],
  settings: ['系统设置', '品牌外观、主题密度与系统信息'],
};

export const routeIds = new Set<RouteId>(Object.keys(routeTitles) as RouteId[]);

export function resolveNavigationRoute(route: RouteId): { group?: NavigationGroup; item?: NavigationItem } {
  const navigationRoute = route === 'thing-models' ? 'products' : route;
  for (const group of navigation) {
    const item = group.items.find((candidate) => candidate.id === navigationRoute);
    if (item) return { group, item };
  }
  return {};
}
