import { StatusBadge } from '@iot-platform/ui';

const workflowLabels: Record<string, string> = {
  Confirmed: '版本已核验', AlreadyCurrent: '已是目标版本', Submitted: '已提交命令', Verifying: '等待版本上报', Preparing: '准备下发', Paused: '已暂停', Stopping: '等待本批结束', Cancelling: '取消处理中',
  Healthy: '实际版本已确认', Installing: '安装中', PendingRestart: '等待网关重启', RolledBack: '已自动回滚', Saved: '已保存',
  Prepared: '待确认', Invalid: '预检未通过', Ready: '预检通过', Created: '已建档', Active: '已激活', NeedsAttention: '待处理', CompletedWithFailures: '部分完成', CreatingCredential: '准备接入',
  Enabled: '已启用', Disabled: '已停用', Archived: '已归档', Completed: '已完成', Queuing: '执行入队中',
  Pending: '待执行', Running: '执行中', Waiting: '等待结果', Succeeded: '已完成', Failed: '失败',
  ProviderAccepted: '服务商已受理', PartiallyAccepted: '部分号码已受理', Retrying: '等待重试', Sending: '发送中', Unknown: '结果未知',
  Expired: '已过期', Cancelled: '已取消', TimedOut: '已超时', Skipped: '已跳过', Queued: '已排队', Error: '配置或权限异常',
};
export function WorkflowStatus({ value }: { value: string }) {
  const tone = ['Enabled', 'Succeeded', 'Active', 'Confirmed', 'AlreadyCurrent', 'Healthy', 'Completed'].includes(value) ? 'healthy' : ['Failed', 'Error', 'TimedOut'].includes(value) ? 'danger'
    : ['Unknown', 'Retrying', 'Waiting', 'PartiallyAccepted', 'CompletedWithFailures', 'NeedsAttention', 'Paused'].includes(value) ? 'warning' : ['ProviderAccepted', 'Sending', 'Running', 'Pending', 'Queued', 'Queuing', 'Preparing', 'Submitted', 'Verifying', 'Installing', 'PendingRestart'].includes(value) ? 'info' : 'neutral';
  return <StatusBadge tone={tone}>{workflowLabels[value] ?? value}</StatusBadge>;
}
