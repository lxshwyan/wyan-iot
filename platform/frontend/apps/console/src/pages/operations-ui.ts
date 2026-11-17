import type { DataRow } from '../app/PlatformContext';

export interface WorkOrderDraft {
  title: string;
  description: string;
  priority: string;
  assignedTo: string;
}

export interface PolicyStageDraft {
  responderGroupId: string;
  afterMinutes: number;
}

export function defaultWorkOrderDraft(alarm?: DataRow | null): WorkOrderDraft {
  const severity = String(alarm?.severity ?? 'Info');
  return {
    title: alarm ? `处置 ${String(alarm.alarmType ?? '设备告警')}` : '',
    description: alarm ? String(alarm.message ?? '') : '',
    priority: severity === 'Critical' ? 'Urgent' : severity === 'Warning' ? 'High' : 'Normal',
    assignedTo: '',
  };
}

export function workOrderActionHint(status: string): string {
  return ({
    Open: '待值班人员受理，受理后责任人固定。',
    Accepted: '已明确责任人，可以开始现场或远程处理。',
    InProgress: '处理完成后填写结果并提交复核。',
    PendingVerification: '只有设备告警已经恢复，才能验证关闭。',
    Closed: '处置已闭环；发现问题可填写原因后重开。',
    Cancelled: '工单已取消。',
  } as Record<string, string>)[status] ?? '工单状态未知。';
}

export function validatePolicyStages(stages: PolicyStageDraft[]): string | null {
  if (stages.length < 1 || stages.length > 3) return '升级策略需要 1 到 3 个阶段。';
  if (!stages[0]?.responderGroupId) return '请选择第一级响应组。';
  if (stages[0]?.afterMinutes !== 0) return '第一级必须立即通知。';
  const groups = new Set<string>();
  let previous = -1;
  for (const [index, stage] of stages.entries()) {
    if (!stage.responderGroupId) return `请选择第 ${index + 1} 级响应组。`;
    if (groups.has(stage.responderGroupId)) return '每个升级阶段必须使用不同的响应组。';
    if (stage.afterMinutes < 0 || stage.afterMinutes > 1440) return '升级延时必须在 0 到 1440 分钟之间。';
    if (index > 0 && stage.afterMinutes <= previous) return '后续阶段的延时必须严格递增。';
    groups.add(stage.responderGroupId);
    previous = stage.afterMinutes;
  }
  return null;
}
