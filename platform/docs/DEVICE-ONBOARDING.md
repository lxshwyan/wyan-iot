# 设备接入指南

## 0. 五分钟快速接入的适用边界

当平台已经具备该设备的认证驱动或可复用接入模板时，标准路径是：选择接入模板或产品版本 → 注册设备 → 只填写现场连接事实 → 配置预检 → 激活 → 查看在线状态、点位数据和可用控制。页面不要求实施人员填写 UUID、驱动内部标识、Schema 或系统生成参数。

“五分钟”不适用于新协议、未知固件、缺少点表或尚未做硬件认证的型号。这些设备应先按驱动认证流程补齐协议夹具和真实硬件证据，再进入快速接入路径，不能用模拟器或页面展示替代真实兼容性。

需要先验收平台自身的 Modbus 上下行链路时，使用[Modbus TCP 百设备联调](MODBUS-FLEET-SIMULATOR.md)。该工具走真实驱动、设备生命周期、遥测存储和命令回读，但其结果不代表任何厂商硬件已经认证。

设备上线后可加入一个或多个设备分组。分组支持最多 8 级父子层级，规则、批量操作和授权可解析包含下级分组的设备范围；分组是逻辑范围，不等同于行业资产树。

本文是设备从资料收集到前端展示、上下行控制和验收的唯一主路径。目标是让新项目优先通过配置和驱动扩展完成，不修改设备核心和通用页面。

## 1. 先选择接入方式

| 设备形态 | `connectionMode` | 典型例子 | 执行位置 |
|---|---|---|---|
| 设备主动通过 HTTP/MQTT 上报 | `PlatformAuthenticated` | 传感器、边缘网关、设备 SDK | HTTP/MQTT 入口 |
| 平台主动连接并轮询/控制 | `DriverManaged` | Modbus、SNMP、Redfish、S7、OPC UA | DeviceGateway 驱动 |
| 网关下挂子设备 | 继承父网关 | 报警回路、IO、探测器 | 祖先网关凭证或根驱动会话 |

如果协议已经支持、只是点位或寄存器不同，新增 Profile；只有传输、编解码或厂商 SDK 不同才开发驱动。Simulator 只用于验收流程，不能当作真实接入。

## 2. 项目开始前收集资料

至少固定以下事实：

- 厂商、型号、固件版本、序列号规则；
- 协议和协议文档版本；
- 网络/串口/总线拓扑、端口、Unit ID 或节点地址；
- 点表、寄存器/OID/NodeId、数据类型、单位、缩放和字节序；
- 可写点和命令、风险等级、互斥范围、超时、重试与成功判据；
- 凭据由平台凭据服务还是 Gateway Secret/环境变量提供；
- 断线、重启、迟到、重复、异常码和回读不一致的预期行为；
- 需要保存的脱敏报文或硬件验收证据。

缺少点表或协议文档时，不应通过页面猜地址上线。

## 3. 标准接入流程

```mermaid
flowchart TD
    A[收集型号/协议/点表] --> B{已有驱动?}
    B -- 是 --> C{仅点位不同?}
    B -- 否 --> D[开发并验证驱动]
    C -- 是 --> E[创建 Product Profile 草稿]
    C -- 否 --> D
    D --> E
    E --> F[结构化定义属性/功能/事件/配置]
    F --> G[发布不可变 Profile 版本]
    G --> H[注册设备/网关/子设备]
    H --> I[就绪检查]
    I --> J[现场调试]
    J --> K[激活设备]
    K --> L[核对最新值/历史/质量/在线]
    L --> M[执行命令并验证回执/readback]
    M --> N[配置规则/资产/集成并签署验收]
```

### 第一步：选择模板或创建产品

在“驱动与协议”选择真实 Manifest 后可直接创建产品并带入驱动、版本和配置 Schema；也可以从产品模板、空白产品或平台 Profile/阿里云 TSL JSON 文件开始。草稿内分别编辑物模型与接入配置；模板只创建产品/分组/看板/任务，不创建虚假设备和数据。

### 第二步：定义并发布 Profile

Profile 至少包含：

