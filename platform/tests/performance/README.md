# 性能测试入口

`reference-workload.json` 是一万设备参考场景的机器可读定义，`validate-profile.mjs` 防止文档、代码和测试对容量口径理解不一致。

`platform/backend/tools/IoTPlatform.LoadTest` 已提供进程内规范化摄取微基准，可运行：

~~~sh
./platform/scripts/dotnet.sh run --project platform/backend/tools/IoTPlatform.LoadTest -c Release -- 100 20
./platform/scripts/dotnet.sh run --project platform/backend/tools/IoTPlatform.LoadTest -c Release -- 1000 20
./platform/scripts/dotnet.sh run --project platform/backend/tools/IoTPlatform.LoadTest -c Release -- 10000 20
~~~

历史进程内结果仅用于算法和数据结构回归。它不包含 MQTT、网络、PostgreSQL、规则、Webhook、SignalR 和浏览器，不能当作一万设备生产认证。目标环境仍需增加：

- `smoke-100`：每次提交；
- `regression-1000`：候选版本；
- `capacity-10000`：端到端长稳专项环境；
- 数据库变慢、重连风暴、Webhook 失败和批量命令等故障场景。

结果必须按[生产运维](../../docs/OPERATIONS.md)记录硬件、版本、配置、吞吐、P50/P95/P99、错误率、积压、CPU、内存和 GC。

2026-11-03本机验证：Docker Desktop ARM64、15逻辑处理器、.NET 10.0.12。进程内1000设备×20点共20000点耗时191.94ms，P95为7.196ms，仍仅代表InMemory微基准。独立恢复的PostgreSQL 17实例通过真实设备凭据、HTTP入口，以8并发写入500条×4点，500条全部受理，耗时2.17秒，P50/P95/P99为19.22/118.64/152.61ms。后一项只验证单设备的短时网络和数据库链路，没有长稳、跨设备公平性或资源饱和测量，不定义生产容量或SLA。
