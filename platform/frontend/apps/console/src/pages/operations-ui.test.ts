import { describe, expect, it } from 'vitest';
import { defaultWorkOrderDraft, validatePolicyStages, workOrderActionHint } from './operations-ui';

describe('operations UI helpers', () => {
  it('creates useful work order defaults from an alarm', () => {
    expect(defaultWorkOrderDraft({ alarmType: 'temperature.high', message: '机柜温度过高', severity: 'Critical' })).toEqual({
      title: '处置 temperature.high', description: '机柜温度过高', priority: 'Urgent', assignedTo: '',
    });
  });

  it('validates escalation order and distinct responder groups', () => {
    expect(validatePolicyStages([{ responderGroupId: 'a', afterMinutes: 0 }, { responderGroupId: 'b', afterMinutes: 10 }])).toBeNull();
    expect(validatePolicyStages([{ responderGroupId: 'a', afterMinutes: 0 }, { responderGroupId: 'a', afterMinutes: 10 }])).toContain('不同');
    expect(validatePolicyStages([{ responderGroupId: 'a', afterMinutes: 0 }, { responderGroupId: 'b', afterMinutes: 0 }])).toContain('递增');
  });

  it('explains the recovery gate before verification', () => {
    expect(workOrderActionHint('PendingVerification')).toContain('告警已经恢复');
  });
});
