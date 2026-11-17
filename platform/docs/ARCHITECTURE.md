# 系统架构

## 1. 设计目标

平台面向小型和中型物联网项目，优先保证可部署、可扩展、可诊断和可升级。设备差异通过“驱动 + Product Profile + 接入/看板模板”表达，不在核心代码或页面中按客户、行业和型号写分支。核心信息架构只围绕设备接入、上下行、状态、分组和开放能力；IDC 等行业资产属于可选扩展。

核心原则：

- 模块化单体优先，WebApi、后台任务和 DeviceGateway 按运行职责拆进程；
- 控制面、设备数据面和视频媒体面分离；
- 领域层不依赖 Web、ORM、MQTT、SignalR、Casdoor 或厂商 SDK；
- 配置从 Manifest/Profile Schema 生成，能默认的默认，能选择的选择；
- 关键状态、命令、告警和投递可持久化，实时推送只做体验优化；
- 可选服务不成为小服务器的强制负担。

## 2. 总体结构

```mermaid
flowchart TB
    User[浏览器用户] --> Console[React Console]
    Console -->|REST / SignalR| API[ASP.NET Core WebApi]
    Console -.HTTPS 可替换底图.-> Basemap[OpenFreeMap / 自建地图]
    API -.显式地点搜索 HTTPS.-> Places[Photon / 自建兼容服务]
    IdP[Casdoor / OIDC] --> Console
    IdP --> API

    API --> Modules[领域与应用模块]
    Modules --> PG[(PostgreSQL)]
    Modules --> Outbox[Outbox / 可靠投递]
    Outbox --> Webhook[Webhook / 数据目标]

    Device[设备 / PLC / BMC / UPS] --> Gateway[DeviceGateway]
    Broker[外部 MQTT 5 Broker] <--> Gateway
    Device <-->|上报 / 命令 / 回执| Broker
    Gateway --> Drivers[驱动 Runtime / 插件]
    Gateway --> Edge[(私有加密SQLite / 配套密钥)]
    Edge -->|确认补传| PG
    Gateway -->|配置 / 控制 / 报告| PG
    Gateway --> Device

    Console -->|短期授权| Media[可选 MediaMTX 节点]
    Camera[Camera / NVR RTSP] --> Media
    API -->|控制与索引| Media

    API -.可选 backplane.-> Redis[(Redis)]
    API -.OTLP.-> OTel[OpenTelemetry Collector]
```

## 3. 三个运行平面

### 控制面

WebApi 和 Console 负责租户、权限、产品、设备档案、规则、命令受理、告警工单、审计和配置。控制面不保持设备长连接，也不转发媒体字节。

### 设备数据面

DeviceGateway 负责驱动装载、设备连接、轮询/主动上报、协议编解码、连接状态和命令执行。DriverManaged 设备通过驱动读写；PlatformAuthenticated 设备通过 MQTT 5 完成上报、命令发布和相关回执。两种方式都进入统一 Profile 校验、命令状态机、去重、存储和规则链路。

### 视频媒体面

IoT Core 保存 Camera/NVR 资源、通道状态、录像索引和短期播放授权；媒体节点负责 RTSP 拉流、HLS/WebRTC 封装、录像和回放。媒体面可完全不部署。

## 4. 领域关系

```mermaid
flowchart LR
    Tenant[租户] --> Profile[Product Profile 版本]
    Profile --> Device[设备]
    Device --> Child[子设备]
    Device --> State[最新状态/历史/影子]
    Device --> Command[命令/批量任务]
    State --> Rule[规则]
    Rule --> Alarm[告警]
    Alarm --> Incident[升级事件/通知/工单]
    Device --> Group[多级分组/标签]
    Device -.可选行业扩展.-> Placement[物理位置]
    Placement -.可选行业扩展.-> Asset[园区/机房/机柜/U位]
    Device -.可选媒体扩展.-> Video[关联视频资源]
```

