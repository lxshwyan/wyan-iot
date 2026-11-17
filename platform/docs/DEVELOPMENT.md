# 二次开发指南

本文面向修改平台本身、增加业务模块、页面、数据库或部署适配器的开发者。设备型号和协议扩展优先阅读[设备接入指南](DEVICE-ONBOARDING.md)和[驱动开发与插件规范](DRIVER-SDK.md)。

## 1. 工程结构

```text
platform/
├── backend/
│   ├── src/BuildingBlocks/     公共领域、应用、合同、驱动和观测边界
│   ├── src/Modules/            业务领域与应用用例
│   ├── src/Adapters/           数据库、身份、消息、协议和厂商适配器
│   ├── src/Hosts/              WebApi、Worker、DeviceGateway、Migration
│   │   └── IoTPlatform.WebApi/ Features按业务分组；Security/Infrastructure/Realtime/Workers共用
│   └── tests/                  模块、API、适配器、架构和数据库测试
├── frontend/
│   ├── apps/console/           管理控制台；app数据/会话，pages业务，components显示
│   └── packages/               UI、主题、Shell、认证、API、实时通信
├── deploy/                     可组合 Compose Profile
├── scripts/                    构建、迁移、备份和质量检查
└── docs/                       最终产品与开发文档
```

仓库根目录是独立的 IDC 三维展示应用，除非任务明确要求，不应把平台业务实现写入根应用。

## 2. 依赖方向

```text
Hosts / HTTP / Workers
        ↓
Application + Contracts
        ↓
Domain / BuildingBlocks.Domain
        ↑
Adapters / Infrastructure
```

- Domain 不知道 ASP.NET Core、ORM、MQTT、SignalR、Casdoor 或厂商 SDK；
- Application 定义端口，不引用具体 Adapter；
- 模块不能直接读另一个模块的数据表；
- 跨模块同步协作使用最小应用接口，异步协作使用版本化事件/Outbox；
- 公开 API 不能暴露 ORM 实体或第三方 SDK 类型。

模块职责见[系统架构](ARCHITECTURE.md)。

## 3. 需求应该改哪里

| 需求 | 应修改 | 通常不应修改 |
|---|---|---|
| 新设备型号/点表 | Product Profile/模板 | Devices Core、页面型号分支 |
| 新协议 | Driver Adapter/Gateway 插件 | WebApi、规则、页面 |
| 新行业项目起点 | Solution Package | 复制客户后端 |
| 新数据库 | Persistence Adapter、Migration、契约测试 | Domain/Application |
| 新业务领域 | 新 Module + 最小公开端口 | 相邻模块的数据表 |
| 新后台页面 | 所属 Feature + API Client | `packages/ui` 业务逻辑 |
| 新通用组件 | `packages/ui` + design tokens | 页面复制样式 |
| 客户品牌 | Theme/租户设置 | 客户专属页面分支 |
| 新身份服务 | Identity Adapter | 租户授权领域 |

## 4. 变更流程

开始前写清目标、负责模块、允许路径、公共合同/数据/部署变化、失败关闭方式和验证命令。以下变化必须新增 ADR：

- 新数据库、中间件、云服务或核心依赖；
- 模块职责、依赖方向或数据所有权；
- 公共 API、事件或驱动合同兼容策略；
- 部署拓扑或安全模型；
- 替换架构中的默认方案。

实现时先扩展稳定端口，再写适配器和组合根；行为变化必须包含失败路径测试。完成时同步最终文档，不维护工作日志或阶段状态文档。

Host路由和跨模块编排进入所属`Features/<领域>`，不能继续平铺在Program旁或借用其他端点类的工具方法。公开路由、命名空间和错误语义不能因移动文件而改变。前端的共享数据合同/分页属于`app`或API包，状态和表单属于`components`；业务不同但恰好几行相似的授权/查询不强行合并。完整目录责任见[后端入口](../backend/README.md)与[前端入口](../frontend/README.md)。

## 5. 数据库变化

- 已发布迁移禁止修改，只能新增顺序迁移；
- 使用独立 Migration Host，WebApi 不自动改表；
- 采用 expand/contract，先兼容双版本再移除旧结构；
- 约束、唯一性、租户隔离、并发和只追加语义要有真实数据库契约测试；
- 测试脚本会重建测试库，绝不能指向开发、预生产或生产库；
- 新数据库必须实现全部 Store、Migration、备份恢复和容量验证后才能列为支持。

