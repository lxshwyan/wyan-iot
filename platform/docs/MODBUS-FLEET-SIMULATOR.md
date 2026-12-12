# Modbus TCP 百设备联调

本工具用于验证平台的真实 `Modbus TCP → DeviceGateway → 遥测存储 → SignalR/REST → 设备工作台` 链路。它在一个 TCP 端口上提供 100 个彼此隔离的 Unit ID，不向前端注入数据，也不绕过产品、设备、驱动、生命周期或命令状态机。

模拟器只能证明平台协议实现和接入流程可用，不能替代具体厂商型号、固件和寄存器表的硬件认证。

## 一键启动完整链路

```sh
cd platform/deploy
cp env.persistence.example env.modbus
# 修改 env.modbus 中的本地数据库密码；不要提交该文件。

docker compose \
  --env-file env.modbus \
  -f compose.yaml \
  -f compose.persistence.yaml \
  -f compose.gateway.yaml \
  -f compose.modbus-simulator.yaml \
  up --build -d
```

也可手动验证首台接入。在控制台打开「产品模板 → Modbus TCP 通用环境控制器」，下载 1、2 号联调设备 JSON，使用该模板创建并发布产品草稿，再到「设备导入」选择已发布的产品和下载的文件。先检查预检结果，再确认导入；已经运行过下方批量初始化的环境会出现相同设备编号，请使用已有设备查看首报。两条记录均使用本地联调服务的地址和模板当前默认点位配置，Unit ID 分别为 1、2。

先用平台真实驱动直接验收 100 个 Unit ID 的读取、启停、设定值写入和回读：

```sh
docker compose \
  --env-file env.modbus \
  -f compose.yaml \
  -f compose.persistence.yaml \
  -f compose.gateway.yaml \
  -f compose.modbus-simulator.yaml \
  --profile tools run --rm modbus-verify
```

结果必须为 `Total: 100`、`Succeeded: 100`、`Failed: 0`。然后初始化平台资源：

```sh
docker compose \
  --env-file env.modbus \
  -f compose.yaml \
  -f compose.persistence.yaml \
  -f compose.gateway.yaml \
  -f compose.modbus-simulator.yaml \
  --profile tools run --rm modbus-provision
```

初始化命令是幂等的：

- 空平台会创建“Modbus 设备联调空间”；已有一个租户时直接使用；存在多个租户时通过 `IOT_TENANT_ID` 明确选择。
- 从 `Modbus TCP 通用环境控制器` 模板创建并发布产品，驱动固定为 `core.modbus-tcp`。
- 创建缺少的 `modbus-env-001` 至 `modbus-env-100`，连接方式为“网关主动采集”。
- 所有设备使用 `modbus-simulator:1502`，Unit ID 为 1 至 100，并在 Gateway 可用后激活。
- 建立“Modbus TCP 设备”根分组和每 10 台一个的二级分组。

打开 <http://127.0.0.1:5180/#/devices>，进入任意设备后可查看：

- 在线状态与最后采集时间；
- 实时状态、历史数据、质量码和数据来源；
- 产品物模型和 Modbus 驱动；
- “设置运行状态”和“设置目标温度”命令及真实回读结果；
- 诊断会话中的请求帧、响应帧、耗时和错误。

## 寄存器约定

| 地址 | 类型 | 平台点位 | 含义 |
|---|---|---|---|
| `coil:0` | Boolean/RW | `equipment.running` | 运行状态，可控制 |
| `holding:0` | Int16 × 0.1 | `environment.temperature` | 环境温度 |
| `holding:1` | UInt16 × 0.1 | `environment.humidity` | 环境湿度 |
| `holding:2` | UInt16 × 0.1 | `power.voltage` | 工作电压 |
| `holding:3` | UInt16 × 0.01 | `power.current` | 工作电流 |
| `holding:4` | UInt16 × 0.01 | `power.active_kw` | 有功功率 |
| `holding:5..6` | UInt32 × 0.1 | `power.energy_kwh` | 累计电量 |
| `holding:7` | UInt16 | `operation.alarm_code` | 0 正常、1 高温、2 周期维护 |
| `holding:8` | UInt16 | `operation.heartbeat` | 心跳计数 |
| `holding:10` | Int16/RW | `control.temperature_setpoint` | 15–35 ℃，可控制 |
| `holding:20` | UInt16 | `device.unit_id` | 设备 Unit ID |
| `discrete:0` | Boolean | `operation.alarm_active` | 是否存在告警 |

支持功能码 01、02、03、04、05、06、15 和 16。未知 Unit ID 返回网关目标无响应异常；非法地址或写入值返回标准 Modbus 异常，便于验证平台错误处理。

真实驱动会按功能码合并严格连续的点位读取，并且不会跨越未定义寄存器，避免部分设备因访问地址空洞而拒绝整段请求。当前模板每台设备每轮从逐点约 12 个读取请求降为 5 个，减少 100 台设备轮询开销的同时保持对真实硬件的兼容性。

## 不使用 Docker

有本机 .NET 10 SDK 时可分别运行：

```sh
cd platform/backend
dotnet run --project tools/IoTPlatform.ModbusSimulator -- serve
dotnet run --project tools/IoTPlatform.ModbusSimulator -- verify
dotnet run --project tools/IoTPlatform.ModbusSimulator -- provision \
  --api-url http://127.0.0.1:5080 \
  --device-host 127.0.0.1
```

`provision` 仍要求 WebApi、PostgreSQL 和 DeviceGateway 已启动。Docker 内的 Gateway 访问宿主模拟器时，`--device-host` 使用 `host.docker.internal`；同一 Compose 网络内使用 `modbus-simulator`。

## 停止与清理

```sh
docker compose \
  --env-file env.modbus \
  -f compose.yaml \
  -f compose.persistence.yaml \
  -f compose.gateway.yaml \
  -f compose.modbus-simulator.yaml \
  down
```

该命令不删除 PostgreSQL 数据卷。只有明确不再需要本地联调数据时，才由使用者自行决定是否删除对应卷。
