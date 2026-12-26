# Changelog

## 0.1.0-alpha.1 (unreleased)

- 建立独立 QQBot 仓库，保留 QQWP 来源提交对象、GPL-3.0 与原生第三方许可。
- 确定 .NET 10 LTS、Avalonia、SQLite 与 GitHub Actions-only 构建策略。
- 完成 Core、Protocol、Native、OneBot、Transport、Host、Desktop、CLI 与 SDK 的 alpha 源码实现。
- OneBot 38 API 目录、CQ/事件、HTTP/正向 WS/反向 WS/POST、SQLite 账号隔离 Int64 消息 ID、多账号 Host 与原生管理界面。
- 真实 QQWP 登录、网络、目录、消息与媒体门面；不支持能力明确失败，发送结果未知返回项目扩展码 1502 且禁止盲重发。
- 建立消息 ID、有界事件队列、资源安全、凭据存储、管理 IPC、连接启动失败与降级状态契约。
- 增加静态安全审查、Origin/Host 防护、表单请求支持、快速操作 `auto_escape`、`_async` 有界队列及审查回归测试。
- 尚未完成编译、自动化测试、六平台构建或真实 QQ 环境验收。
