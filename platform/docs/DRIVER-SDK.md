# 驱动开发与插件规范

本指南说明怎样在不修改 Core、WebApi 和通用页面的情况下接入新协议或厂商 SDK。公共驱动合同当前为 `1.0.0`。

## 1. 先判断是否需要驱动

| 需求 | 正确扩展点 |
|---|---|
| 协议相同，只是寄存器/OID/NodeId 不同 | 新 Product Profile 版本 |
| 协议已有，但需要小型特殊编解码 | 优先扩展既有驱动配置；无法兼容时新驱动 |
| 新协议、厂商 SDK 或新传输 | 实现 `IPlatformDriverFactory` |
| 客户名称、颜色、菜单和看板差异 | 应用模板、客户差异包或主题，不进入驱动 |

新增型号不应修改 Devices、Telemetry、Commands、Rules 或 WebApi 中的型号分支。

## 2. 驱动合同

插件程序集公开一个可无参构造的 `IPlatformDriverFactory`，它提供 `DriverManifest` 并创建 `IPlatformDeviceDriver`。

驱动生命周期：

- `StartAsync` / `StopAsync`：建立和释放连接；
- `ReadAsync`：轮询点位；
- `WriteAsync`：写属性或点位；
- `InvokeAsync`：执行 Profile 命令；
- `DiscoverAsync`：发现下挂设备；
- `IDriverDataSink`：主动数据、连接变化和子设备发现回调；
- `IPlatformDriverDiagnostics`：只在有界诊断会话开启原始帧采集。

驱动不得直接读写平台业务数据库、绕过 Command 状态机、发送人员通知/Webhook/SignalR，或创建租户和权限。

当前装载器只运行.NET DLL，使用同一DeviceGateway进程内的AssemblyLoadContext；运行时拒绝非InProcess模式。Manifest的隔离声明、超时和并发限制不是独立进程、内存硬限制或代码沙箱。跨进程/跨语言驱动需要另行实现宿主和RPC合同，不能仅修改Manifest宣称支持。

## 3. Manifest

每个驱动声明：

- 稳定小写 `driverId` 和语义化 `version`；
- `platformContractRange`，第三方插件推荐 `[1.0.0,2.0.0)`；
- 协议、厂商、支持型号和能力；
- 传输类型；
- Transport/Device 两份 JSON Schema；
- 隔离模式和资源限制；
- 入口类型、SHA-256、许可证和支持信息；
- 可选的结构化认证证据。

外部发布插件不得使用 `*` 合同范围。驱动 major 版本用于配置或点位/命令语义破坏性变化，minor 用于兼容新增能力，patch 用于不改变合同的修复。

## 4. 配置 Schema

两份 Schema 必须以 `object` 为根。普通字段应提供：

- `title`：现场人员看到的名称；
- `description`：来源、单位、风险或示例；
- `default`：与运行时代码一致的安全默认；
- `required`、范围、长度、正则或 `enum`；
- 复杂对象只在确实无法结构化时进入高级 JSON。

密码、Token、团体字和私钥不能存进普通设备配置。Schema 只保存平台凭据引用或 Gateway 环境变量名。

控制台根据 Manifest/Profile Schema 自动生成表单，禁止按 `driverId` 增加页面特例。

## 5. 点位、命令和回读

Profile 的 `pointId` 是稳定业务标识，协议位置由 `address` 和 `length` 表达。Profile 同时定义类型、单位、缩放、偏移、精度、读写和质量策略。Gateway 负责统一转换，规则和页面不解析协议地址。

采集/回读使用 `工程值 = 原始值 × Scale + Offset` 并按Precision取舍。标准 `functionMappings` 的 `valueMode` 可选 `Raw`（缺省，兼容旧配置）或 `Engineering`；后者经共同的 `DriverFunctionMapping` 逆换算 `(工程值 − Offset) / Scale`，校验可写权限、有限值及工程范围，再由协议编码器验证原始类型/量化。控制表单与回读使用物模型单位；不能静默把不支持的小数截断为整数。Modbus TCP对端已覆盖逆换算、越界与只读拒绝，其余驱动仍按兼容矩阵逐项做协议/硬件验收。

`DriverPoint`保留原构造函数，附加Scale/Offset/Writable/Minimum/Maximum元数据；旧插件不被强迫改变原始值合同。采用标准映射的驱动调用同一SDK helper；页面根据Schema声明的`functionMappings`生成选择表单，不按驱动ID写型号特例。自定义命令/参数继续使用驱动自己的Schema；不得把不兼容格式冒充标准映射。

`InvokeAsync` 返回结构化成功/失败、错误码和输出。若 Profile 定义 readback，Gateway 在执行后重新读取点位并判断 `==`、`!=`、`>`、`>=`、`<`、`<=`；右值既可以是 JSON 字面量（如 `true`、`27`、`"open"`），也可以引用命令参数（如 `parameters.value` 或嵌套的 `parameters.target.value`）。参数引用不存在或条件不满足时，命令不能标记成功。

所有重试复用同一幂等键。若底层设备无法接收幂等键，驱动文档必须说明重复控制风险。

