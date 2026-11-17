# 微言账号登录（Casdoor）

微言物联网平台使用独立 Casdoor 应用完成用户登录。浏览器跳转到 Casdoor，不在物联网页面收集密码；授权码通过 PKCE S256 交换令牌。API 校验签名、issuer、audience 和有效期。用户身份和业务授权分别管理，Casdoor 登录成功不自动赋予设备或管理员权限。

## 应用登记

在 Casdoor 为物联网平台创建独立应用，例如 `app-wyan-iot`，显示名称为“微言物联网平台”。不要使用门户、表单或其他产品的 Client ID。应用名称和系统生成的公开 Client ID 是两个值。

配置授权码模式和 PKCE S256，允许物联网平台实际浏览器 Origin，并登记精确回调：

| 用途 | 地址 |
|---|---|
| 登录回调 | `{console-origin}/auth/callback` |
| 静默续期 | `{console-origin}/auth/silent-callback` |
| 退出回调 | `{console-origin}/auth/logout-callback` |

页面由 Casdoor 承担密码、社交登录、MFA 和账号恢复。物联网自己的入口只显示中文品牌和“使用微言账号登录”；应用名称、图标可配置为平台发布后的 `/brand/mark.svg`，也可从源码公开品牌目录取得 SVG 素材。

## 服务端配置

使用部署目录的 `env.identity.example` 和 `compose.identity.yaml`，与 PostgreSQL、Gateway 等配置组合。示例中的 Client ID 和首位管理员 subject 为空，必须从实际应用/账号配置；这里没有内置或复用其他产品凭据。

| 配置 | 含义 |
|---|---|
| `IOT_CASDOOR_AUTHORITY` | 自己的对外 issuer，例如 `https://auth.example.com`；示例域名需替换 |
| `IOT_CASDOOR_APPLICATION_NAME` | 物联网独立应用名称；配置后使用该应用 discovery/JWKS |
| `IOT_CASDOOR_AUDIENCE` | Casdoor 生成的公开 Client ID，同时用于 API audience 校验 |
| `IOT_CASDOOR_CONSOLE_SCOPE` | 通常为 `openid profile email` |
| `IOT_BOOTSTRAP_PLATFORM_ADMIN` | 首位平台管理员的精确 subject；不从任意客户端角色声明推导管理员 |
| `IOT_CASDOOR_REQUIRE_HTTPS_METADATA` | 正式环境保持 `true` |

应用级发现地址为 `{authority}/.well-known/{application-name}/openid-configuration`；authority 仍是 issuer，不能把 discovery 地址直接填进 authority。未设置应用名称时兼容全局发现。前后端从同一份服务端公开配置读取 Client ID、issuer 和 metadataUrl；公开接口不返回 Client Secret 或 bootstrap 管理员名单。

Console 不需要 Client Secret。只把密码等凭据存入部署系统的 Secret，不写进前端、Git 或文档。

## 登录后的行为

- 已授权账号直接进入设备工作台，品牌区只显示“微言物联网平台”。
- 没有组织成员权限的账号显示等待管理员开通访问，不出现创建组织表单。
- 首位平台管理员在尚无业务组织时完成一次平台初始化。普通成员不执行该操作。
- 多组织账号可以在工具栏切换组织。后端 `tenantId`、租户/资源授权与数据隔离保持兼容，组织名不充当用户身份或产品名称。
- 退出调用 Casdoor 的 OIDC 退出流程，登录后恢复原来的站内页面；外部返回地址会被拒绝。

## 验证

运行公开配置检查，不需要账号密码或 Secret：

```sh
IOT_CASDOOR_AUTHORITY=https://auth.example.com node platform/scripts/check-casdoor.mjs
```

它检查 issuer、发现接口、授权/令牌/退出端点、PKCE S256 和公开签名密钥。该检查不执行账号登录，不能证明应用登记、回调或成员授权已完成。真正启用还需独立应用的公开 Client ID、已登记的实际回调 Origin 和初始管理员 subject。

自动测试覆盖 API JWT 签名、issuer/audience/有效期、无令牌拒绝、管理员 subject、未授权账号、回调恢复与外部返回地址防护。浏览器协议验证使用隔离 Client ID 观察实际 SDK 生成的 S256 授权请求，在账号登录前拦截；不将此称为生产 Casdoor 账号联调通过。

本地 Lite 模式仍显式使用 `Identity__Provider=Development`，用于开发测试。未知或损坏身份配置不会退回开发管理员；正式部署使用 Casdoor 组合，不能把 Lite 自动身份当作正式登录。

参考：[Casdoor OIDC](https://github.com/casdoor/casdoor-website/blob/master/docs/how-to-connect/oidc-client.md)、[OAuth 与 PKCE](https://github.com/casdoor/casdoor-website/blob/master/docs/how-to-connect/oauth.md)。
