# 微言物联网平台 Backend

.NET 10 模块化 IoT Core。业务模块只依赖平台领域、应用端口和公共合同；数据库、身份、MQTT、SignalR、协议库和 NewLife.IoT 均隔离在 Adapter/Host。

产品与产品模板的物模型合同统一为 `properties / functions / events`。属性携带采集方式、读写权限和协议地址，功能定义下行输入、风险、超时与回读判据，事件描述设备主动通知；运行时仍用命令状态机执行功能，但产品定义和数据库不保留旧的遥测点/命令双结构。产品模板 API 同时提供平台内置只读模板和租户自建模板。租户模板保存在 `product_templates`，支持新增、读取、修改、删除及创建产品草稿；内置模板只能读取或复制为租户模板，避免平台升级覆盖现场定义。

## 目录

```text
src/BuildingBlocks/   领域基元、应用端口、公共合同、驱动和观测
src/Modules/          产品、设备、数据、命令、规则、运维等业务模块
src/Adapters/         PostgreSQL、身份、消息、协议和厂商适配器
src/Hosts/            WebApi、Worker、DeviceGateway、Migration
tests/                模块、架构、API、驱动和数据库契约测试
tools/IoTPlatform.ModbusSimulator/  100 台 Modbus TCP 设备、平台初始化与上下行验收
```

WebApi按功能组织，入口、领域模型和适配器各有明确位置：

| 位置 | 职责 |
|---|---|
| `Program.cs` | 服务注册、进程启动约束与路由组合 |
| `Features/Products`、`Devices`、`Telemetry`、`Commands` | 产品/模型、设备接入和批次、数据查询与控制 |
| `Features/Automation`、`Notifications`、`Maintenance`、`Drivers` | 场景/规则、外发、分批升级及签名制品 |
| `Features/Locations`、`Dashboards` | 地图、围栏、位置历史、曲线绑定与看板 |
| `Features/Identity`、`Integrations`、`Operations` | 组织授权、外部集成与运行运营入口 |
| `Features/Assets`、`Video`、`Solutions` | 可选扩展与方案安装 |
| `Security`、`Infrastructure`、`Realtime`、`Workers` | 请求/后台身份、公共分页与错误、推送及工作循环 |

以上目录位于`src/Hosts/IoTPlatform.WebApi/`，保持既有命名空间、路由和错误合同。领域规则仍归`Modules`，存储/协议仍归`Adapters`；Host中的Service负责跨模块流程组合，不是新的领域事实源。公共文档分页使用`Infrastructure/PlatformDocumentQueryParser.cs`，其他功能不再依赖通知端点的辅助方法。

## 开发命令

```sh
../scripts/dotnet.sh restore IoTPlatform.sln
../scripts/dotnet.sh build IoTPlatform.sln --no-restore
../scripts/dotnet.sh format IoTPlatform.sln --verify-no-changes --no-restore
../scripts/dotnet.sh test IoTPlatform.sln --no-build
../scripts/test-postgres.sh
```

WebApi 默认使用 InMemory。PostgreSQL 模式设置 `Persistence__Provider=PostgreSql` 与 `ConnectionStrings__PlatformDatabase`，并在 API 前运行 `IoTPlatform.Migration`；WebApi 不自动改表。

真实协议由 DeviceGateway 执行。驱动通过版本化 Manifest 上报能力、配置 Schema、资源限制和认证证据；Gateway 同时报告每个设备实例的连接、失败、超时、丢弃和最后错误。设备激活前通过 readiness 与现场调试证明配置和执行面可用。

Modbus 百设备联调的启动、寄存器表、批量初始化与验收命令见[Modbus TCP 百设备联调](../docs/MODBUS-FLEET-SIMULATOR.md)。

命令执行按设备连接模式路由：`DriverManaged` 使用驱动 `InvokeAsync`/`WriteAsync` 和可选 readback；`PlatformAuthenticated` 通过 MQTT 5 QoS 1 发布到设备或根网关，保持 `Sent` 直到收到经过身份、拓扑、Profile 和命令关联校验的 `CommandResult`。命令到期仍无有效回执会进入 `TimedOut`。

## 配置与位置接口

