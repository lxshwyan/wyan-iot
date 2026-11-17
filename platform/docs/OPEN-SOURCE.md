# 开源源码交付

平台仍处于 0.1.x 预发布线。本流程生成可检查、可重复的独立源码包；不创建公开仓库、版本标签、正式镜像或生产部署。

## 交付范围

`opensource.py` 只选择 `platform/`、所需 ADR、许可证与贡献/安全文件，以根目录 `OPEN_SOURCE.md` 作为公开包的 `README.md`。原 IDC 应用和生产运维目录不进入平台包。

包中不含 `.git`、安装依赖、构建产物、`.local`、计划文件或数据库；发现异常密钥文件、凭据 URL、个人绝对路径或非预期二进制时停止导出。每个文件的 SHA-256 写入 `SOURCE_MANIFEST.json`，ZIP 自身另有 `.sha256`。不自动修改或清理原仓库历史。

## 检查与导出

```sh
python3 platform/scripts/opensource.py audit
python3 platform/scripts/audit-licenses.py --check
./platform/scripts/check.sh --platform-only

# 需要 Gitleaks v8（PATH 或 GITLEAKS_BIN），否则使用 Docker 版
python3 platform/scripts/opensource.py export --output /tmp/wyan-iot-source.zip
```

导出前会在临时独立树执行 Gitleaks 源码扫描及文档链接检查。扫描器错误、敏感项或链接缺失都会停止，不生成一个被误认为通过的包。报告只显示位置与规则，不输出匹配值；已有 ZIP 不覆盖。同一组文件产生相同 ZIP 内容与校验和。Docker 默认扫描器为 `ghcr.io/gitleaks/gitleaks:v8.30.1`，可用 `--scanner-image` 选择预先核验的镜像；也可离线提供 Gitleaks 可执行文件。

解压后从候选目录按[快速开始](QUICKSTART.md)执行 `doctor/start`，使用独立状态目录与端口。验证完成执行 `stop`，保留验证实例数据，不影响原实例。

## 历史与敏感信息

源码包检查不等于 Git 历史已可公开。如果准备公开原仓库全部历史，需额外执行：

```sh
gitleaks git --log-opts=--all --redact=100 --exit-code=2 \
  --report-format=json --report-path=/private/path/history-report.json .
```

退出码 0 表示扫描完成且未发现；2 表示发现候选敏感项；其他非零表示工具失败。报告留在私有路径。命中后先人工分类，真实凭据先撤销/轮换，再处理历史与公开范围。不要把删除当前文件当作历史已经清理；也不要为准备源码包改写正在开发的原仓库。

自动扫描有规则覆盖边界。公开前还须确认客户资料、设备拓扑、报文、截图、日志及第三方素材的公开权利；未公开版本不应宣称已上线或已通过实机/生产容量认证。

## 许可与更新

项目声明与完整依赖证据见[第三方声明](../../THIRD_PARTY_NOTICES.md)。更新依赖后，先冻结安装/还原，再运行 `audit-licenses.py` 重新生成；未识别的许可证会阻止生成。清单包含开发依赖，不替代目标二进制或容器镜像的许可检查。
