# QQBot 独立安全与可靠性审查

- Timeline：`tree-c885efd4b00cfcdf`；任务：`testing`、`release`
- 审查方式：仅静态阅读本仓库实际代码；未修改业务源码，未编译、测试、登录或发起公网请求。
- 快照说明：审查期间其他 agent 正在持续写入。以下为本轮最后复核快照仍成立的问题；早期发现但已修复的项列在文末，不能据旧快照重复报错。
- 结论：最终静态快照未确认编译错误；但有 **8 项 P1**，建议在发布前修复或明确接受风险。P0 为 0 项不代表已构建通过。

## P0

无。未执行构建，因此不能把“未发现静态编译错误”表述为“编译通过”。

## P1（发布前处理）

### P1-1 默认 loopback、无 token 的正向 WebSocket 可被恶意网页跨站连接

- 证据：`src/QQBot.Transport/TransportConfiguration.cs:8-12` 默认 `http://127.0.0.1:5700` 且 token 为空；`AccessTokenAuthentication.cs:11-16` 无 token 时直接授权；`OneBotHttpServer.cs:48-62,74-97` 接受 WebSocket，仅检查 token，没有 Origin/Host/Sec-Fetch-Site 校验（整个 Transport 目录也未找到相关检查）。独立 `OneBotWebSocketServer.cs:52-65` 同样如此。
- 复现：用户以默认配置启动 Host；访问恶意网页；网页 JavaScript 直接 `new WebSocket("ws://127.0.0.1:5700/event")`。浏览器 WebSocket 不受 CORS 读取限制，可读取事件；连接 `/` 还可调用发送 API。无 token 时无需知道任何秘密。
- 影响：本机 QQ 消息外泄、冒号发送消息或执行其它已支持 API。GET 型 HTTP action 也可被跨站简单请求触发。
- 修复：对浏览器请求校验 Origin 白名单（默认拒绝非空/跨站 Origin），或至少强制本地 token；管理配置中明确 loopback 无 token 的风险。仅增加 CORS 不足以保护 WebSocket。

### P1-2 OneBot `message_id` 的 Int32 边界被移除

- 证据：`src/QQBot.OneBot/Operations/IOneBotOperations.cs:17` 使用 `long`；`Events/OneBotEvents.cs:47,66` 使用 `long`；`src/QQBot.Host/OneBot/OneBotMessageConverter.cs:79-83` 只检查 `>0`；`QQBotOneBotApiHandler.cs:76-83,103-116` 也只检查正数。
- 规范：`.upstream/onebot-11/event/message.md:17,53`、`.upstream/onebot-11/api/public.md` 的 message_id 参数均为 int32。
- 复现：SQLite 自增 ID 超过 2,147,483,647 后，send/get/event 输出超范围数字；或客户端提交该范围外的 ID，被校验器接受。
- 修复：内部 SQLite 可保留 Int64，但 OneBot DTO、参数校验、事件与 API 输出恢复 `int`，并在转换处显式拒绝 `> int.MaxValue`。

### P1-3 连接启动失败被吞掉，管理 API 仍返回 `accepted=true`

- 证据：`src/QQBot.Host/Connections/UnifiedOneBotConnection.cs:111-114,149-152,169-172` 对 forward/reverse/post 启动失败仅记录状态后继续；`FinishStart()` 正常返回。`src/QQBot.Host/Management/HostCommandHandler.cs:46-48` 对 `connections.start` 无条件返回 `accepted=true`。Host 启动路径同样不会因全部目标失败而失败。
- 复现：配置端口被占用、token 文件不可读或目标 URL 非法，使全部目标启动失败；调用管理 `connections.start` 仍得到 `ok:true`。
- 影响：监控、CLI、桌面端误判服务已启动；部署假成功。
- 修复：全部启用目标失败时抛出异常；部分失败时管理响应返回每目标状态和错误，而不是只有 accepted。若保留 degraded 语义，应在响应中明确给出 state 与 failures。

### P1-4 删除账号不会停止或移除该账号的 OneBot 连接

- 证据：`src/QQBot.Host/HostRuntime.cs:203-206` 的 `RemoveSupervisorAsync` 只移除 supervisor；`HostCommandHandler.cs:85-93` 随后从配置删除 account/connections，但没有停止或移除 `_connections` 中对应连接。`HostRuntime.cs:155-160` 注册的连接是独立生命周期对象。
- 复现：账号 A 的 HTTP/WS/反向目标正在运行；调用 `accounts.remove(A)`；端口仍监听、目标仍连接，快照中连接消失但实际未停止。
- 影响：已删除账号继续暴露 API、占用端口/凭据上下文，造成权限和生命周期混乱。
- 修复：删除账号前停止并移除其所有连接、事件发布器和 hub；失败时不要报告 removed=true。

