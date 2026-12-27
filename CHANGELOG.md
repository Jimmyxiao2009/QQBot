# Changelog

## 0.1.0-alpha.1

- 建立独立 QQBot 仓库，保留 QQWP 来源提交对象、GPL-3.0 与原生第三方许可。
- 确定 .NET 10 LTS、Avalonia、SQLite 与 GitHub Actions-only 构建策略。
- 完成 Core、Protocol、Native、OneBot、Transport、Host、Desktop、CLI 与 SDK 的 alpha 源码实现。
- OneBot 38 API 目录、CQ/事件、HTTP/正向 WS/反向 WS/POST、SQLite 账号隔离 Int64 消息 ID、多账号 Host 与原生管理界面。
- 真实 QQWP 登录、网络、目录、消息与媒体门面；不支持能力明确失败，发送结果未知返回项目扩展码 1502 且禁止盲重发。
- 建立消息 ID、有界事件队列、资源安全、凭据存储、管理 IPC、连接启动失败与降级状态契约。
- 增加静态安全审查、Origin/Host 防护、表单请求支持、快速操作 `auto_escape`、`_async` 有界队列及审查回归测试。
- 修复 Core/Native/OneBot/SDK/Desktop 首轮编译阻塞，并修复 CLI 事件投影构造器与 Host 配置可空检查。
- 六平台 GitHub Actions 全部通过原生 CTest、全 solution xUnit、self-contained Headless/Desktop 打包与 packaged smoke；Linux x64 实测 792 个用例发现、791 通过、0 失败、1 个 WebP 用例按构建配置不执行。
- 修复 SQLite 消息键查重、管理监听回环校验、OneBot 参数校验与 CQ JSON、WebSocket 超时/重连、Windows 原生路径、可执行文件名、macOS bundle 与 chiseled Docker 初始化等集成问题。
- Avalonia 12 兼容：迁移已移除/重命名的控件 API，保留凭据输入、日志过滤和 Desktop 管理功能。
- 新增 Linux 用户态 `qqbotctl.sh` 监督器：无需 root、systemd 或 Docker，支持持久数据、崩溃退避恢复、优雅停止、重复启动保护和日志轮转。
- 新增 Altare 专用配置与部署文档；Linux Headless 可显式使用 AES-GCM key-file 凭据，不强制 Secret Service。
- 注销和删除账号时清理经典 QQ 票据凭据，不再只停止进程。
- Release 工作流从六平台同架构 runner 重新构建、测试、打包并发布真实 Alpha prerelease，包含 self-contained Headless/Desktop、Linux Docker 镜像包和 SHA-256。
- 真实 QQ 扫码、票据恢复、消息收发、跨网登录与长期在线仍未验证；不得将自动化测试视为真实 QQ 成功证明。
- Windows/macOS 发行物未签名、未公证。
