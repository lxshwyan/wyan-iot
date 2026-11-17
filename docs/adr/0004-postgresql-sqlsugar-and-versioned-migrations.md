# ADR-0004：PostgreSQL、SqlSugar 适配器与版本化迁移

- 状态：Accepted
- 日期：2026-10-08
- 决策人：平台项目
- 替代：无

## 背景

平台需要支持可替换数据库、国产数据库和不同客户的部署要求，但首个可验证持久化实现必须稳定、可迁移且不能让 ORM 渗入业务模块。产品和设备均属于租户数据，数据库约束必须阻止跨租户引用。生产发布也不能依赖 WebApi 多实例启动时抢占式改表。

## 决策

1. 首个关系型数据库实现使用 PostgreSQL 17；ORM 适配器使用 SqlSugar，驱动使用 Npgsql。
2. `Modules` 只声明 Store 端口和领域模型；SqlSugar 实体、查询与异常映射仅存在于 `Adapters/PostgreSql`。
3. 产品 Profile 增加 `TenantId`，产品、设备、父子关系和产品引用都由复合键或约束保证租户隔离。
4. 默认开发模式继续使用 InMemory；通过 `Persistence:Provider` 显式选择 `InMemory` 或 `PostgreSql`。
5. Schema 由独立 Migration Host 执行版本化 SQL。迁移记录文件名、SHA-256 校验值和应用时间；使用 PostgreSQL 事务级 advisory lock 串行化执行。
6. WebApi 不自动建库、同步表结构或执行迁移。数据库就绪检查只在 PostgreSQL Provider 启用时注册。
7. 后续数据库实现必须新增适配器和迁移实现，并通过相同端口契约测试；不得在领域或 API 中添加数据库类型判断。

## 影响

### 正面

- ORM 和数据库可替换边界清晰；
- 迁移可审查、可追溯，并能检测已发布脚本被修改；
- 多实例部署不会同时自动改表；
- 数据库约束与应用查询同时执行租户隔离。

### 代价与风险

- 新增部署前迁移步骤；
- SqlSugar 和 Npgsql 各自维护连接池，必须通过容量测试配置连接数；
- SQL 迁移需要为每个受支持数据库维护方言版本。

## 兼容与迁移

InMemory 是默认值，现有无数据库开发和测试流程保持可用。启用 PostgreSQL 前必须先运行 Migration Host；生产连接串只通过配置或 Secret 注入，不提交仓库。

## 验证

- 模块与架构测试验证 ORM 类型不进入 Domain、Application 和 Contracts；
- 使用真实 PostgreSQL 容器验证迁移首次执行、重复执行、校验值保护、Store CRUD、唯一性和租户隔离；
- 使用可选 Compose 持久化配置验证迁移先于 API 启动且 readiness 可用。
