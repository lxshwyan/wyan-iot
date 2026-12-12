# 微言物联网平台

面向中小项目的 .NET 物联网平台：设备接入、产品与物模型、采集与历史、控制回读、规则告警、地图和看板。

当前为 **0.1.x 预发布版本**。软件链路已有实现；协议对端验证、具体型号实机认证和生产容量分别记录在[兼容性清单](platform/docs/COMPATIBILITY.md)，不能相互替代。

## 先体验园区设备运维大屏

[下载单文件演示](https://raw.githubusercontent.com/lxshwyan/wyan-iot/main/platform/examples/campus-operations/index.html)后保存为 HTML，用浏览器打开即可。打开「重点设备 → 空压机 07」可以查看振动趋势、确认告警、填写处理说明并模拟复测，移动终端支持楼层定位与轨迹回放。数据在浏览器内模拟，刷新后重置，无需启动平台。构建和测试见[演示源码](platform/examples/campus-operations/README.md)。

## 本地启动

需要 Python 3.10+、Node.js 26、pnpm 11.9.0，以及已启动的 Docker。无需本机安装 .NET；构建脚本可使用官方 .NET 10 SDK 容器。

```sh
# 如果尚未安装项目指定的 pnpm
npm install --global pnpm@11.9.0

# 在解压后的源码根目录执行
python3 platform/scripts/local.py doctor
python3 platform/scripts/local.py start
```

打开 <http://127.0.0.1:5183/>。首次构建需要访问 npm、NuGet 与官方容器镜像仓库。默认使用本地开发身份、持久化 PostgreSQL 和真实 DeviceGateway，不自动生成设备或控制成功回执。

首次使用、停止、日志、备份、端口冲突和第一台设备见[快速开始](platform/docs/QUICKSTART.md)。本地开发身份只用于本机；正式部署使用自己的 [OIDC/Casdoor](platform/docs/CASDOOR.md) 和 HTTPS 入口。

## 开发与使用

| 目的 | 入口 |
|---|---|
| 产品能力与设备接入 | [平台说明](platform/README.md)、[设备指南](platform/docs/DEVICE-ONBOARDING.md) |
| 文档与架构 | [文档中心](platform/docs/README.md)、[架构](platform/docs/ARCHITECTURE.md) |
| 开发、验证和扩展驱动 | [开发指南](platform/docs/DEVELOPMENT.md)、[驱动 SDK](platform/docs/DRIVER-SDK.md) |
| 部署、升级和恢复 | [部署](platform/docs/DEPLOYMENT.md)、[运维](platform/docs/OPERATIONS.md) |
| 贡献与安全报告 | [贡献指南](CONTRIBUTING.md)、[安全策略](SECURITY.md) |
| 开源交付与依赖许可 | [交付说明](platform/docs/OPEN-SOURCE.md)、[第三方声明](THIRD_PARTY_NOTICES.md) |

```sh
./platform/scripts/check.sh --platform-only
```

源码使用 [Apache-2.0](LICENSE)。第三方依赖保持各自许可证。独立开源源码包包含 `platform/` 及所需文档，不携带原仓库的 IDC 生产部署、Git 历史、本地实例、密钥或数据库。
