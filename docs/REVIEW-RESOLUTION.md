# 独立审查处置记录

Updated: 2026-12-26. Scope: `INDEPENDENT-REVIEW.md` 的 P1/P2 与本轮补充安全回归测试。

本文件记录源码处置，不代表编译、测试或真实 QQ 验证通过。未执行本机 dotnet/CMake，所有声明测试仍须由 CI 运行。

## P1 处置

| 编号 | 处置 | 状态 |
| --- | --- | --- |
| P1-1 | HTTP 与 WS 增加同源 Origin、Fetch Metadata 和 Host/监听地址校验；拒绝 `Origin:null`、跨站 Origin、`Sec-Fetch-Site:cross-site` 和回环 DNS rebinding Host；非回环仍强制 token。无 token 的 loopback 仅适信任本机客户端 | 源码已修，回归测试待 CI |
| P1-2 | 保留账号隔离 SQLite Int64 内部键与 OneBot DTO 的正 Int64 扩展；这是明确的向后兼容扩展，不承诺规范 Int32 客户端能表示超过 `int.MaxValue` 的 ID | 有意设计，文档已说明 |
| P1-3 | Unified 连接全部目标失败时抛 `AggregateException`，状态为 failed；部分失败为 degraded；管理启动返回每目标状态/错误。Host 的全部启用连接失败会停止已启动账号并让 CLI 以非零退出，不再输出 ready | 源码已修，回归测试待 CI |
| P1-4 | 删除账号前停止并移除账号连接、事件 publisher 与存储，失败不报告 removed=true | 源码已修，回归测试待 CI |
| P1-5 | 管理通知改为每会话有界队列、单 writer、发送超时、慢客户端断开；停机跟踪并等待写任务 | 源码已修，回归测试待 CI |
| P1-6 | HTTP POST 队列溢出采用 drop-oldest 而非无界队列；丢弃计数按指数间隔报告，连接进入 degraded；CLI sink 输出脱敏日志 | 明确至多一次/有损策略，指标待 CI 验证 |
| P1-7 | `auto_escape=true` 的字符串快速回复构造单一文本段，不再解析 CQ；数组仍按消息段处理 | 源码已修，回归测试待 CI |
| P1-8 | `get_status.good` 与 `online` 一致，离线/未初始化/过期不再报告 good=true | 源码已修，回归测试待 CI |

## P2 处置

| 编号 | 处置 | 状态 |
| --- | --- | --- |
| P2-1 | HTTP POST 支持 `application/x-www-form-urlencoded`，限制 1 MiB、拒绝重复参数；JSON/query 保留 | 源码已修 |
| P2-2 | Int64/Int32/Boolean 规则接受规范化字符串标量；拒绝非规范数字、空白、溢出与非规范布尔 | 源码已修 |
| P2-3 | `at,qq=all` 允许进入协议层；底层是否支持由真实协议决定 | 源码已修，在线行为未验证 |
| P2-4 | 当前协议适配器不支持闪照，`image.data.type=flash` 明确返回 unsupported，不再静默当普通图片 | 明确限制 |
| P2-5 | `GetForwardedMessages` 当前由真实协议明确返回 unsupported，不伪造 node 内容 | 明确限制 |
| P2-6 | 同意好友申请后设置备注；备注失败返回失败，不伪造完整成功 | 源码已修 |
| P2-7 | WS 成功发送也更新活动时间，纯事件连接不再因 5 分钟无入站流量被关闭 | 源码已修 |
| P2-8 | WS 客户端名额在握手前 CAS 预留，握手失败/取消回滚；订阅在 finally 释放 | 源码已修 |
| P2-9 | 环境变量在最终规范化配置上应用，`LISTEN` 不再被旧 Forward 值覆盖 | 源码已修 |
| P2-10 | `SafeResourceLoader` 实现 `IAsyncDisposable`，CLI 组合停止时释放；远程资源禁用系统代理 | 源码已修 |
| P2-11 | Core 不承载完整群成员资料，不伪造缺失字段；支持矩阵记录限制 | 明确限制 |
| P2-12 | 畸形 WS 帧在返回失败前安全提取并保留 echo | 源码已修 |

## 补充安全修复

- 修复 `ManagementTokenProvider` 未定义 `_path` 的静态编译错误。
- 显式拒绝端口 0，避免 `Uri.IsDefaultPort` 绕过范围校验。
- 本地资源逐级 canonical 校验，并在 Linux 打开后核对 `/proc/self/fd` 真实路径，防止目录符号链接与检查/打开替换。
- 读取既有加密凭据前重新校验普通文件与 Unix `0600` 权限；拒绝符号链接。
- 结构化日志使用配置容量；脱敏先覆盖完整 Bearer 值，再处理敏感键，避免 `Authorization=Bearer ...` 残留令牌。
- OneBot projector 对瞬时存储/IO/HTTP/超时错误最多重试两次；确定性错误不重试，满三次计入 `RetryDrops`，重入溢出计入 `RetryEnqueueDrops`。

## 仍需外部验证

最终只读复核（2026-12-26）确认：上述 P1 修复在当前源码成立；检查范围内未发现仍成立的确定编译错误或 P0/P1。该结论仍是静态结论，不能替代 CI 编译与测试。

1. GitHub Actions 编译、格式、全量测试、Native CTest、六 RID 构建、Docker smoke 与产物校验。
2. 授权测试账号的真实登录、票据恢复、消息发送/接收、撤回、群管理、媒体与踢线状态。
3. NoneBot、OneBot 客户端、Avalonia GUI 和系统凭据服务在目标机器上的实际互操作。
4. 产物签名、provenance、macOS Gatekeeper/公证与 Windows SmartScreen 处理；当前均为未签名。