### P1-5 管理通知对慢客户端创建无界后台发送任务

- 证据：`src/QQBot.Host/Management/LocalManagementServer.cs:217-224` 对每个已认证会话执行 `_ = session.SendAsync(..., CancellationToken.None)`；`232-236` 无发送超时。日志/事件/metrics 高频调用此路径，任务和异常均不被跟踪。
- 复现：已认证客户端停止读取但仍保持连接；持续产生日志或事件通知，发送缓冲堵塞，积累 Task、字节数组和 socket 状态。
- 影响：内存增长、事件生产受影响、停机时可能遗留后台写入。
- 修复：每客户家有界通知队列；溢出断开慢客户端；发送带超时并观察 Task 异常；停机时取消并等待通知任务。

### P1-6 HTTP POST 慢消费者会静默丢失事件，且连接仍显示 running

- 证据：`src/QQBot.Transport/TransportContracts.cs:59-69` 对 `disconnectOnOverflow=false` 的订阅丢弃最旧事件；`UnifiedOneBotConnection.cs:164-166` 对 HTTP POST 使用此模式。`UnifiedOneBotConnection.cs:340-343` 的 `RecordDrop` 只转发通知，不加入 `_failures`，因此 `:356-359` 仍可显示 running。CLI 还传入 `NullTransportStateSink`（`CliComposition.cs:63-64`），丢弃完全不可见。
- 复现：HTTP POST 目标处理慢于事件生产；256 条订阅队列满后，新事件到达即丢旧事件。
- 影响：消息/请求事件永久缺失，健康状态却正常；后续重连无法补回。
- 修复：使用持久 outbox 或至少把 drop 计入 degraded/失败状态并暴露可查询指标；明确至少一次/至多一次语义。不要用无界队列掩盖问题。

### P1-7 快速回复忽略 `auto_escape=true`，会把纯文本当作 CQ 码解析

- 证据：`src/QQBot.Host/OneBot/QQBotOneBotQuickOperationHandler.cs:94-119` 对字符串无条件 `CqCodec.Parse`，并固定 `AutoEscape=false`。
- 规范：`.upstream/onebot-11/event/message.md:39-40,90-91`。
- 复现：HTTP POST 快速操作返回 `{"reply":"[CQ:face,id=1]","auto_escape":true}`，结果发送表情而非原文。
- 修复：字符串且 auto_escape=true 时构造单一 Text 段；仅 false 解析 CQ；数组始终按消息段处理。

### P1-8 `get_status.good` 在离线/未初始化时误报 true

- 证据：`src/QQBot.Host/OneBot/QQBotOneBotApiHandler.cs:269-273` 使用 `good = State != Faulted`。
- 规范：`.upstream/onebot-11/api/public.md` 对 good 的要求包含 QQ 在线。
- 复现：账号处于 Created、Connecting、Offline、Stopped 或 SessionExpired，调用 get_status 返回 `online:false, good:true`。
- 修复：good 至少同时要求 Online；未知/降级状态按规范返回 false 或 null，不要伪造健康。

## P2（兼容性、边界与资源可靠性）

### P2-1 HTTP 不支持 urlencoded 表单

- 证据：`src/QQBot.Transport/OneBotHttpServer.cs:114-120` 对非 JSON 直接 406；`:135` 的表单分支不可达。规范 `.upstream/onebot-11/communication/http.md:7,30-31` 明确要求 urlencoded。
- 复现：`POST /send_private_msg`，`Content-Type: application/x-www-form-urlencoded`。
- 修复：接受 JSON、urlencoded 与 query；真正不支持的类型才返回 406。

### P2-2 JSON 字符串数字/布尔参数未按规范转换

- 证据：`src/QQBot.OneBot/Api/OneBotApiValidator.cs:206-221` 只接受 JSON Number/Boolean；`.upstream/onebot-11/communication/http.md:9` 要求字符串参数值解析为对应类型。
- 复现：`{"user_id":"123","message":"hi","auto_escape":"true"}` 被拒绝。
- 修复：按 rule.Kind 严格转换字符串（拒绝溢出、非规范布尔/数字文本）。

### P2-3 `at.qq=all` 被错误拒绝

- 证据：`src/QQBot.Host/OneBot/OneBotMessageConverter.cs:38-41` 用 `ChatId.Private(target)` 校验，只接受正十进制；`.upstream/onebot-11/message/segment.md:167` 允许 `all`。
- 复现：发送 `[CQ:at,qq=all]`。
- 修复：允许 all，并确认底层协议确实支持全体成员；否则返回明确 unsupported，而不是 invalid ID。

### P2-4 图片闪照字段错用

