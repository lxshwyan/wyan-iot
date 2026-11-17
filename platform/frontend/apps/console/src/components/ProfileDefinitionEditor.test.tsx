import { renderToStaticMarkup } from 'react-dom/server';
import { describe, expect, it } from 'vitest';
import { ProfileDefinitionEditor } from './ProfileDefinitionEditor';

describe('ProfileDefinitionEditor', () => {
  it('presents the standard property, function and event model', () => {
    const definition = JSON.stringify({
      properties: [
        { pointId: 'power.enabled', name: '电源开关', dataType: 'Boolean', accessMode: 'ReadWrite' },
        { pointId: 'temperature', name: '温度', dataType: 'Decimal', accessMode: 'Read' },
      ],
      functions: [{ functionId: 'power.set', name: '设置电源', inputSchema: '{}' }],
      events: [{ eventType: 'alarm.raised', name: '告警触发', payloadSchema: '{}' }],
    });

    const html = renderToStaticMarkup(
      <ProfileDefinitionEditor value={definition} onChange={() => undefined} mode="capabilities" />,
    );

    expect(html).toContain('<span>属性</span><strong>2</strong>');
    expect(html).toContain('<span>功能</span><strong>1</strong>');
    expect(html).toContain('<span>事件</span><strong>1</strong>');
    expect(html).toContain('采集方式');
    expect(html).toContain('读写模式');
    expect(html).not.toContain('>遥测<');
    expect(html).not.toContain('>命令<');
  });
});
