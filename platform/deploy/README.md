# 部署配置目录

本目录提供可组合的 Docker Compose Profile：

| 文件 | 作用 |
|---|---|
| `compose.yaml` | Lite 基础 API + Console |
| `compose.persistence.yaml` | PostgreSQL + Migration |
| `compose.identity.yaml` | OIDC/Casdoor 身份 |
| `compose.gateway.yaml` | DeviceGateway、驱动目录和可选 MQTT |
| `compose.modbus-simulator.yaml` | 可选的 100 台 Modbus TCP 真实协议联调、初始化与验收工具 |
| `compose.media.yaml` | 可选 MediaMTX 视频节点 |
| `compose.ha.yaml` | 多 API、单例 Worker 和 Redis backplane |

本地Lite开发体验（显式开发管理员，不是正式登录）：

```sh
cd platform/deploy
docker compose --env-file env.example up --build
```

完整组合、OIDC 回调、Secret、Gateway、媒体、HA、迁移和启动检查见[部署与运行](../docs/DEPLOYMENT.md)。备份、恢复、发布和故障处置见[生产运维](../docs/OPERATIONS.md)。

示例环境文件只用于本地。生产密码、Token、证书和连接串必须由部署系统的 Secret 管理，不能提交仓库或写入镜像。

正式用户登录组合必须启用`compose.identity.yaml`并填写`env.identity.example`中的实际Client ID和管理员subject；参见[Casdoor接入](../docs/CASDOOR.md)。