- 证据：`OneBotMessageConverter.cs:49-51,89` 读取/输出 `sub_type=1/0`；`.upstream/onebot-11/message/segment.md:86-91` 使用 `type=flash`。
- 复现：发送 `image` 段 `data.type=flash` 被当普通图片；事件也无法还原本标准 flash 标记。
- 修复：映射并输出 `type=flash`。

### P2-5 `get_forward_msg` 返回结构不是 node 段（当前真实协议能力不可达，潜伏）

- 证据：`src/QQBot.Host/OneBot/QQBotOneBotApiHandler.cs:103-116` 直接把 get_msg 形式对象放入 message 数组；`.upstream/onebot-11/api/public.md:133-135` 要求数组元素全部为 node 消息段；`OneBotMessageConverter.cs:68-69,97` 又拒绝 node。
- 复现：替换/启用可返回非空列表的 IQQProtocol.GetForwardedMessagesAsync。
- 修复：投影 `{type:"node",data:{user_id,nickname,content:消息段数组}}`，或明确返回 1400/unsupported。

### P2-6 同意好友请求后没有设置 remark，却返回成功

- 证据：`src/QQBot.Host/OneBot/QQBotOneBotApiHandler.cs:172-176` 只调用 RespondFriendRequestAsync，未使用 p.Remark；规范 `.upstream/onebot-11/api/public.md` 要求同意后设置备注。
- 复现：`set_friend_add_request approve=true, remark="x"`。
- 修复：批准成功后调用 SetFriendRemarkAsync；失败时返回失败或明确部分成功。

### P2-7 `/event` 正向 WS 因空闲计时器在 5 分钟后被主动关闭

- 证据：`OneBotHttpServer.cs:90-93` 将 `/event` 设为 allowApi=false；`ForwardWebSocketSession.cs:146-153` 仅依据入站活动关闭；发送事件未更新 `_lastActivityTicks`。
- 复现：`/event` 客户端只接收、不发送数据；即使事件持续推送，达到 IdleTimeout 仍被关闭。
- 修复：事件发送也计为活动，或对纯事件连接禁用入站空闲关闭；规范要求 `/event` 保持连接（`.upstream/onebot-11/communication/ws.md:49-55`）。

### P2-8 HTTP+WS 复用监听器的 WebSocket 客户端计数存在并发竞态

- 证据：`src/QQBot.Transport/OneBotHttpServer.cs:78-86` 先读计数、await AcceptWebSocketAsync 后才自增；并发握手可同时通过检查。独立 WS Server 的 `OneBotWebSocketServer.cs:90-103` 使用锁，无此问题。
- 复现：MaxClients=1 时同时发起两个 WS 握手。
- 修复：握手前原子预留名额，失败/取消时回滚；或复用锁实现。

### P2-9 环境变量 LISTEN 覆盖被二次 Validate 静默撤销

- 证据：`src/QQBot.Host/Configuration/ConfigurationLoader.cs:193-194` 修改 `OneBot.Listen`；`:113-116` 又从 `Forward.Listen` 反向覆盖。Load 在 ApplyEnvironment 后再次 Validate（:27-30）。
- 复现：设置 `QQBOT_CONNECTION_<ID>_LISTEN`，最终仍使用配置文件的旧地址。
- 修复：环境变量同时更新 Forward.Listen，或在规范化后应用并只校验最终值。

### P2-10 `SafeResourceLoader` 的 HttpClient/连接池未释放

- 证据：`src/QQBot.Host/Resources/SafeResourceLoader.cs:19-46` 创建并长期持有 HttpClient，但类型没有 IDisposable/IAsyncDisposable；`CliComposition.cs:38` 永久持有该实例。
- 复现：进程内重复创建/销毁 composition 或资源服务，socket/连接池只能等 GC/finalization。
- 修复：实现 IAsyncDisposable，由 composition/runtime 统一释放。

### P2-11 群成员响应缺少规范字段

- 证据：`src/QQBot.Host/OneBot/QQBotOneBotApiHandler.cs` 的 MemberResult 仅返回 group_id/user_id/nickname/card/role/title；`.upstream/onebot-11/api/public.md:407-422` 还列 sex、age、area、join_time、last_sent_time、level 等。Core DTO 也未承载这些数据。
- 复现：调用 get_group_member_info/list。
- 修复：扩展 DTO/协议能力；确实无法提供的字段不要伪造，文档明确限制或返回 unsupported。

### P2-12 畸形正向 WS 请求丢失 echo

- 证据：`src/QQBot.Transport/ForwardWebSocketSession.cs:82-87` 在提取 echo（:90）前直接返回 Invalid；`.upstream/onebot-11/communication/ws.md:25-35` 要求原样返回 echo。
- 复现：发送非 object 或缺 action 但含 echo 的帧。
- 修复：先安全提取 echo，再构造失败响应。