- 产品基本信息和 `driverId + driverVersionRange`；
- 属性：稳定 `pointId`、地址、类型、单位、缩放、精度、读写能力和质量规则；状态属性用于周期采集或设备主动上报，配置属性用于按需读写；
- 功能：稳定功能标识、输入参数、风险等级、离线策略、超时和状态回读判据；
- 事件定义；
- Transport/Device 配置 Schema。

页面使用结构化编辑器；高级 JSON 只用于暂未可视化的扩展。发布后 Profile 不可变，变更使用新版本。

### 第三步：注册设备

用户搜索选择已发布 Profile，填写业务名称和现场配置。平台自动生成设备唯一标识，可在“设备标识”展开修改；依据标准上报产品或驱动产品预选连接方式，子设备继承父网关。产品和父网关通过搜索选择。表单由 Schema 生成：端口、超时、重试、字节序等应有安全默认或选项；内部 ID、点位 ID 和驱动版本范围不应要求现场人员手填。

主动上报根设备在激活前签发设备凭据；Secret 只显示一次。DriverManaged 根设备必须有 15 秒内活动的 Gateway 和匹配驱动。子设备绑定父设备，不重复创建连接或凭据。

### 第四步：就绪检查与现场调试

就绪检查验证 Profile 状态、配置 Schema、驱动/网关、凭据和父子拓扑。现场调试依次执行：

1. 配置预检；
2. 驱动匹配；
3. 连接建立；
4. 可选设备发现；
5. 读取 Profile 中选择的真实点位；
6. 可选命令及状态回读。

待启用设备使用一次性驱动实例并在结束后释放；活动设备优先复用正式实例。测试命令默认关闭，只允许活动设备，并继续执行高风险二次确认和命令状态机。

### 第五步：激活并验证上行

激活后验证：

- 连接状态为 Online，且能定位所属 Gateway/驱动实例；
- 最新状态有合理时间戳、质量码和来源；
- 历史数据持续增加且没有类型/单位错误；
- 断线后显示 Offline/Faulted，不假在线；
- 重连后继续采集，重复/迟到消息按合同处理；
- 浏览器实时更新断线后能通过 REST 快照校准。

### 第六步：验证下行控制

控制必须从已发布 Profile 选择功能，不让用户填写原始寄存器或任意命令名。功能调用进入运行时命令状态机，每次执行：

1. 使用 8–200 字符幂等键；
2. High/Critical 命令明确确认；
3. 先进入 Accepted/Dispatched，再等待终态；
4. 检查设备输出、错误码和耗时；
5. Profile 定义 readback 时重新读取真实点位；
6. 覆盖拒绝、离线、超时、迟到、回读不一致和批量部分失败。

成功的 HTTP 受理响应不等于设备动作成功。

## 4. MQTT 5 主动上报与下行控制

生产要求 TLS、QoS 1、持久会话和 Broker Topic ACL。

Topic：

```text
iot/v1/{tenantId}/{deviceId}/messages
```

每条 PUBLISH 必须包含 MQTT 5 User Properties：

```text
iot-key-id: <设备凭据 Key ID>
iot-device-secret: <一次签发的设备 Secret>
```

Payload 示例：

```json
{
  "schemaVersion": "1.0",
  "messageId": "device-001-00000042",
  "tenantId": "00000000-0000-0000-0000-000000000000",
  "deviceId": "00000000-0000-0000-0000-000000000000",
  "gatewayId": null,
  "profileId": "00000000-0000-0000-0000-000000000000",
  "profileVersion": 1,
  "kind": "Telemetry",
  "source": "Device",
  "observedAt": "2026-10-18T08:00:00Z",
  "sequence": 42,
  "quality": "Good",
  "correlationId": "device-001-00000042",
  "payload": {
    "temperature": 26.7
  }
}
```

平台在确认 QoS 1 前验证 Topic、凭据、生命周期、拓扑、Profile 版本和点位类型，并等待数据与观察 Outbox 持久化。永久非法消息记录错误后确认丢弃，避免毒消息无限重投；数据库等暂态错误不确认，由 Broker 重投。

HTTP 主动上报使用 `/api/v1/ingress/http`，遵循相同设备凭据、消息信封、Profile 和去重规则。

