# 架构决策记录（ADR）

ADR 用于记录会长期影响结构、依赖、数据、部署或兼容性的决定。已经接受的 ADR 不直接改写；需要改变时新增 ADR 并标记被替代关系。

## 状态

`Proposed` → `Accepted` → `Deprecated` 或 `Superseded`

## 索引

| ADR | 决策 | 状态 |
|---|---|---|
| [0001](0001-platform-directory-boundary.md) | 新平台使用独立 `platform/` 边界 | Accepted |
| [0002](0002-modular-monolith-first.md) | 模块化单体优先 | Accepted |
| [0003](0003-minimum-dependency-policy.md) | 最小依赖和适配器隔离 | Accepted |
| [0004](0004-postgresql-sqlsugar-and-versioned-migrations.md) | PostgreSQL、SqlSugar 适配器与版本化迁移 | Accepted |
| [0005](0005-asynchronous-command-and-batch-result-contract.md) | 异步命令与批量结果契约 | Accepted |
| [0006](0006-complete-iot-core-before-industry-applications.md) | 先完成 IoT Core，再建设行业应用 | Accepted |
| [0007](0007-durable-observation-outbox-and-worker-ownership.md) | 可靠观察 Outbox 与单一 Worker 所有权 | Accepted |
| [0008](0008-console-query-bindings-and-rule-conditions.md) | 控制台查询、数据绑定与规则条件兼容 | Accepted |
| [0009](0009-device-map-and-configurable-visualizations.md) | 设备位置与独立可视化看板 | Accepted |
| [0010](0010-durable-edge-and-atomic-telemetry.md) | 边缘持久队列与原子遥测提交 | Accepted |
| [ADR-0011](0011-resource-realtime-point-sampling-and-gateway-ownership.md) | 资源实时授权、逐点采集与网关唯一执行 | Accepted（本地候选） |

## 模板

~~~markdown
# ADR-NNNN：标题

- 状态：Proposed
- 日期：YYYY-MM-DD
- 决策人：
- 替代：无

## 背景

## 决策

## 影响

### 正面

### 代价与风险

## 兼容与迁移

## 验证
~~~