## 6. 诊断与脱敏

- Modbus/S7 等不含认证秘密的帧可以返回原始字节；
- SNMP v2c 原始 BER 含团体字，只返回 OID/状态摘要；
- HTTP/Redfish 只返回方法、资源路径、状态码或筛选后的正文；
- 厂商 SDK 无法证明字节安全时返回摘要或 `null`；
- 错误文本、Metadata 和输出同样不能包含密码、Token、Cookie、Session、私钥或 URL user-info。

平台会再次脱敏并限制帧/载荷大小，但驱动侧隔离凭据是第一道安全边界。

## 7. 打包与加载

1. 只引用 `BuildingBlocks.Drivers` 公共合同；
2. 构建 DLL 与私有依赖到独立目录；
3. 计算 DLL SHA-256；
4. 提供 `<assembly>.dll.sha256` sidecar；
5. 把目录只读挂载到 Gateway `/app/drivers`；
6. 生产保持 `Drivers:RequireChecksums=true`；
7. 先协议夹具，后隔离 Gateway，最后真实硬件灰度。

`Signature` 当前只是保留元数据，运行时尚未校验证书链。`Process` 和 `Container` 也是合同预留值；当前 Runtime 只执行 `InProcess`，未受信插件不得装入生产 Gateway。

## 8. NewLife.IoT 的边界

`Adapters/NewLifeIoT` 把 NewLife.IoT 的驱动/物模型抽象适配为平台合同，可复用其协议生态、节点、读写/控制、推送、上下线和发现能力。NewLife 类型不能进入产品、设备、规则、命令、存储和公开 API。轮询请求必须返回与请求点位数量一致的点和值；上游若返回“成功但结果不完整”，适配层只重试一次，仍不完整时返回 `newlife.read_incomplete`，不会把空值当作成功遥测写入平台。

仓库内的 `newlife.modbus-tcp` 是并行只读采集驱动。它已通过真实 TCP 读取夹具，但上游写响应分片和原始帧证据未达到平台双向门禁，因此不声明写/命令能力；需要双向控制时使用已验证的 `core.modbus-tcp`。引入其他 NewLife 驱动也必须先通过相同合同和证据流程。

## 9. 认证等级

| Manifest 等级 | 可以声明的证据 |
|---|---|
| `configuration` | 构建、Schema、地址和失败边界校验 |
| `protocol-fixture` | 可复现协议对端的真实收发与断言 |
| `hardware` | 厂商、型号、固件、网络/接线、场景和结果记录 |

“能编译”“使用成熟协议库”“Models 列表写了型号”都不能替代协议夹具或硬件证据。所有未验证项进入 `PendingScenarios`。

## 10. 测试门禁

驱动合入前覆盖：

- Manifest、Schema 和默认值；
- 启停、热重载、超时、取消和资源释放；
- 轮询/推送、连接变化、父子设备和发现；
- 读、写、命令、幂等、风险和 readback；
- 慢响应、离线、重连退避和有界背压；
- 诊断开关、凭据脱敏、帧大小和错误文本；
- SHA-256 缺失/不匹配、合同不兼容和重复工厂拒绝；
- 协议夹具；若声明硬件支持，再补目标设备证据。

具体设备上线流程见[设备接入指南](DEVICE-ONBOARDING.md)，当前证据见[兼容性与支持策略](COMPATIBILITY.md)。


受管目录每个驱动ID保留一个活动版本及回退制品；它不是多版本热替换系统。部署前核对已发布产品的driverVersionRange，版本固定的产品应先制定迁移范围；驱动加载成功只证明模块可用，现场设备连接仍由实例状态与诊断确认。

## 逐点采集与标准属性写入

Gateway按每个Poll属性的周期只请求到期点位；默认5秒，支持100毫秒至24小时，失败点有独立退避。驱动须返回每个DriverValue的实际时间、品质和序列，不用当前时间掩盖设备旧时间，不以0代替未知。规范信封可选PointMetadata保留这些事实，旧构造合同继续兼容。`accept/good-only/good-or-uncertain`与工程值死区用于历史保留；最新值和规则不被死区压制。派生策略不参与消息去重身份，推送的原始消息标识参与指纹。

标准`platform.property.write`参数为`pointId/value/desiredVersion`，value使用工程值。受管驱动走WriteAsync和统一逆换算/范围校验，再ReadAsync读回；写入成功不等于读回一致，坏品质不确认。主动设备在正常MQTT命令通道实现同名合同及真实状态上报。普通厂商自定义功能仍使用原functionMappings，不要求改造为标准参数命令。

驱动及临时调试须持有所分配根设备的有效执行租约。不得绕开协调器自行从共享数据库启动其他组织设备；私有安装会话与edge状态不得在线复制。当前仍是可信同进程驱动，签名不等于沙箱；协议/型号与硬件认证边界保持。

`platform.`功能命名空间由内置工作流保留，产品不能声明同名功能；公开命令与场景也不能绕过参数应用权限。幂等重试必须保持设备、产品版本、功能和参数一致，复用标识但更换请求内容会明确拒绝。
