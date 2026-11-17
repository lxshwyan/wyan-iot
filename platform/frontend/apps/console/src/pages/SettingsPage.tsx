import { Card } from '@iot-platform/ui';
import { usePlatform } from '../app/PlatformContext';
import { useApiQuery } from '../app/useApiQuery';
import { FormField, Notice, PageHeader } from '../components/ProductUI';

export function SettingsPage() {
  const platform = usePlatform();
  const runtime = useApiQuery<{ runtime: { persistenceProvider: string; simulatedDeviceReplies: boolean; centralCommandWorkerEnabled: boolean } }>((signal) => platform.api.request('/api/v1/configuration/public', { signal }), [platform.api]);
  return (
    <>
      <PageHeader title="系统设置" description="品牌外观、主题密度与系统信息" />
      <div className="settings-grid">
        <Card title="品牌外观" description="仅改变展示，不影响业务模块">
          <div className="form-grid settings-form">
            <FormField label="产品名称" wide><input value={platform.productName} maxLength={40} onChange={(event) => platform.setProductName(event.target.value)} /></FormField>
            <FormField label="界面主题"><select value={platform.theme} onChange={(event) => platform.setTheme(event.target.value)}><option value="light">明亮</option><option value="ocean">深海蓝</option><option value="dark">暗色</option></select></FormField>
            <FormField label="内容密度"><select value={platform.density} onChange={(event) => platform.setDensity(event.target.value)}><option value="comfortable">舒适</option><option value="compact">紧凑</option></select></FormField>
          </div>
        </Card>
        <Card title="系统信息" description="当前运行配置">
          <dl className="definition-list">
            <div><dt>身份提供方</dt><dd>{platform.identityProvider || '检查中'}</dd></div>
            <div><dt>当前组织</dt><dd>{platform.tenant?.name ?? '暂无'}</dd></div>
            <div><dt>API 版本</dt><dd>{platform.health?.version ?? '暂无'}</dd></div>
            <div><dt>实时连接</dt><dd>{platform.realtimeState}</dd></div>
            <div><dt>数据存储</dt><dd>{runtime.data?.runtime?.persistenceProvider ?? '检查中'}</dd></div>
            <div><dt>设备控制回执</dt><dd>{runtime.data ? runtime.data.runtime?.simulatedDeviceReplies ? '测试模拟回执' : '等待真实设备回执' : '检查中'}</dd></div>
          </dl>
          {runtime.data?.runtime?.simulatedDeviceReplies ? <Notice tone="warning">当前明确启用了测试模拟回执，请在接入真实设备前关闭 Simulator 并配置 DeviceGateway。</Notice> : null}
          {runtime.error ? <Notice tone="danger">{runtime.error}</Notice> : null}
          <a href="./third-party.html">开源组件与地图署名</a>
        </Card>
      </div>
    </>
  );
}
