# 第三方依赖与许可证

本项目自有源码使用 [Apache-2.0](LICENSE)。这不改变第三方组件的许可证，也不表示所有间接依赖均使用开源许可证。

精确包名、已解析版本、声明、原始 NuGet 元数据和许可证文本见[机器可读清单](platform/licenses/inventory.json)。该清单包含前端工作区、后端完整解决方案及构建/测试依赖，不是生产镜像的软件物料清单。npm 平台专用的可选包只列出当前系统实际安装的版本；换系统或正式分发二进制时，需重新生成对应目标的清单。

独立[园区运维演示](platform/examples/campus-operations/README.md)使用 Three.js 0.180.0（MIT），离线 HTML 内嵌 Three.js 及其许可原文。esbuild 0.28.2（MIT）用于构建。示例的依赖以其目录内的 npm 锁文件为准。

## 需要区分的条款

| 组件 | 核对结果与分发边界 |
|---|---|
| React、TDesign、NewLife、Modbus、SNMP、BACnet、S7 等 | 以清单固定版本和证据为准，保留各自声明；不能仅凭项目名称推断未来版本许可 |
| OPC Foundation UA 2.0.0 系列 | 当前 NuGet 包内 `LICENSE.txt` 为 OPC Foundation MIT License 1.00；已保留原文，不沿用旧版本的许可结论 |
| lightningcss 及当前安装的平台原生包 | MPL-2.0，当前用于前端构建。分发或修改这些组件时遵循其文件级源码义务；不能把构建工具的许可证改写为项目的 Apache-2.0 |
| Microsoft.Data.SqlClient.SNI.runtime 5.2.0 | SQL 相关间接依赖；使用包内 Microsoft Software License Terms，清单标为 `LicenseRef-Microsoft-SNI`。保留全文。当前开源交付只包含平台源码，不捆绑此原生二进制；今后分发含此依赖的程序或镜像，须核对该目标的条款与可再分发范围 |
| 旧式 NuGet 元数据 | 缺少 SPDX 或只声明文件/链接的版本，在 `platform/licenses/overrides.json` 记录逐包人工核对依据；未知许可会使生成脚本失败 |

## 维护

```sh
# 先按锁文件安装前端并还原后端解决方案
pnpm --dir platform/frontend install --frozen-lockfile
./platform/scripts/dotnet.sh restore platform/backend/IoTPlatform.sln --locked-mode
python3 platform/scripts/audit-licenses.py

# 不联网，验证依赖输入及许可证据没有漂移
python3 platform/scripts/audit-licenses.py --check
```

默认读取本机 NuGet 缓存；容器构建时可只读使用 `dotnet.sh` 的 `iot-platform-nuget` 卷，也可传 `--nuget-cache <目录>`。脚本不上传源码或配置。新增未知条款时先审核实际版本的包内 LICENSE，再更新显式例外；不得将未知许可统一填成 MIT。

本源码包不包含 Docker 基础镜像、瓦片、地名搜索数据、厂商固件或 SDK。这些外部制品和服务的许可、署名、网络与使用条件由部署者另行核对。地图数据来源说明见[可视化](platform/docs/VISUALIZATION.md)。