- Profile 发布后不可变；新版本不会改写存量设备；
- 设备分组形成逻辑范围，设备地理位置归Fleet；可选Assets扩展管理机柜/U位等行业位置，两类位置语义分开；
- 命令先受理并持久化，再由唯一执行者下发；
- MQTT 发布成功只代表 `Sent`，只有经过设备身份、拓扑、Profile 和命令关联校验的 `CommandResult` 才能推进终态；
- 告警恢复来自规则重新评估，不由工单按钮伪造；
- 视频资源可以关联设备和资产，但媒体流不进入设备数据表。

## 5. 模块边界

| 模块 | 责任 |
|---|---|
| Products | 产品、不可变 Profile 版本、`properties / functions / events` 与配置 Schema；不保留旧的遥测点/命令定义字段 |
| Devices | 设备、网关、子设备、凭据、连接模式和生命周期 |
| Tenancy / Audit | 租户成员、角色、资源授权和只追加审计 |
| DriverRuntime | 驱动注册、实例生命周期、限流、超时和运行报告 |
| Telemetry | 规范化接入、去重、最新状态、历史、影子和保留策略 |
| Commands | 单个/批量命令、幂等、取消、超时、回执和 readback |
| Rules / Operations | 规则、告警、升级、通知、工单和恢复验证 |
| Fleet | 多级分组、标签、后代范围解析和批量清单 |
| Assets（可选） | IDC 等方案的空间树、U 位和唯一位置，不进入通用设备核心菜单 |
| Maintenance | 固件、OTA 和远程配置任务，复用命令执行链 |
| Solutions | 应用模板、导入导出、客户差异包和安全增量升级 |
| Product templates | 平台内置只读模板与租户自建可编辑模板；租户模板独立持久化，不回写内置定义或已创建产品 |
| Diagnostics | 限时 Trace、现场调试、脱敏证据和保留策略 |
| Video | 视频资源、通道、录像索引和短期播放授权 |
| Integrations | API Client、Token、Webhook、数据目标、重试和死信 |

依赖方向固定为：宿主/接口 → 应用与公共合同 → 领域；适配器实现应用端口。领域和应用层不能反向引用适配器。

## 6. 数据与可靠性

- PostgreSQL 是当前唯一认证的生产参考数据库；InMemory 只用于本地和测试；
- 数据库变更由一次性 Migration Host 执行，WebApi 不做 Code First 自动改表；
- 已发布迁移只增不改，结构演进采用 expand/contract；
- 遥测使用有界队列、批处理、最新状态与历史分离；
- 命令、告警、审计和配置变化使用持久化路径；
- Webhook、数据目标和需要可靠观察的内部事件使用 Outbox/投递表；
- SignalR 和 Redis backplane 不是真实业务事实源，断线后客户端通过 REST 重新获取快照。
- 设备连接状态按租户批量读取，列表、详情和首页共享同一事实源，不通过前端猜测在线状态。

## 7. 身份与授权

Casdoor/OIDC 证明“是谁”，平台的租户、角色和资源 Grant 决定“能做什么”。Console 使用 Authorization Code + PKCE，Token 不写入 `localStorage`。服务端仍是权限最终裁决者。

设备凭据、API Client Secret、Webhook Secret 和播放令牌只在签发时返回一次或仅保存摘要/加密值。普通日志、审计和诊断帧不得包含明文密钥。

## 8. 扩展点

| 变化 | 扩展位置 |
|---|---|
| 同协议新型号/点表 | 新 Product Profile 版本 |
| 新协议或厂商 SDK | Driver SDK / Gateway 插件 |
| 新设备或项目起点 | 版本化接入模板、看板模板与可选行业扩展包 |
| 客户文案和默认看板 | Customer Overlay / 主题配置 |
| 新数据库 | 独立 Persistence Adapter + Migration + 契约测试 |
| 新身份服务 | Identity Adapter |
| 新媒体能力 | Video 的媒体节点/上游适配器 |
| 新行业页面 | 独立 Feature/Widget，不修改通用设备核心 |

## 9. 部署档位

