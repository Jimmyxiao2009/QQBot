# QQ 登录、会话与跨网限制

核对日期：2026-12-27。本文区分当前源码事实、官方公开说明、其他项目经验和未证实推测。没有执行真实 QQ 登录。

## 当前实现

- 协议画像为 `com.tencent.qqlite 9.0.1`，扫码请求包含持久 GUID；握手 TLV 中的 Android/网络字段是固定画像，不是用户当前真实网络。服务端仍可从实际 TCP/HTTPS 出口观察来源。
- SSO 传输为 `TcpClient` 直连 `msfwifi.3g.qq.com:8080`；ECDH 握手访问 `https://keyrotate.qq.com/rotate_key`。
- 当前没有 QQ 专用 SOCKS/TUN/连接工厂配置。普通 `HTTP_PROXY` 不会自动代理 SSO 的 TCP 8080，也不会完整改变登录出口。
- 二维码 PNG 通过本机管理 IPC 写到 `data/login-qrcodes/`，Unix 权限 0600，目录 0700；QrToken 不进入管理响应。PNG 不打印到终端，终态清理仍需改进。
- 登录成功后，完整票据包写入凭据存储的 `qqbot.classic.tickets.v1`。普通网络断线保留票据；认证类错误可投影会话过期并删票；当前没有定时刷新。
- 重连采用 1 秒至 60 秒指数退避和抖动，默认无限次。强制下线/认证失效要求重新登录。
- 当前只实时处理群消息和私聊同步推送；历史拉取由调用触发，没有后台同步游标。重连期间是否漏消息必须真机验证。
- 注销现在先停止账号，再删除 `qqbot.classic.tickets.v1`；删除账号同时清理旧 `login-session` 键和经典票据键。存储删除失败不会被报告为成功。

## Linux 凭据

默认 `platform` 在 Linux 上解析为 Secret Service，依赖 `secret-tool` 和可用的桌面/用户 D-Bus 会话。Altare 应显式使用 `linux-keyfile` 且 `allowHeadlessKeyFile=true`，见 `config.altare.example.json`。

`linux-keyfile` 使用 AES-256-GCM，nonce/tag 与账号和凭据名绑定，密钥为 `data/security/credential.key`。目录 0700、文件 0600。**密钥和密文同存，不能防御同一用户/root/恶意进程或完整备份读取，不是 TPM，也不等同 OS keyring。**

## “同网络”到底意味着什么

### 官方明确

1. [QQ 登录保护](https://im.qq.com/lock/pc/)说明未验证设备可能需要密保手机短信或手机 QQ 授权；没有写“必须同 IP/局域网”。页面较旧，仅作为登录保护机制证据。
2. [QQ 现行登录页](https://xui.ptlogin2.qq.com/cgi-bin/xlogin?appid=1600000084&s_url=appimg2.qq.com%2Fcard%2Findex_v3.html)出现“异地登录或 IP 存在风险”“已开启设备锁…使用 QQ 手机版扫码”文案。支持异地/IP 风险会触发验证，但不公开阈值。
3. [腾讯邮箱帮助：账号安全保护](https://help.mail.qq.com/detail/0/1025)说明新设备和风险网络可触发验证。这是通用账号安全证据，不是经典 QQ 扫码专属规则。

### 其他项目经验

- [Lagrange.Core #806](https://github.com/LagrangeDev/Lagrange.Core/issues/806)：维护者将“扫码登陆提示需要在同一个网络”关联到账号风控等级，建议首次可信设备登录后保存状态。
- [NapCatQQ #931](https://github.com/NapNeko/NapCatQQ/issues/931)：出现“建议两个设备连接同一网络”提示；报告者称本地登录后迁移缓存仍要扫码，WireGuard 统一出口后也失败。评论区存在统一出口后成功的个体经验，构成反例。
- [NapCat 安全文档](https://napcat.napneko.icu/other/security.html)：说明复杂网络可配置 SOCKS5 出口，并提醒 Bot 与常用账号同 IP/设备的风险。其环境变量不适用于 QQBot。
- [go-cqhttp 滑块 FAQ](https://docs.go-cqhttp.org/faq/slider.html)：说明陌生设备/IP 可能要求验证；项目已停止维护，只作历史证据。
- [LLOneBot #534](https://github.com/LLOneBot/LuckyLilliaBot/issues/534)：列出常用设备/网络等风险因素，属于项目经验而非官方规则。

### 不能断言

“不同公网 IP 必然拒绝”“同 IP 必然成功”“同 WiFi 一定可以”“换 IP 可解决”都没有官方保证，也有公开反例。同一 NAT 后的私有 IP 通常共享公网出口；蜂窝网络和云服务器通常不共享。VPN 的 ASN 信誉、分流和 DNS 泄漏也会影响结果。

转发二维码图片只改变展示，不改变 `wtlogin.trans_emp`/SSO 的真实网络来源。

## 可兼容方案

1. **本地协议端 + 私有隧道（推荐）**：在常用出口的常驻设备运行 Host，手机直接扫本机二维码；远程应用通过反向 OneBot、SSH 隧道或 WireGuard 接入。代价是需要本地常驻设备。
2. **远程 Host + 全流量统一出口**：SSO TCP、HTTPS 和媒体流量均经受信任 VPN/私有网络，避免分流和泄漏。当前需要系统级网络实现；未来可为 `SsoTransport` 增加显式连接工厂并统一配置 `HttpClient` 代理。
3. **不采用**：轮换 IP、伪造设备/验证结果、关闭账号保护，或把 NapCat/LLOneBot/Lagrange 的 keystore/session 导入 QQBot。协议、签名和票据格式不同；OneBot 11 也没有扫码/凭据迁移 API。

## 未验证项

真实扫码成功率、票据换机恢复、服务端刷新、断线期间消息完整性、媒体/Highway、群管理、长期在线与风控表现均未验证。自动化测试使用合成数据，不构成真实 QQ 功能证明。