`GET /api/v1/map/places` 使用设备读权限进行地点查询；`PlaceSearchService` 调用受控 Photon HTTPS 端点，单实例限流/缓存，禁用重定向并默认拒绝私网目的地。查询只在用户提交时产生，失败返回真实错误，前端仍可地图选点。位置可保存可读 `label`，旧 JSON 记录兼容，普通用户无需输入经纬度。配置及外部服务边界见[设备地图与可视化](../docs/VISUALIZATION.md)。

`PUT /api/v1/fleet/groups/{id}` 可同时提交 `deviceIds` 与名称、上级、说明，一次校验、一次修订保存；成员不存在或修订过期时全部拒绝。省略 `deviceIds` 保持原成员，原独立 members 接口保留兼容。

## 继续阅读

- [系统架构](../docs/ARCHITECTURE.md)
- [设备接入指南](../docs/DEVICE-ONBOARDING.md)
- [驱动开发与插件规范](../docs/DRIVER-SDK.md)
- [二次开发指南](../docs/DEVELOPMENT.md)
- [兼容性与支持策略](../docs/COMPATIBILITY.md)

## Casdoor用户身份

`Identity:ApplicationName`选择应用专属discovery/JWKS，Authority始终为issuer，Audience为独立Client ID。公开配置只提供浏览器所需信息，`GET /api/v1/account`返回当前已认证主体和服务端有效平台管理员状态，不依赖业务组织成员才能查询。没有权限的账号不能初始化组织。JWT签名、issuer、audience、有效期和bootstrap subject均有API测试。配置及真实登录验收边界见[Casdoor接入](../docs/CASDOOR.md)。

通用看板组件目录包含`latest-telemetry`，前端通过已授权的设备搜索、设备state和产品接口组合最新属性，不新增采集源、存储表或模拟数据；原`realtime-feed`事件组件保留。


## 持久工作流

迁移0036–0038增加通用配置/工作记录、场景告警来源及网关驱动更新能力。`IPlatformDocumentStore`以租户、类型、记录ID和修订号实现CAS，支持到期/父记录/授权排除和元数据投影；PostgreSQL分页内容与总数使用同一语句快照。设备批次、场景、逐动作执行、通知、曲线查询、位置历史、围栏、签名制品和灰度计划均有实际API。

工作循环分别使用scoped服务，后台重新检查当前授权；控制的期限处理独立于下发器，未收到结果不会永久停留。秘密由Data Protection保护，部署需持久化私有密钥目录及备份；共享密钥目录不会自动增加磁盘加密。默认本地启动见`../scripts/local.py`，实际流程、失败与恢复语义见[WORKFLOWS](../docs/WORKFLOWS.md)。

## 数据链路、边缘与计算

`Features/Devices/DataPipelineEndpoints`统一读取HTTP/MQTT/驱动阶段和命令回读事实；读取须同时具备设备、遥测和诊断权限，成功采样与失败保留均有界。发现候选由Diagnostics保存，确认录入仍走正常设备校验/激活。

`DeviceGateway/Edge`维护加密SQLite队列与已确认配置，`ITelemetryWriteUnitOfWork`由PostgreSQL实现：去重、最新值、影子、历史/事件和观察Outbox在一个事务内提交；取消与故障不留下部分受理。观察派送及Socket通知发生在事务之后，不在入库事务内访问外部服务。补传保留消息身份/采集时间，写历史且不触发过时规则或覆盖最新值。网关状态目录及密钥必须一起备份。

计算纯算法/累计统计端口属于Telemetry，配置、当前资源授权与持久调度在`Features/Telemetry/CalculationService`和独立Worker中组合。输入绑定确认产品版本和原始数值点，质量/时效失败显示等待原因。架构决策见[ADR0010](../../docs/adr/0010-durable-edge-and-atomic-telemetry.md)。

新增`GatewayOwnershipService`在Devices保存组织授权、根设备分配与CAS租约；通用文档承载配置版本，`IExecutionLeaseClock`以PG服务端时间确定接管条件。Gateway在采集、调试、MQTT与命令领取/执行处检查归属。迁移0041保存实际消息通道能力，避免把没有MQTT的网关选作下行服务。`ShadowApplicationService`组合模型校验、持久应用记录、普通命令、实际回读与回滚，领域命令状态机保持共用。详细决策及边界见[ADR0011](../../docs/adr/0011-resource-realtime-point-sampling-and-gateway-ownership.md)。