## 消息 ID 专项结论

- **正常路径未发现碰撞或跨账号串号**：`src/QQBot.Core/Storage/MessageIdStore.cs:74-119` 使用六列协议键 UNIQUE、AUTOINCREMENT、Immediate 事务与冲突后查询；`TryResolveAsync:139-191` 支持 account_id 过滤，Host 调用处也传入当前账号。
- **清理后稳定性边界**：`CleanupAsync:195-257` 删除映射后，相同协议键再次上报会 GetOrCreate 新 ID，旧 ID 永久失效。当前生产代码未调用 CleanupAsync，因此不是当前活跃缺陷；若启用保留策略，需要 tombstone 或文档明确“仅在保留期内稳定”。
- **待验证风险**：`SqliteDatabase.cs:176-184` 对既有 user_version=1 只验证列存在，不验证 UNIQUE 约束/索引。若数据库被手工改成缺少唯一约束且保留 user_version=1，冲突分配语义可能失效；需要迁移结构断言和测试，不能把它当作正常路径已复现问题。

## SSRF / DNS / 本地文件

- **未确认直接 SSRF**：`SafeResourceLoader.cs:27-46,96-124,143-177` 禁止自动重定向与 Cookie，逐跳检查 HTTPS/default port，并在 ConnectCallback 内重新解析、拒绝私网/链路本地/元数据地址后连接校验结果；TLS 证书校验未禁用。未发现可静态确认的普通 DNS rebinding 绕过。
- **待验证：系统代理路径**：`SocketsHttpHandler` 未显式 `UseProxy=false`。若运行环境配置 HTTP 代理，最终连接可能由代理解析，ConnectCallback 的公网地址约束是否覆盖代理连接需在目标部署环境验证；建议禁用代理或把代理主机作为独立信任边界。
- **待验证：本地符号链接 TOCTOU**：`SafeResourceLoader.cs:80-88` 先解析/检查 allowedRoots，再按原 path 打开文件；检查与打开之间若可写目录中的攻击者替换为符号链接，可越界读取。需要本地写权限，不是纯远程 SSRF。建议 Linux 使用 `openat2(RESOLVE_BENEATH|RESOLVE_NO_SYMLINKS)` 或打开后校验 fd 的真实路径/归属，并限制可写目录。

## CI / secrets / 发布

- 当前 `.github/workflows/ci.yml` 执行真实 restore、静态检查、format、build、全解决方案测试、native ABI 测试、publish 与 smoke；未发现 `continue-on-error` 或 `|| true` 掩盖测试失败。
- `.github/workflows/release.yml` 明确只输出“未签名、不发布”的通知；未发现自动发布或明文 secrets。工作流权限最小化为 contents:read（CodeQL 额外 security-events:write）。
- 审查早期发现 `.dockerignore` 排除 `artifacts/` 导致 `Dockerfile:7` COPY 失败；当前 `.dockerignore:5-9` 已改为排除子目录，`ci.yml:117` 的 `artifacts/stage/...` 已进入上下文，**该问题在当前快照不再成立**。
- 残余发布风险：artifact 在失败时也会上传（`ci.yml:119-130`），且产物未签名/无 provenance；消费方必须核对对应成功 run，不能仅因存在 artifact 就视为通过。建议后续增加签名和 attestation，并保留“不自动发布”约束。

## 已复核修复、不再列入当前问题

1. `UnifiedOneBotConnection` 成功启动路径已恢复 `RecordStarted()`（当前约 :96、:215），`_active` 不再恒为 0。
2. `OneBotEventProjector.cs:127-153` 已捕获包括 MessageBotEvent 在内的逐事件投影异常，pump 不会因单条消息 DB/转换异常永久退出；失败事件仍会被记忆，存在不重试的有意取舍。
3. 反向 Events 模式已有独立 `ReverseEventStream`，`ReverseWebSocketEndpoint.cs:35` 的直接 return 不再导致该模式完全不连接。
4. 早期 UnifiedOneBotConnection 引用不存在属性/类型、缺失 Integration.Tests 项目等问题已在并发修改中消失。
5. 早期 Docker 上下文问题已修复，见上。
6. HTTP POST `MaxAttempts=0` 的映射已在 `UnifiedOneBotConnection.cs:291-308` 改为零次重试，并对 >10 显式拒绝；不再列为问题。

## 建议的最小发布门槛

1. 修复 P1-1～P1-4、P1-6、P1-8。
2. 为 P1-5 增加慢管理客户端测试，为事件丢弃/连接启动失败补充集成测试。
3. 在 CI 成功 run 上重新构建并测试；本审查没有替代构建证据。
4. 对 P2 规范兼容项给出修复或明确的版本限制说明。