### 4.1 下行 Topic

使用 `PlatformAuthenticated` 的设备不经过驱动 Runtime 执行命令。DeviceGateway 在同一条长期 MQTT 5 连接上，以 QoS 1 发布到根设备或根网关：

```text
iot/v1/{tenantId}/{publisherDeviceId}/commands/{commandId}
```

直连设备的 `publisherDeviceId` 等于目标设备；子设备命令发布给最上层网关，Payload 中保留真实 `deviceId`。下行示例：

```json
{
  "schemaVersion": "1.0",
  "commandId": "11111111-1111-1111-1111-111111111111",
  "tenantId": "00000000-0000-0000-0000-000000000000",
  "deviceId": "22222222-2222-2222-2222-222222222222",
  "gatewayId": null,
  "profileId": "33333333-3333-3333-3333-333333333333",
  "commandType": "door.open",
  "parameters": { "durationSeconds": 5 },
  "successCriterion": "DeviceAcknowledged",
  "deadline": "2026-10-18T08:00:30Z",
  "correlationId": "11111111-1111-1111-1111-111111111111",
  "replyTopic": "iot/v1/00000000-0000-0000-0000-000000000000/22222222-2222-2222-2222-222222222222/messages"
}
```

平台发布成功只把命令置为 `Sent`，不会伪造设备成功。设备或网关完成动作后，必须向 `replyTopic` 发布正常消息信封：`kind` 为 `CommandResult`，`correlationId` 或 Payload 的 `commandId` 等于下行命令 ID，并继续携带设备凭据 User Properties。

```json
{
  "schemaVersion": "1.0",
  "messageId": "door-01-result-00042",
  "tenantId": "00000000-0000-0000-0000-000000000000",
  "deviceId": "22222222-2222-2222-2222-222222222222",
  "gatewayId": null,
  "profileId": "33333333-3333-3333-3333-333333333333",
  "profileVersion": 1,
  "kind": "CommandResult",
  "source": "Device",
  "observedAt": "2026-10-18T08:00:05Z",
  "sequence": 43,
  "quality": "Good",
  "correlationId": "11111111-1111-1111-1111-111111111111",
  "payload": {
    "commandId": "11111111-1111-1111-1111-111111111111",
    "accepted": true,
    "deviceAcknowledged": true,
    "stateConfirmed": false,
    "code": "ok",
    "message": "door opened",
    "output": { "actualDurationSeconds": 5 }
  }
}
```

`accepted` 和 `deviceAcknowledged` 必填；`stateConfirmed` 用于 Profile 要求真实状态确认的命令。平台校验租户、Topic、凭据、设备/网关拓扑、Profile 和命令关联关系；重复终态回执按幂等处理，超过命令 `deadline` 仍未收到有效回执则进入 `TimedOut`。

### 4.2 Broker 安全边界

- 生产必须启用 TLS，并在 Broker 上限制设备只能发布自己的 `messages`、订阅自己的 `commands/+`；网关 ACL 只扩展到已授权下挂设备。
- 当前参考协议使用 MQTT 5 User Properties 传递一次签发的设备 Secret，必须依赖 TLS 防止链路泄露；Broker 日志和诊断不得记录这些属性。
- Broker 账号不是设备业务身份。平台仍逐条校验设备凭据、生命周期、Profile 和拓扑，Broker 账号应单独轮换。
- 安全要求更高的项目应在 Gateway/Broker 启用双向 TLS，并通过现场适配器把证书身份映射到平台设备凭据；不得把共享万能 Secret 固化进固件或配置文件。

## 5. DriverManaged 数据与控制链

```mermaid
sequenceDiagram
    participant D as Device
    participant G as DeviceGateway
    participant P as PostgreSQL
    participant A as WebApi
    participant C as Console
    G->>D: ReadAsync(points)
    D-->>G: values + quality + optional frames
    G->>P: normalized telemetry batch
    C->>A: submit command + idempotency key
    A->>P: persist Accepted command
    G->>P: claim command
    G->>D: InvokeAsync / WriteAsync
    G->>D: optional ReadAsync for readback
    G->>P: persist terminal result
    A-->>C: REST result / SignalR update
```

