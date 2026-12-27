# QQBot

基于 [QQWP](https://github.com/Jimmyxiao2009/QQWP) 独立开发的跨平台 OneBot 11 协议端与管理面板。保留经典 QQ 协议栈和原生 C 签名/加密实现，不依赖官方 QQ 客户端、QQNT、Electron、浏览器或外置 WebUI。

> **开发状态：alpha；六平台构建、自动化测试与打包已通过，真实 QQ 登录仍未验证。** 构建与测试由 GitHub Actions 执行；真实 QQ 登录、消息收发和跨网扫码未经验证。发行状态以 [GitHub Releases](https://github.com/Jimmyxiao2009/QQBot/releases)、[验收报告](docs/ACCEPTANCE.md) 与 [OneBot 支持矩阵](docs/ONEBOT-COMPATIBILITY.md) 为准。不得把源码或合成测试视为真实 QQ 协议可用。

## 与上游的关系

- 独立 Git 仓库与工作目录；审查基线为 QQWP `efb4b78fb1b1b3ff2b0f50d4a82a56d3e46b33fa`。
- 上游 UWP 客户端、Windows 10 Mobile 与最低 10240 支持保持原样，不在上游主分支开发 QQBot。
- 原生算法保持 C 实现并保留来源、GPL-3.0 与第三方许可，详见 [UPSTREAM.md](UPSTREAM.md)。
- QQBot 为 GPL-3.0-only 衍生项目，与腾讯无隶属关系。

## 设计目标

| 模块 | 职责 |
| --- | --- |
| `QQBot.Core` | 平台无关模型、状态机、事件、队列与存储接口 |
| `QQBot.Protocol` | QQWP 经典协议移植、登录、同步、心跳、消息与媒体 |
| `QQBot.Native` | 原生 C 算法、CMake、ABI 与跨平台加载 |
| `QQBot.OneBot` | OneBot 11 API、CQ 码、事件转换与明确失败响应 |
| `QQBot.Transport` | HTTP、正向/反向 WebSocket、HTTP POST |
| `QQBot.Host` | 多账号监督、配置、安全存储、资源策略、管理 IPC |
| `QQBot.Desktop` | Avalonia 原生管理界面，不含聊天客户端 |
| `QQBot.Cli` | 无 GUI Headless 宿主 |
| `QQBot.Sdk` | 可选 .NET 客户端 SDK |

目标平台为 Windows/Linux/macOS 的 x64 与 ARM64。优先 self-contained 发行；Headless 包不得包含 Avalonia 桌面运行时。

## 构建与运行

本任务环境禁止本机构建。请在 GitHub Actions 或你自己的开发机上依照 [BUILD.md](docs/BUILD.md) 构建。CI 不会自动登录 QQ，也不会把真实会话、二维码、Token 或聊天内容放入 artifact。

构建完成后，Headless 的基本命令为：

```sh
./qqbot doctor
./qqbot config validate --config ./qqbot.json
./qqbot accounts login --account qq-test
./qqbot run --config ./qqbot.json
```

Altare Ubuntu 26.04 x64 Sandbox 无需 root、systemd 或 Docker 的完整步骤见 [部署指南](docs/DEPLOYMENT.md)。Linux 用户态后台运行使用 `./scripts/qqbotctl.sh start|stop|restart|status`。跨网扫码的实际限制与本地协议端方案见 [登录网络说明](docs/LOGIN-NETWORK.md)。

首次登录仅接受用户明确授权的测试账号。二维码和凭据不得提交或上传。Desktop 与 CLI 共享 Host；管理 IPC 默认仅本机，Desktop 关闭窗口不拥有账号生命周期。

## OneBot 连接

所有通信可独立启用。默认 HTTP/WS 仅监听 `127.0.0.1`；非回环监听必须配置 Access Token。多账号不得共享同一个未区分账号的 OneBot 入口，以避免路由歧义。

```json
{
  "connections": [
    {
      "id": "onebot-main",
      "accountId": "qq-test",
      "kind": "onebot",
      "enabled": true,
      "oneBot": {
        "forward": {
          "enabled": true,
          "listen": "http://127.0.0.1:5700",
          "allowRemote": false,
          "maxMessageBytes": 1048576
        }
      }
    }
  ]
}
```

这是实际配置结构的连接片段；完整示例见 [config.example.json](config.example.json)，并以 `qqbot config validate` 和 [部署文档](docs/DEPLOYMENT.md) 为准。标准 API 的不支持项返回 `retcode: 1400`，不会返回伪造成功或假消息 ID。

## 安全与限制

- 默认不接受公网管理访问；Token、登录票据、二维码和原始认证包不得记录到普通日志。
- 用户提供的远程资源默认拒绝回环、私网、链路本地和云 metadata 地址；重定向逐跳复查，并限制大小与超时。
- 消息 ID 使用账号隔离的 SQLite 持久化正 Int64 映射，重启后保持稳定。
- 经典 QQ 协议服务端可能随时变更、拒绝登录或要求人工验证；此时进入明确的过期/错误状态，不无限重试。
- 当前没有代码签名凭据；不会声称发行包已签名。

## 文档

- [架构](docs/ARCHITECTURE.md) · [构建](docs/BUILD.md) · [部署](docs/DEPLOYMENT.md)
- [OneBot 支持矩阵](docs/ONEBOT-COMPATIBILITY.md) · [验收](docs/ACCEPTANCE.md)
- [安全](SECURITY.md) · [交接](docs/HANDOFF.md) · [贡献](CONTRIBUTING.md)
- [独立审查](docs/INDEPENDENT-REVIEW.md) · [审查处置](docs/REVIEW-RESOLUTION.md)
- [上游协议审查](docs/QQWP-PROTOCOL-AUDIT.md) · [原生审查](docs/QQWP-NATIVE-AUDIT.md)

## 免责声明

使用非官方协议存在账号受限、会话失效、协议不兼容和服务不可用风险。仅使用你有权使用的账号，遵守适用法律与平台规则。本项目不提供绕过账号安全验证、风控或伪造验证结果的功能。
