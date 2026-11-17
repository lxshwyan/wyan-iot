import { describe, expect, it } from 'vitest';
import { commissioningStageLabel, diagnosticOperationLabel } from './DiagnosticsPage';

describe('diagnosticOperationLabel', () => {
  it('renders both numeric API enums and named enum values as business labels', () => {
    expect(diagnosticOperationLabel(1)).toBe('轮询');
    expect(diagnosticOperationLabel('Push')).toBe('主动上报');
    expect(diagnosticOperationLabel(3)).toBe('命令下发');
    expect(diagnosticOperationLabel('Readback')).toBe('状态回读');
  });

  it('renders commissioning stage names as operator-facing labels', () => {
    expect(commissioningStageLabel('ConfigurationPrecheck')).toBe('配置预检');
    expect(commissioningStageLabel('Discovery')).toBe('设备发现');
    expect(commissioningStageLabel(6)).toBe('设备发现');
    expect(commissioningStageLabel('PointRead')).toBe('真实点位读取');
    expect(commissioningStageLabel('CommandRoundtrip')).toBe('命令与回读');
  });
});
