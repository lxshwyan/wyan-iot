# 部署与运行

本文说明怎样选择部署档位并启动平台。生产环境的备份、升级、回滚和监控见[生产运维](OPERATIONS.md)。

首次本地体验优先使用[快速开始](QUICKSTART.md)的 `local.py doctor/start`，它保留 PostgreSQL 数据且不构建业务镜像；下文 Compose 档位用于了解和定制部署组合。

## 1. 环境要求

- Docker Engine 与 Docker Compose v2；
- 生产持久化使用 PostgreSQL 17 参考基线；
- 真实驱动使用 DeviceGateway；主动上报设备可按需准备 MQTT 5 Broker；
- 正式用户登录需要已有 OIDC 服务，参考实现为 Casdoor；
- 视频项目按需准备 MediaMTX 节点和独立录像空间；
- 源码开发使用 .NET 10 SDK、Node.js 和 pnpm；缺少本机 .NET 10 时可使用仓库的容器脚本。

所有示例默认只绑定 `127.0.0.1`。生产外网入口必须通过 HTTPS 反向代理，不能直接暴露数据库、媒体 Control API、Redis 或内部管理端口。

## 2. 选择部署档位

| 档位 | 何时使用 | 数据是否持久化 | 不包含 |
|---|---|---|---|
| Lite | 开发、产品体验、自动测试 | 否 | 正式身份、真实设备、生产恢复 |
| Standard | 单机正式试运行、小项目 | 是 | 设备协议运行面 |
| Gateway | 有 Modbus/SNMP/OPC UA 等真实设备 | 是 | 视频（除非叠加 Media） |
| Media | 有 Camera/NVR 直播或录像 | 是 | 不自动增加设备协议能力 |
| HA | API 需要横向扩展 | 是 | 数据库/Redis 自身高可用方案 |

## 3. Lite：本机快速体验

```sh
cd platform/deploy
docker compose --env-file env.example up --build
```

- Console：<http://127.0.0.1:5180/>
- Health：<http://127.0.0.1:5080/health>
- OpenAPI（Development）：<http://127.0.0.1:5080/openapi/v1.json>

Lite 默认不模拟设备控制回执，须配置真实 DeviceGateway 才能完成下行。显式 Simulator 仅供自动测试或设备联调；生产拒绝此模式。

Lite 使用 InMemory 和开发身份，重启后数据可能丢失，禁止作为生产部署。

## 4. Standard：持久化和正式身份

```sh
cd platform/deploy
cp env.persistence.example env.persistence
cp env.identity.example env.identity

docker compose \
  --env-file env.persistence \
  --env-file env.identity \
  -f compose.yaml \
  -f compose.persistence.yaml \
  -f compose.identity.yaml \
  up --build
```

开始前必须修改数据库密码、OIDC Authority/Audience 和首个平台管理员 Subject。生产 Secret 应由部署系统管理，不提交 `.env`、仓库、镜像或日志。

OIDC 应用登记：

- `{console-origin}/auth/callback`
- `{console-origin}/auth/silent-callback`
- `{console-origin}/auth/logout-callback`

Casdoor配置以[独立应用接入](CASDOOR.md)为准，将示例Authority替换成自己的身份服务。`IOT_CASDOOR_APPLICATION_NAME`选择应用级discovery，Client ID必须使用物联网独立应用的实际公开值。普通用户登录不创建组织；只有首位平台管理员进行初始化。

Console 使用 Authorization Code + PKCE，不需要 Client Secret。OIDC 只负责身份，租户角色和设备权限仍由平台管理。

## 5. Gateway：接入真实设备

```sh
cd platform/deploy
cp env.gateway.example env.gateway
mkdir -p drivers

docker compose \
  --env-file env.persistence \
  --env-file env.identity \
  --env-file env.gateway \
  -f compose.yaml \
  -f compose.persistence.yaml \
  -f compose.identity.yaml \
  -f compose.gateway.yaml \
  up --build
```

驱动目录只读挂载到 `/app/drivers`。生产保持 `IOT_DRIVER_REQUIRE_CHECKSUMS=true`，每个外部 DLL 提供同名 `.sha256` 文件。

只使用主动轮询驱动时保留 `IOT_MQTT_ENABLED=false`；确有设备/边缘网关主动上报时再配置 Broker、TLS、持久会话、账号和 Topic ACL。平台不捆绑生产 Broker。

一个设备命令只能有一个执行者。启用 DeviceGateway 命令执行后，中央 API Command Worker 必须关闭；组合 Gateway 与 HA 时设置 `IOT_CENTRAL_COMMANDS_ENABLED=false`。

### 5.1 Modbus 百设备联调

需要验证 Gateway 档位的真实 Modbus 上下行时，额外叠加 `compose.modbus-simulator.yaml`。该覆盖提供 100 个独立 Unit ID、驱动直连验收和平台资源幂等初始化，但不会进入默认或生产组合。完整命令、寄存器表和验收标准见[Modbus TCP 百设备联调](MODBUS-FLEET-SIMULATOR.md)。

