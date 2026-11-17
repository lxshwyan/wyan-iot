import type { DataRow } from '../app/PlatformContext';
import { isHighRiskFunction, profileFunctions } from '../components/ProfileCapabilities';
import { validateSchemaValue, type JsonObject } from '../components/SchemaForm';

export interface SceneSchedule { kind: string; timeZone: string; localTime: string; daysOfWeek: number[]; at: string | null; intervalSeconds: number; misfirePolicy: string; }
export interface SceneCondition { deviceId: string; kind: string; pointId: string | null; operator: string; threshold: number; maximumAgeSeconds: number; geofenceId?: string | null; }
export interface SceneAction { actionId: string; kind: string; name: string; deviceId: string | null; functionId: string | null; parameters: JsonObject; channelId: string | null; message: string; severity: string; allowHighRisk: boolean; }
export interface SceneDefinition { name: string; trigger: string; schedule: SceneSchedule | null; conditions: SceneCondition[]; matchMode: string; actions: SceneAction[]; cooldownSeconds: number; repeatWhileMatched: boolean; continueOnFailure: boolean; executionTimeoutSeconds: number; durationSeconds: number; }
export interface SceneState extends DataRow { definition: SceneDefinition; enabled: boolean; nextScheduledAt: string | null; lastTriggeredAt: string | null; lastError: string | null; }
export interface SceneActionResult extends DataRow { actionId: string; name: string; kind: string; status: string; referenceId: string | null; detail: string | null; attempt: number; updatedAt: string | null; }
export interface SceneExecution extends DataRow { sceneId: string; sceneName: string; scheduledAt: string; deadline: string; actions: SceneActionResult[]; triggerReason: string; completedAt: string | null; }
export interface SceneDraft { id: string; revision: number; enabled: boolean; definition: SceneDefinition; }
export const defaultSchedule = (): SceneSchedule => ({ kind: 'Daily', timeZone: 'Asia/Shanghai', localTime: '09:00', daysOfWeek: [1, 2, 3, 4, 5], at: null, intervalSeconds: 300, misfirePolicy: 'RunOnce' });
export const newScene = (): SceneDraft => ({ id: '', revision: 0, enabled: false, definition: { name: '', trigger: 'Manual', schedule: null, conditions: [], matchMode: 'All', actions: [], cooldownSeconds: 300, repeatWhileMatched: false, continueOnFailure: false, executionTimeoutSeconds: 600, durationSeconds: 0 } });
export const newSceneAction = (kind: string): SceneAction => ({ actionId: crypto.randomUUID(), kind, name: ({ Command: '设备控制', Alarm: '创建告警', Notification: '发送通知' })[kind] ?? kind, deviceId: null, functionId: null, parameters: {}, channelId: null, message: '', severity: 'Warning', allowHighRisk: false });
export function validateSceneDraft(draft: SceneDraft, devices: DataRow[], profiles: DataRow[]): string | null {
  const def = draft.definition;
  if (!def.name.trim()) return '请填写场景名称。';
  if (!def.actions.length) return '请添加至少一个执行动作。';
  if (def.trigger === 'Condition' && !def.conditions.length) return '请添加触发条件。';
  for (const [index, condition] of def.conditions.entries()) {
    if (!condition.deviceId || condition.kind === 'Property' && !condition.pointId || condition.kind === 'Geofence' && !condition.geofenceId) return `请完善第 ${index + 1} 个条件的设备和点位。`;
  }
  for (const [index, action] of def.actions.entries()) {
    if (!action.name.trim() || (action.kind === 'Notification' ? !action.channelId : !action.deviceId)) return `请完善第 ${index + 1} 个动作的目标。`;
    if (action.kind !== 'Command') continue;
    const device = devices.find((item) => item.id === action.deviceId); const profile = profiles.find((item) => item.id === device?.productProfileId);
    const fn = profileFunctions(profile).find((item) => item.functionId === action.functionId);
    if (!fn) return `请选择第 ${index + 1} 个动作的设备功能。`;
    const issues = validateSchemaValue(fn.inputSchema, action.parameters); if (issues.length) return issues.join('；');
    if (isHighRiskFunction(fn) && !action.allowHighRisk) return `请确认是否允许自动执行“${action.name}”高风险功能。`;
  }
  return null;
}
