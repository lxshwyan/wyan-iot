# ADR-0007：可靠观察事件与单一 Worker 所有权

- 状态：Accepted
- 日期：2026-10-08
- 替代：无

## 背景

DeviceGateway 和 WebApi 可以分进程部署。若网关在保存遥测或命令终态后只直接调用 SignalR、规则或 Webhook，进程崩溃和下游短时故障会造成“数据库已有结果，但浏览器和第三方永远收不到”的断链。多 API/Gateway 实例同时运行后台领取器还会重复执行命令。

## 决策

1. 遥测持久化与 `telemetry_observation_outbox` 在同一可靠提交路径后确认 MQTT 处理；
2. PostgreSQL 中命令终态更新和 `command_observation_outbox` 在同一事务提交；取消命令也复用该原子提交；
3. WebApi Worker 从观察 Outbox 触发规则、SignalR 和 Webhook，失败重试并最终进入 DeadLetter；
4. Webhook 使用自己的持久投递表，不反压设备接入或命令执行；
5. HA 部署只允许一个中央后台 Worker 服务；由 DeviceGateway 执行命令时关闭中央命令 Dispatcher；
6. Redis SignalR backplane 只传播实时消息，不作为事实源或可靠队列。

## 影响

### 正面

- 进程崩溃或下游故障后可恢复；
- 网关与 API 解耦，命令结果不会因网关没有 SignalR 连接而丢失；
- 业务提交不依赖浏览器/Webhook 在线；
- Worker 所有权可以从部署配置审计。

### 代价与风险

- 最终通知存在短暂延迟；
- 观察表需要保留和清理策略；
- 当前命令领取还不是多 Gateway 的分布式设备租约，不能无配置地横向复制 Gateway。

## 兼容与迁移

通过新增 `0012_telemetry_observation_outbox.sql` 和 `0014_command_observation_outbox.sql` 扩展 Schema，不修改既有迁移。InMemory 模式使用进程内直接观察或空观察器，仅用于开发测试。

## 验证

- 模块测试覆盖可靠提交、重试和命令终态；
- PostgreSQL 契约测试覆盖两类观察 Outbox；
- API 测试覆盖 SignalR/命令结果和批量终态；
- Compose HA/Gateway 渲染检查单例命令执行配置。