## 6. Media：按需启用视频

没有视频需求时不要加载 `compose.media.yaml`。有需求时准备至少 24 字符的随机节点令牌：

```sh
cd platform/deploy
docker compose \
  --env-file env.persistence \
  -f compose.yaml \
  -f compose.persistence.yaml \
  -f compose.gateway.yaml \
  -f compose.media.yaml \
  up --build
```

生产把 HLS、WebRTC 和 Playback Public Base URI 设置到 Console 同一 HTTPS 域名下的 `/media/...` 路径，由反向代理转发。不要公开 MediaMTX Control API `9997`。录像卷需独立制定容量、保留和备份策略。

## 7. HA：横向扩展 API

```sh
cd platform/deploy
cp env.ha.example env.ha

docker compose \
  --env-file env.ha \
  -f compose.yaml \
  -f compose.persistence.yaml \
  -f compose.identity.yaml \
  -f compose.ha.yaml \
  up --build --scale api=2
```

HA 把后台任务放到单例 `workers`，多 API 实例通过同机房 Redis 同步 SignalR。负载均衡必须支持 WebSocket 和粘性会话。Redis 不是业务事实源，短时故障后客户端通过 REST 快照恢复。

## 8. 数据库迁移

持久化 Profile 先等待 PostgreSQL 健康，再运行一次性 Migration Host，成功后才启动 API。WebApi 不自动改表。

- 已发布 SQL 迁移禁止修改；
- 新结构只能新增顺序迁移；
- 发布采用 expand/contract；
- 迁移前必须备份；
- 测试数据库脚本只能指向名称为 `iot_platform_test` 的专用库。

### 规则连续判定迁移

`0034_rule_condition_timing` 仅给 `rule_evaluation_states` 增加可空的 `match_started_at`、`last_sample_at` 与时间先后约束，既有规则和状态可继续读取。规则条件仍保存在原 JSON 字段，旧单点请求使用默认配置。已发布旧 JSON 在停用时保持原文，不由重新序列化改变不可变版本。

迁移先于新 API/Worker/Gateway 启动。第一次启用持续时间时重新积累连续证据。旧版本引擎不能理解新组合条件、恢复值和持续时间，因而不能带着这些规则直接降级：先通过新版本的规则停用接口停用使用新条件的规则，停止规则消费进程，再按既有回滚手册恢复旧二进制；新增列与历史保留，不删除或反向迁移。

## 9. 启动后检查

1. `/health` 返回成功；
2. Console 能加载公开配置并完成登录；
3. 创建租户后可查看设备概览；
4. PostgreSQL 模式重启后租户和产品仍存在；
5. Gateway 在“驱动与协议”上报心跳、Manifest 和实例；
6. 有 MQTT 时验证错误凭据不能写入数据；
7. 有媒体时验证资源同步、短期授权和真实播放器出帧；
8. 审计中能追溯关键配置和控制操作。

## 10. 小服务器建议

先部署 Standard；需要真实协议设备时再叠加 Gateway，需要摄像机时再把媒体节点放在同机或独立机器。不要因为未来可能使用，就预先启动 Redis、Broker、媒体转码和多套数据库。资源规划应以真实设备数、点位周期、视频路数和保留期为准。


### 位置与可视化迁移

`0035_locations_and_visualizations` 新增设备位置、租户地图设置和独立可视化看板三个表，不修改旧首页看板。升级前备份并先执行迁移；降级应用时保留新增表和配置，不反向删除。底图请求由浏览器发起，网络需放通配置的地图样式、瓦片、字体和图标地址；私网部署可换自建服务，采集与 API 无此启动依赖。

API 基线现在是 `Commands:Transport=Disabled`、`Workers:CommandsEnabled=false`。使用真实设备时执行者为 DeviceGateway，不把打开 API Simulator 当作连接失败的解决方案。需要测试模拟回执时须显式配置，且只在隔离的开发/测试实例启用。

## 网关归属与实时扩展配置

持久模式默认`Gateway:EnforceOwnership=true`。每个实例配置固定、全平台唯一的`Gateway__Id`，并持久化自己的edge目录/密钥；页面由平台管理员授权组织，再分配根设备。`Gateway__OfflineLeaseSeconds`默认259200（72小时），允许15至604800秒；弱网采集时长与失联移交等待共同受此值约束。时钟须可靠同步；检测回拨或无法确认身份时停止，不能人工修改租约跳过旧执行者。恢复备份前停止原实例，不热复制正在运行的身份。

多API共享订阅记录仍需配置`ConnectionStrings__SignalRRedis`及相同身份/平台存储；具体连接通过backplane路由，发送前重新查当前授权。单节点不强制部署Redis。目标环境的多API Redis、身份撤销及容量另行验收。

迁移0041仅新增`gateway_runtime_reports.messaging_enabled`，旧网关行默认关闭；旧程序回退保留新列与通用文档/edge状态，不删配置、队列或密钥。升级前沿既有备份流程保存数据库和私有目录。当前没有发布正式镜像或部署生产。