| 档位 | 组成 | 用途 |
|---|---|---|
| Lite | API + Console + InMemory + 开发身份 | 隔离自动测试/临时验证，重启清空；默认本地运行使用持久化runner |
| Standard | API + Console + PostgreSQL + Migration + OIDC | 单节点正式试运行/小项目 |
| Gateway | Standard + DeviceGateway + 可选 MQTT Broker | 真实协议设备接入 |
| Media | Gateway/Standard + MediaMTX | 摄像机直播、录像和回放 |
| HA | 多 API + 单例 Worker + PostgreSQL + Redis + OIDC | API 横向扩展 |

详细启动和生产要求见[部署与运行](DEPLOYMENT.md)和[生产运维](OPERATIONS.md)。

## 10. 架构变更规则

改变标识语义、租户边界、Profile 不可变规则、消息信封、命令成功定义、驱动隔离、默认数据库/消息设施或模块数据所有权时，必须新增 ADR。既有 ADR 位于仓库 [`docs/adr/`](../../docs/adr/README.md)。


设备位置归 Fleet，独立可视化看板归 Tenancy；三个新表与修订保护见[设备地图与可视化](VISUALIZATION.md)和[ADR 0009](../../docs/adr/0009-device-map-and-configurable-visualizations.md)。底图是浏览器可选网络依赖，不接收设备业务数据，也不是设备采集链路依赖。地点搜索是 WebApi 的另一条可选出站 HTTPS 依赖（默认 Photon、可自建/禁用），只发送用户地点关键词，经过单实例限流、缓存与目标限制；不进入设备上报、控制或存储必需路径。


## 持久配置与工作计划

`platform_documents`承载有模块所有权的JSON对象，按`tenant_id/kind/id`和递增修订进行条件更新；不替代遥测时序表或驱动合同。业务模块定义载荷，WebApi编排授权、命令/告警/外发与独立后台循环。位置报文沿遥测Outbox观察写入幂等位置样本，场景告警使用独立`scene_id`来源约束，驱动制品以校验分块存入数据库。

DeviceGateway直接使用相同PostgreSQL仓储，写入采集、命令、运行报告和受管驱动结果；WebApi/观察Worker从存储处理后续业务和实时推送。网关驱动目录保存原子活动清单和前一制品，启动时重新验签/校验/加载，错误回退日志持久到控制面确认。外部消息由独立通知工作循环访问SMTP或服务商HTTPS，凭据仅在实际投递时解密。源码与运维边界未新增生产域名、服务器目录或业务镜像。

## 边缘持久化与派生数据决策

DeviceGateway仍使用受控网络连接共享PostgreSQL控制面；新增独立SQLite WAL/FULL状态作为确认配置和采集遥测的持久队列。采集循环不等待云端配置刷新；先提交本地事务再异步上传，收到真实入库确认后删除。配置有有效期，设备/产品变更导致旧记录隔离，清理/重试有本地幂等操作账。密钥、队列及配置一起备份。此决策不增加公网端口，不把SQLite作为平台生产数据库，不包含多网关高可用或断网规则自治。

计算点的纯算法和时序统计端口归Telemetry，WebApi的Calculation Feature编排产品、设备、权限与持久任务；没有新增模块间直接依赖。规则及可视化消费正常遥测合同。计算只引用原始数值采集点，输入的产品版本、质量和时效均验证；历史补传与计算结果来源独立标记。综合诊断归Diagnostics，入口适配器在实际阶段记录事实，元数据/载荷有权限、脱敏、采样与保留上限；不能用Trace样本替代全量对账。

遥测持久化由`ITelemetryWriteUnitOfWork`划定本地PostgreSQL事务：去重、最新值/影子、历史/事件、观察Outbox同步提交，Socket推送和业务观察在提交后执行。适配器使用同一连接字符串和顺序打开/释放的Npgsql连接，不能在此事务内并发连接或访问外部服务。事务中途取消必须全部回滚；见[ADR0010](../../docs/adr/0010-durable-edge-and-atomic-telemetry.md)。