DeviceGateway 负责协议，业务模块不读取驱动私有对象。一个设备的命令只能被一个执行者领取。

## 6. 配置原则

- 有安全默认值就提供默认值；
- 有有限集合就使用枚举选择；
- 从 Profile/Manifest/上下文可推导的字段不让用户填；
- 现场人员只输入现场事实；
- 密码、Token、团体字和私钥只使用凭据引用或 Gateway Secret；
- 点位地址属于 Profile，不散落在规则、控制和页面；
- 高级 JSON 不作为普通接入必经步骤。

## 7. 验收证据

一台设备完成接入至少留下：

- 厂商、型号、固件、网络/接线条件；
- 驱动版本、Profile 版本和配置摘要（不含 Secret）；
- 连接、采集、断线、重连和失败证据；
- 关键点位类型、单位、缩放和质量码；
- 写入/命令、幂等、风险确认、回执和 readback；
- 目标上报周期下的持续运行记录；
- 协议夹具或硬件认证等级与待验证项。

接入能力的真实等级见[兼容性与支持策略](COMPATIBILITY.md)。

## 8. 常见失败定位

| 现象 | 先检查 |
|---|---|
| 无法激活 | Profile 是否已发布；凭据或活动 Gateway/驱动是否满足连接模式 |
| Gateway 找不到驱动 | Driver ID/版本范围、Manifest 合同、DLL SHA-256 和插件目录 |
| 在线但无数据 | 点位地址、类型/长度、轮询日志、质量码和设备诊断 Trace |
| 数值异常 | 字节序/字序、scale/offset、单位、精度和厂商点表版本 |
| 命令停在 Accepted | 是否只有一个执行者；Gateway 心跳、命令 Worker 和设备归属 |
| MQTT 命令停在 Sent | 设备是否订阅自己的 `commands/+`；回执 `commandId`、Topic、凭据、Profile 和布尔字段是否匹配；是否已超时 |
| 命令成功但现场无变化 | readback 是否配置；命令映射和设备实际状态点是否正确 |
| MQTT 重复/不入库 | messageId、Topic 身份、User Properties、Profile 版本和点位类型 |
| 子设备无数据 | 父子拓扑、祖先网关凭据边界和 DriverPushMessage 的目标 DeviceId |

需要原始报文时，在“诊断工具”开启有时间、容量和权限边界的会话；含凭据协议只能返回脱敏摘要。


## 地图与跨行业复用

农业环境、社区能耗及移动定位可从内置模板创建产品草稿，再按设备实际协议、点位和固件修订并发布。模板标识不意味着支持任何厂商的任意报文；标准 MQTT/HTTP 设备需满足平台消息契约，现成私有协议需已有适配器或新增驱动。完成实际上报后，在设备详情配置位置并绑定[可视化看板](VISUALIZATION.md)。不把模拟器验收当作厂商硬件认证。

## 发现候选和功能点位映射

对声明发现能力的驱动执行现场调试，或接收其发现回调后，在“接入诊断→现场调试→发现候选”查看真实候选，点击“确认并录入”。平台带出发现的标识和连接参数，选择已发布产品、确认配置后进入普通注册向导；脱敏而缺失的凭据由现场提供。候选默认保留24小时、每来源最多200条，不代表自动发现所有协议。相同候选重复提交使用同一个设备注册ID；已录入设备仍遵循就绪检查和激活，不虚造在线或数据。

设备参数Schema声明标准`functionMappings`时，页面提供功能→可写点位→输入参数/固定值选择，并显示原始值或物模型单位；已发布型号更改换算或输入单位时创建新版本再升级设备。点表必须来自设备文档，完整厂商包和硬件证据仍按兼容性等级验收。

设备详情“计算点”配置物模型中采集方式为“平台计算”的只读数值属性。选择真实输入、算法、倍数/偏移、周期和有效期；输出可以绑定现有看板、历史曲线和规则。当前输入只能是原始采集点，禁止互相引用形成循环。累计值保留时区、归零策略、实际首样本覆盖和产品版本；无有效输入时停在等待状态，从“数据链路”查看原因。
