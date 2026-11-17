# 开放集成

开放集成用于第三方业务系统读取设备状态、发起控制、接收事件或同步到消息/数据库目标。浏览器和普通用户不应持有集成 Client Secret。

## 1. 认证模型

租户管理员在“开放集成”创建 API Client。`client_secret` 只返回一次，服务端只保存摘要。

可授予 Scope：

| Scope | 能力 |
|---|---|
| `telemetry.read` | 查询指定租户设备最新状态 |
| `commands.execute` | 发起单个/批量控制并查询结果 |
| `webhooks.read` | 预留的 Webhook 读取范围；订阅管理仍由用户权限控制 |

获取一小时 Bearer Token：

```http
POST /api/v1/oauth/token
Content-Type: application/x-www-form-urlencoded

grant_type=client_credentials&client_id=<guid>&client_secret=<secret>&scope=telemetry.read%20commands.execute
```

Scope 不能超过 Client 授权。撤销 Client 后已签发 Token 立即不可用。

## 2. 数据与控制 API

| 方法 | 路径 | 说明 |
|---|---|---|
| `GET` | `/api/v1/integration/devices/{deviceId}/state` | 读取最新状态 |
| `POST` | `/api/v1/integration/devices/{deviceId}/commands/{commandType}` | 提交单设备命令 |
| `GET` | `/api/v1/integration/commands/{commandId}` | 查询命令终态 |
| `POST` | `/api/v1/integration/commands/{commandType}/batch` | 提交批量命令 |
| `GET` | `/api/v1/integration/command-batches/{taskId}` | 查询批次及每台设备结果 |

控制请求必须带 8–200 字符的 `Idempotency-Key`。相同键和相同载荷返回同一资源；同一键不能用于不同载荷。High/Critical 命令还需：

```http
X-Control-Confirmation: <commandType>
```

`202 Accepted` 只表示可靠受理。集成方必须查询终态或订阅 `command.updated`。

## 3. Webhook

当前事件：

- `telemetry.updated`
- `command.updated`

每次投递包含：

```text
X-IoT-Delivery-Id: <guid>
X-IoT-Event-Type: telemetry.updated | command.updated
X-IoT-Timestamp: <unix-seconds>
X-IoT-Signature: sha256=<hex-hmac>
```

签名正文是 `timestamp + "." + rawRequestBody`，使用 HMAC-SHA256。接收方必须：

1. 校验时间窗口；
2. 用常量时间比较签名；
3. 按 Delivery ID 幂等；
4. 成功后返回 2xx；
5. 对新增字段保持兼容。

平台对网络、DNS 和非 2xx 进行有上限的指数退避，最终失败进入 DeadLetter。Webhook 失败不会阻塞设备采集或命令落库。

订阅只接受无内嵌凭据的 HTTPS URL。平台拒绝 loopback、link-local、私网、混合 DNS 结果和自动重定向，防止 SSRF。内网系统应使用受控公网/DMZ 接收器或经过安全评审的新传输适配器。

## 4. 数据目标

平台可把 `telemetry.updated`、`device.event.received`、`command.updated` 可靠投递到：

- MQTT 5；
- Redis Stream 或 Pub/Sub；
- PostgreSQL 接收表。

配置加密保存，列表不回显密码和连接串。消费方始终按 Delivery ID 幂等。

MQTT Topic 可使用 `{eventType}`、`{subscriptionId}` 占位符，生产启用 TLS 和独立写账号。需要离线追赶时使用 Redis Stream，Pub/Sub 不提供补偿消费。

PostgreSQL 目标表至少包含：

```sql
delivery_id uuid primary key,
event_id text,
tenant_id uuid,
event_type text,
occurred_at timestamptz,
payload jsonb
```

## 5. 错误与兼容

- API 路径使用 `/api/v1`；
- 错误使用 Problem Details，并包含稳定 `errorCode` 和 `traceId`；
- 调用方应容忍响应新增字段，不依赖 JSON 字段顺序；
- 超时重试使用同一幂等键；
- Secret、Access Token 和签名密钥不得进入 URL、日志和错误详情；
- 第三方系统不得直接读取平台数据库代替 API。

生产接入前应验证令牌撤销、权限不足、重复请求、超时、Webhook 重试/死信和消费幂等。


## 控制台查询与规则扩展合同

这些入口沿用当前平台身份和租户授权，不替代第三方集成端点的 Scope。

| 方法 | 路径 | 行为 |
|---|---|---|
| GET | `/api/v1/devices/search` | `tenantId` 必填；`search`、`productProfileId`、`groupId`（包含下级）、`connectivity`、`lifecycleStatus`、`kind` 可选；`page` 默认 1、`pageSize` 默认 10且最大 100；返回 `items/total/page/pageSize` |
| GET | `/api/v1/tenants/{tenantId}/capabilities` | 当前主体的有效 `action/resourceType` 列表；不要求权限管理能力，不能查询他人权限 |
| POST | `/api/v1/rules/{id}/preview?tenantId=...` | `values` 为点位到数值的字典；返回 `matches/recovered/requiredSamples/durationSeconds/maximumSampleGapSeconds/executesActions`，最后一项恒为 false |
| POST | `/api/v1/rules/{id}/deprecate?tenantId=...` | 停用当前已发布规则，记录审计，不删除版本和告警 |

规则 `condition` 追加可选字段 `durationSeconds`（0–86400，默认 0）、`recoveryThreshold`（默认空）、`additionalConditions`（最多 7 个 `pointId/operator/threshold`）、`matchMode`（All/Any，默认 All）和 `maximumSampleGapSeconds`（1–86400，默认 300）。旧的单点请求保持有效。附加点位必须属于同一设备的数值模型，并在同次上报中出现；缺失或坏值不会作为恢复证据。源设备需有读取数据权限，联动目标需有执行控制权限。

看板追加 `online-metric`、`command-metric`、`access-flow`、`offline-metric`、`failed-command-metric`、`telemetry-value` 和 `telemetry-trend` 类型。后两种配置必须包含本租户 `deviceId` 与模型 `pointId`，趋势可选 `timePreset`（1h/6h/24h/7d）；保存时校验资源、权限与类型。布局仍使用 `expectedRevision`，不覆盖他人的并发修改。

## 控制台地图与看板配置 API

地图、位置和独立可视化端点使用用户会话与资源授权，不复用集成 Client Scope。接口、修订字段和绑定校验见[设备地图与可视化](VISUALIZATION.md)。设备 `PUT /devices/{id}/configuration` 可附带 `productProfileId`，与新连接配置一起原子更新；产品草稿定义可附带 `manufacturer` 和 `model`，省略时保留原值。规则创建可附带 `sourceRuleId`，生成同一规则链的新草稿，发布时替代旧版本。
