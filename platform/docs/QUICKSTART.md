# 本地快速开始

本流程面向 macOS/Linux；Windows 使用 WSL2。默认只监听本机，使用持久化 PostgreSQL、开发身份和真实 DeviceGateway。它不要求注册微言账号，也不预置虚拟设备。

## 1. 准备与检查

安装 Python 3.10+、Node.js 26 和 Docker，并启动 Docker 的 Linux 容器环境：

```sh
npm install --global pnpm@11.9.0
python3 platform/scripts/local.py doctor
```

从源码根目录执行。`doctor` 检查工具版本、Docker 和端口配置，不创建实例、数据库、容器或凭据。没有本机 .NET 10 SDK 时，后续构建会用官方 SDK 容器。首次运行需下载容器镜像、NuGet 和 npm 依赖；离线或网络不通时，先解决依赖访问。

如果宿主机能访问 NuGet，而 SDK 容器报 DNS 或网络错误，检查 Docker 的 DNS/代理。确需使用已有 HTTP 代理时，可显式设置 `IOT_DOTNET_PROXY_URL` 为容器可达的地址，再运行启动或检查；绕过列表可设 `IOT_DOTNET_NO_PROXY`。容器中的 `127.0.0.1` 指向容器自身；Docker Desktop 的宿主入口通常为 `host.docker.internal`。代理配置属于本机环境，不写进源码或 Issue。

## 2. 启动

```sh
python3 platform/scripts/local.py start
```

打开 <http://127.0.0.1:5183/>；API 就绪检查为 <http://127.0.0.1:5083/health/ready>。首次构建耗时取决于网络和机器，进度写入 `.local/iot/local.log`。

首次进入后，由本地开发管理员创建组织；从“产品模板”复制一个产品草稿，核对物模型与驱动配置，发布产品版本，再注册设备。真实采集前需要可达的协议对端及正确配置，不会以演示数值替代失败数据。步骤见[设备接入](DEVICE-ONBOARDING.md)；没有硬件时，可在独立测试实例使用[Modbus 百设备联调](MODBUS-FLEET-SIMULATOR.md)，其结果属于协议验证。

## 3. 状态、停止与日志

```sh
python3 platform/scripts/local.py status
python3 platform/scripts/local.py stop
```

`stop` 只停止本实例，保留数据库卷、运行快照、密钥及备份。API 与网关错误检查本实例容器日志，前端日志为 `.local/iot/console.log`。日志和实例文件可能包含设备或运行信息，提交 Issue 前先脱敏。

再次 `start` 会构建新的程序快照，已有数据库先备份、再迁移；新程序就绪失败时恢复原程序。数据库迁移仍是只增策略；恢复数据的要求见[生产运维](OPERATIONS.md)，不要手工删除数据卷。

## 4. 隔离实例与端口冲突

默认数据位于源码根的 `.local/iot/`，目录按私有权限创建。想使用另一组端口或验证源码包时，对每条命令保持相同的实例目录：

```sh
export IOT_LOCAL_STATE_DIR="$PWD/.local/my-test"
export IOT_LOCAL_API_PORT=15083
export IOT_LOCAL_CONSOLE_PORT=15183
python3 platform/scripts/local.py doctor
python3 platform/scripts/local.py start
# 完成后仍在相同环境中执行
python3 platform/scripts/local.py stop
```

两个端口应不同且在 1024–65535 内。若端口被其他应用占用，修改本实例端口；不要结束不明进程。新实例使用独立命名的容器、网络、数据库卷和密钥。不同状态目录指向同一设备时，仍须遵守[网关采集归属](WORKFLOWS.md)。

## 5. 备份与验证还原

```sh
python3 platform/scripts/local.py backup
python3 platform/scripts/local.py verify-backup /absolute/path/to/iot-backup.tar.gz
```

`backup` 输出私有备份文件路径。`verify-backup` 在独立临时数据库验证，不替换当前数据。备份含数据库、密钥和网关状态，不上传 Issue 或源码仓库。

替换当前实例数据须使用 `restore <备份> --replace`；这会先备份当前实例。不要为试用执行此操作。

## 正式使用与开发

正式身份、HTTPS、通知、真实设备和容量验收按[部署与运行](DEPLOYMENT.md)配置。开发验证运行 `./platform/scripts/check.sh --platform-only`，详见[二次开发指南](DEVELOPMENT.md)。当前版本与兼容边界见[支持策略](COMPATIBILITY.md)。
