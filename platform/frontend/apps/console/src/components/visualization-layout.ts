export interface VisualizationWidget { widgetId: string; type: string; title: string; x: number; y: number; width: number; height: number; configuration: Record<string, unknown>; }
export interface Visualization { id: string; tenantId: string; name: string; style: string; groupId: string | null; widgets: VisualizationWidget[]; revision: number; updatedAt?: string; }
export const visualizationStyles = [['Operations', '运维总览'], ['Monitoring', '监控大屏'], ['Field', '地图调度']] as const;
export const visualizationWidgets = [
  ['device-metric', '设备总数', 3, 2], ['online-metric', '在线设备', 3, 2], ['offline-metric', '离线设备', 3, 2], ['alarm-metric', '活动告警', 3, 2],
  ['device-map', '设备分布', 8, 6], ['device-list', '设备状态', 6, 5], ['alarm-list', '活动告警', 6, 5],
  ['telemetry-comparison', '多曲线对比', 8, 5], ['telemetry-value', '设备数值', 3, 2], ['telemetry-trend', '历史趋势', 8, 5], ['device-control', '设备控制', 4, 3],
] as const;
export function packWidgets(widgets: VisualizationWidget[]): VisualizationWidget[] {
  const occupied = new Set<string>();
  return widgets.map((widget) => {
    const width = Math.min(12, Math.max(1, Math.round(widget.width)));
    const height = Math.min(12, Math.max(1, Math.round(widget.height)));
    for (let y = 0; y <= 1000; y++) for (let x = 0; x <= 12 - width; x++) {
      const cells = Array.from({ length: height }, (_, dy) => Array.from({ length: width }, (_, dx) => `${x + dx},${y + dy}`)).flat();
      if (cells.some((cell) => occupied.has(cell))) continue;
      cells.forEach((cell) => occupied.add(cell));
      return { ...widget, x, y, width, height };
    }
    throw new Error('组件布局超出支持范围。');
  });
}
export function placeWidget(widgets: VisualizationWidget[], id: string, patch: Partial<Pick<VisualizationWidget, 'x' | 'y' | 'width' | 'height'>>): VisualizationWidget[] {
  const original = widgets.find(widget => widget.widgetId === id); if (!original) return widgets;
  const moved = { ...original, ...patch };
  moved.width = Math.max(1, Math.min(12, Math.round(moved.width))); moved.height = Math.max(1, Math.min(12, Math.round(moved.height)));
  moved.x = Math.max(0, Math.min(12 - moved.width, Math.round(moved.x))); moved.y = Math.max(0, Math.min(988, Math.round(moved.y)));
  const placed = [moved];
  const overlaps = (candidate: VisualizationWidget) => placed.some(item => candidate.x < item.x + item.width && candidate.x + candidate.width > item.x && candidate.y < item.y + item.height && candidate.y + candidate.height > item.y);
  for (const widget of widgets.filter(widget => widget.widgetId !== id)) {
    if (!overlaps(widget)) { placed.push(widget); continue; }
    let located = false;
    for (let y = 0; y <= 988 && !located; y++) for (let x = 0; x <= 12 - widget.width; x++) { const candidate = { ...widget, x, y }; if (!overlaps(candidate)) { placed.push(candidate); located = true; break; } }
    if (!located) throw new Error('组件布局超出支持范围。');
  }
  return widgets.map(widget => placed.find(item => item.widgetId === widget.widgetId)!);
}
export function createVisualizationWidgets(style: string): VisualizationWidget[] {
  const types = ['device-metric', 'online-metric', 'offline-metric', 'alarm-metric', ...(style === 'Operations' ? ['device-list', 'alarm-list'] : ['device-map', 'alarm-list', 'device-list'])];
  return packWidgets(types.map((type) => {
    const definition = visualizationWidgets.find((item) => item[0] === type)!;
    return { widgetId: crypto.randomUUID(), type, title: definition[1], width: style !== 'Operations' && type.endsWith('-list') ? 4 : definition[2], height: style !== 'Operations' && type.endsWith('-list') ? 3 : definition[3], x: 0, y: 0, configuration: {} };
  }));
}
export function parseVisualizationImport(value: unknown): Pick<Visualization, 'name' | 'style' | 'groupId' | 'widgets'> {
  if (!value || typeof value !== 'object') throw new Error('看板文件必须是 JSON 对象。');
  const row = value as Record<string, unknown>;
  if (row.schemaVersion !== 'iot.visualization.v1' || typeof row.name !== 'string' || row.name.length > 128 || !visualizationStyles.some(([style]) => style === row.style)
    || !Array.isArray(row.widgets) || row.widgets.length < 1 || row.widgets.length > 24) throw new Error('看板文件版本、名称、布局或组件数量无效。');
  const positioned = row.widgets.every(value => value && typeof value === 'object' && Number.isInteger((value as Record<string, unknown>).x) && Number.isInteger((value as Record<string, unknown>).y));
  const widgets = row.widgets.map((value): VisualizationWidget => {
    if (!value || typeof value !== 'object') throw new Error('组件格式无效。');
    const widget = value as Record<string, unknown>;
    if (!visualizationWidgets.some(([type]) => type === widget.type) || typeof widget.title !== 'string' || !widget.title.trim() || widget.title.length > 128
      || !Number.isInteger(widget.width) || !Number.isInteger(widget.height) || Number(widget.width) < 1 || Number(widget.width) > 12 || Number(widget.height) < 1 || Number(widget.height) > 12
      || !widget.configuration || typeof widget.configuration !== 'object' || Array.isArray(widget.configuration)) throw new Error('组件类型、标题、尺寸或配置无效。');
    return { widgetId: crypto.randomUUID(), type: String(widget.type), title: widget.title, width: Number(widget.width), height: Number(widget.height), x: positioned ? Number(widget.x) : 0, y: positioned ? Number(widget.y) : 0, configuration: widget.configuration as Record<string, unknown> };
  });
  if (positioned) {
    const cells = new Set<string>();
    for (const widget of widgets) {
      if (widget.x < 0 || widget.y < 0 || widget.x + widget.width > 12 || widget.y + widget.height > 1000) throw new Error('看板组件位置超出网格。');
      for (let x = widget.x; x < widget.x + widget.width; x++) for (let y = widget.y; y < widget.y + widget.height; y++) { if (cells.has(`${x},${y}`)) throw new Error('看板组件位置重叠。'); cells.add(`${x},${y}`); }
    }
  }
  return { name: row.name, style: String(row.style), groupId: typeof row.groupId === 'string' ? row.groupId : null, widgets: positioned ? widgets : packWidgets(widgets) };
}