## 6. 依赖准入

内建功能或现有依赖能解决时不新增包。新依赖必须记录用途、锁定版本、许可证、运行影响、故障边界、替代方案、安全渠道和退出成本。可选能力不得成为 Core 的启动依赖，依赖大版本升级与业务功能分开提交。

当前依赖版本以 `Directory.Packages.props`、`pnpm-lock.yaml` 和 Compose 镜像摘要为准，不在文档复制易过期清单。

## 7. 前端规则

- 业务 Feature 不进入 `ui`、`themes` 或 `app-shell`；
- 页面通过 API Client 获取数据，通过 realtime 端口接收增量，不直连内部 MQTT；设备主列表使用服务端分页，参考游标集合使用 requestAll，不能丢弃 nextCursor/hasMore；
- Manifest/Profile Schema 驱动配置，不写协议或型号特例；
- 使用语义 Token，主题不复制页面；当前控制台采用 TDesign 配色和控件层级，保留既有共享 UI 包；
- 资源页遵循“标题/主操作 → 摘要 → 筛选 → 列表 → 详情”；标题不堆叠重复说明，表单、错误、状态和分页共用 ProductUI；
- 危险操作独立确认，命令展示业务终态而不是 HTTP 成功；
- 弹窗包含焦点约束、Escape、背景滚动锁定和错误就近提示；
- 至少验证桌面、900px 以下、390px 手机、明/暗主题、键盘、空/错/无权状态；
- 业务正文、表格和输入保持 14px 可读基线，辅助信息不低于 13px。

## 8. 本地检查

从仓库根目录运行总门禁：

```sh
./platform/scripts/check.sh
```

独立平台源码包或只修改平台时运行 `./platform/scripts/check.sh --platform-only`；未携带 IDC 应用的源码包默认也只检查平台。脚本支持无 `.git` 的源码解压目录。

修改启动、交付或依赖时，还会检查 `platform/tests/tooling`、公开文件边界和依赖清单。依赖变更先安装/还原，再运行 `python3 platform/scripts/audit-licenses.py` 更新证据；详见[开源交付](OPEN-SOURCE.md)。

后端提交各项目的 `packages.lock.json`，本地启动与总检查使用 `restore --locked-mode`。有意更新 NuGet 依赖时先修改集中版本，再运行 `./platform/scripts/dotnet.sh restore platform/backend/IoTPlatform.sln --force-evaluate -p:RestoreLockedMode=false`，审核锁文件变化并重新生成许可证据。

分层命令：

```sh
# 根目录 IDC 展示应用
npm test
npm run test:deploy
npm run build

# 平台后端
./platform/scripts/dotnet.sh restore platform/backend/IoTPlatform.sln
./platform/scripts/dotnet.sh build platform/backend/IoTPlatform.sln --no-restore
./platform/scripts/dotnet.sh format platform/backend/IoTPlatform.sln --verify-no-changes --no-restore
./platform/scripts/dotnet.sh test platform/backend/IoTPlatform.sln --no-build

# 真实 PostgreSQL 契约
./platform/scripts/test-postgres.sh

# 平台前端
pnpm --dir platform/frontend install --frozen-lockfile
pnpm --dir platform/frontend check
```

性能报告必须记录代码版本、设备/点位/周期、硬件资源、数据库配置、吞吐、P50/P95/P99、错误率、积压和内存/GC。单个空连接数字不是容量证明。

## 9. Pull Request 完成定义

- 功能和失败路径有自动验证；
- 模块依赖方向未被破坏；
- API、事件、Profile、Driver Contract 和数据兼容性已说明；
- 新依赖和许可证已说明；
- Migration、灰度、关闭和回滚策略完整；
- 相关最终文档已更新；
- 没有 Secret、客户数据、现场报文或无关改动；
- “适配器存在”和“硬件通过”没有混写。

贡献许可和安全报告方式见 [`CONTRIBUTING.md`](../../CONTRIBUTING.md) 与 [`SECURITY.md`](../../SECURITY.md)。


地图依赖、worker 打包、存储归属、默认回执和失败边界由[ADR 0009](../../docs/adr/0009-device-map-and-configurable-visualizations.md)固定；相关操作与 API 见[设备地图与可视化](VISUALIZATION.md)。修改地图时同时验证 Vite 开发和构建产物，不能只验证样式 JSON 返回 200。
