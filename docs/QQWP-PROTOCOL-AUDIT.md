# QQWP 经典协议源码审查与 OneBot 11 移植评估

- Timeline：`tree-c885efd4b00cfcdf`；任务：`protocol`、`audit`。
- 审查基线：QQWP `efb4b78fb1b1b3ff2b0f50d4a82a56d3e46b33fa`，文档标注版本 `0.1.0.14 / beta.13`。
- 审查方式：完整阅读指定文档、`IQQService`、`Services/Protocol` 下全部 `RealQQService` 分部类、登录/传输/原生加密/线格式/时间线/消息解析/Highway/群目录/会话同步及全部 Models；旁证阅读接口盘点、离线测试、背景任务、原生导出与 OneBot 11 规范。**未修改上游，未编译、未运行测试、未连接 QQ 或发送网络请求。**
- 配套文件：[QQWP-CODE-INVENTORY.md](QQWP-CODE-INVENTORY.md)；目标边界以 [ARCHITECTURE-CONTRACT.md](ARCHITECTURE-CONTRACT.md) 为准。
- 证据等级：**文档事实**＝上游文档明确记录；**源码事实**＝本次直接读到；**待真机验证**＝文档没有成功案例/日志/抓包证明。本文不把“已接入”“已编译”当成“服务端当前可用”。

## 1. 结论与关键阻断项

QQWP 最有价值的不是 UWP 外壳，而是可追溯的经典协议封包、TEA/JCE/Protobuf 编解码、登录 TLV 解析、时间线去重和媒体元素归一化。它已经超出 UI 原型的程度，但仍是**单一账号、单一进程、强 UWP 耦合、面向手表 QQ 9.0.1 协议画像**的客户端，不能直接成为多账号常驻 OneBot 服务。

### P0：在宣称“真实可用”之前必须解除

1. **经典协议当前可用性没有证据。** 上游 [api-inventory.md:7](../.upstream/QQWP/docs/api-inventory.md#L7) 明说静态检查不能证明服务器接受请求、按钮可达或字段解析正确；[api-inventory.md:21](../.upstream/QQWP/docs/api-inventory.md#L21) 又明确新命令未在真实会话验证。现有文档没有登录→收发→重连→撤回的真机成功记录。**阻断“生产可用”声明，不阻断离线移植和测试。**
2. **原生签名可移植性成立，但目标平台运行与多账号并发未证明。** [HANDOFF.md:104](../.upstream/QQWP/docs/HANDOFF.md#L104) 更正了“签名器不可移植”，说明纯 C 算法可移植；[CHANGELOG.md:48–49](../.upstream/QQWP/docs/CHANGELOG.md#L48-L49) 记录 491 组向量和 UWP x64/ARM 集成。可是 [qqwp_exports.c:41–65、86–95](../.upstream/QQWP/src/QQWP.Native/qqwp_exports.c#L41-L95) 的 RNG 状态是**进程全局变量**，不是每会话状态。多账号并发 ECDH 会互相覆盖 RNG，违反目标“无进程全局状态”的约束。必须串行化该调用或重做 ABI 为显式上下文；目标 Linux/Windows 原生库还需 CI 构建、向量和真实登录验证。
3. **签名/逆向代码的发布授权需法务确认。** [HANDOFF.md:13–15](../.upstream/QQWP/docs/HANDOFF.md#L13-L15) 记录“签名部分上游授权未确认”；根 [README.md:48–51](../.upstream/QQWP/README.md#L48-L51) 声明 GPL-3.0、micro-ecc BSD、libwebp BSD。可以按现有 GPL 派生项目继续开发，但公开发布前必须核实签名算法来源和全部许可，不应把“仓库写了 GPL”当成对第三方权利的完整证明。
4. **跨平台 UI/系统 API 必须全部替换。** UWP `StreamSocket`/`DataWriter`、`Windows.Web.Http`、`Windows.Data.Json`、`ApplicationData`、DPAPI、`CoreDispatcher`、`StorageFile`、`BitmapDecoder` 遍布核心路径。直接复制源码无法满足 `net10.0` 和 `QQBot.Protocol` 无 UI 的边界。
5. **OneBot 身份与事件模型不能沿用上游。** 上游 ID 是 `g-<group>-<seq>`、`u-<uid>`、`s-<seq>-<time>` 字符串，且历史补收、实时推送、发送回显共用事件入口。OneBot 要求持久化正整数 `message_id`、稳定事件键，并区分历史与实时。必须先设计持久化 ID/outbox/event-key，再写投影层。

### P1：影响正确性，必须在首个端到端版本前处理

- 发送超时/ACK 竞态、重发和重启恢复没有持久化 outbox；图片重试会重新上传全部图片；文件发送没有 `_inFlightSends` 登记，可能重复展示。
- 每 5 秒执行 `PbGetMsg`，没有指数退避、抖动、服务端限流头或统一 supervisor；断线重连最多固定三次。
- 历史与实时去重依赖时间、sequence、random 和字符串 ID；群序号被压成 `uint`，去重索引没有会话内分区，缓存可无限增长。
- 远端撤回、群成员/管理员变动、入退群、群文件上传等通知没有完整解码，不能产生相应 OneBot notice。
- 接收消息被压成 Text/Image/File/System 四种 UI 气泡；语音、视频、合并转发、匿名、JSON/XML 卡片等结构化信息会丢失。
- 图片 URL 只校验 `http(s)`，未限制域名/重定向/私网地址；OneBot 调用方一旦能提交任意 URL，就会形成 SSRF 与本地文件读取风险。下载也没有统一大小上限。
- 缓存 `cache_<uin>.bin` 是明文，消息正文默认全量写入；不符合目标“敏感正文 opt-in、有界”的要求。

## 2. 上游证据账本

| 编号 | 上游明确记载 | 可以证明 | 不能证明 |
|---|---|---|---|
| E1 | [protocol.md:3–14](../.upstream/QQWP/docs/protocol.md#L3-L14) | 好友置顶 SNS.13578=4 字节、免打扰 13579=8 字节、群提醒 mask 1/2/3；字段来自客户端实现及 Lumia 950 切换结果；缺字段与显式空值分开 | 当前所有账号/版本仍返回同字段；首次全量群置顶可用 |
| E2 | [protocol.md:18–21](../.upstream/QQWP/docs/protocol.md#L18-L21) | 在线推送+`PbGetMsg` 补收；Windows TimeTrigger 每 15 分钟；冷启动不扫码；后台检查最近 40 个群、最活跃 5 个各补 15 条 | 后台任务准时执行、所有群历史完整、不会漏消息 |
| E3 | [protocol.md:25、27–34](../.upstream/QQWP/docs/protocol.md#L25-L34) | 图片逐元素候选/索引/状态；64 MiB/400 文件清理；WebP 首帧；云端收藏只读；文档给出真机复测步骤 | 这些测试已执行且通过；多图/收藏/后台用例有验收记录 |
| E4 | [api-inventory.md:7–17](../.upstream/QQWP/docs/api-inventory.md#L7-L17) | 55 个异步方法静态调用匹配；多图、已读、好友申请、群文件分页曾有缺陷并修复；仍缺全量群置顶/双向同步 | 服务器接受每个请求、字段语义正确、UI 可达 |
| E5 | [api-inventory.md:19–39](../.upstream/QQWP/docs/api-inventory.md#L19-L39) | 跨端增量、推送确认、完整撤回、群申请、音视频、长消息、群管理扩展等列为未覆盖 | 这些参考命令在经典登录态可用 |
| E6 | [api-inventory.md:48–54](../.upstream/QQWP/docs/api-inventory.md#L48-L54) | 列出多图、缓存恢复、跨午夜/同秒/重试、目录分页、账号隔离的真机验收重点 | 已按清单验收 |
| E7 | [CHANGELOG.md:48–53](../.upstream/QQWP/docs/CHANGELOG.md#L48-L53) | 首版表声称原生 491 向量、扫码/票据/收发/媒体/管理/空间“已接入” | 当前真实服务端成功；表中第 54 行仍把好友功能写为待接入，说明历史表并非实时能力表 |
| E8 | [HANDOFF.md:138–148](../.upstream/QQWP/docs/HANDOFF.md#L138-L148)、[HANDOFF.md:156–175](../.upstream/QQWP/docs/HANDOFF.md#L156-L175) | 原生自测 `failed=0`；UWP 本地编译/部署；后续修复断线、去重、票据、历史、发图、空间 | 小号真网验收；最后一段明确“待小号实测无误后”才发布 beta.3 |
| E9 | [CHANGELOG.md:16](../.upstream/QQWP/docs/CHANGELOG.md#L16)、[CHANGELOG.md:41](../.upstream/QQWP/docs/CHANGELOG.md#L41) | 经典登录态兼容及状态映射“仍需真实账号核对”；部分接口“尚未使用真实账号联调” | 任何未附成功日志的功能已验证 |
| E10 | [research-group-qzone.md:6–7](../.upstream/QQWP/docs/research-group-qzone.md#L6-L7) | 协议研究报告本身声明只做文档研究、未登录账号、未发请求 | 该报告不是运行证据；其“未验证”项不能因代码已实现而升级为已验证 |
| E11 | [tools/ProtocolTests.cs](../.upstream/QQWP/tools/ProtocolTests.cs)、[test-protocol.ps1:6–10](../.upstream/QQWP/tools/test-protocol.ps1#L6-L10) | 存在离线测试，覆盖时间线、窗口、表情、偏好、图片、群文件、JCE 通知前缀等；可用 Roslyn 独立编译部分文件 | 本次没有运行；没有服务端集成测试；离线期望值可能只是复刻实现假设 |
| E12 | [UPSTREAM.md:5–10](../UPSTREAM.md#L5-L10) | 目标项目固定审查 commit，原生 C 原样 vendored，上游协议声明仅属历史证据 | QQBot 已验证 |

**真实验证结论：当前材料只足以证明“有离线测试/历史真机字段观察/历史本机部署”，不足以证明任一完整链路今天可用。** 文档中的“真机复测”是操作清单，不是通过报告。

## 3. 按文件审查

以下“现有能力”均指源码中存在的实现路径，不代表服务端当前接受请求。完整行数、依赖和处理方式见配套 inventory。

### 3.1 文档、接口与模型

#### [docs/protocol.md](../.upstream/QQWP/docs/protocol.md)

- **现有能力/事实**：给出 0.1.0.14 会话设置字段、缺字段/空值语义、在线补收、后台限制、图片缓存策略和复测步骤。它是最接近“运行语义”的上游文档。
- **证据**：E1–E3。字段来源明确包含 Lumia 950 切换结果；没有成功截图、抓包或测试报告。
- **UWP/UI 耦合**：文档行为依赖 Windows TimeTrigger、通知、磁贴、图片库和前台生命周期；不是通用 Host 行为。
- **可直接复用**：字段长度、未知状态保留、显式空值关闭、云端收藏只读、后台不保证实时等约束，应转成协议层单元测试与能力声明。
- **必须重构**：15 分钟系统触发、前台 3 分钟诊断、最近 40 群/5 群补拉改为 Host 的可取消调度策略；诊断默认关闭且只输出字段形状，不上传原始包。
- **OneBot 缺失**：OneBot 没有“QQ 到本机会话设置同步”标准 API；应保留在管理面，不伪造标准 API。
- **风险**：把“上次收取时间”误报为全量同步完成；把 mask=2/3 都视为静音但丢失“群助手”文件夹语义。

#### [docs/CHANGELOG.md](../.upstream/QQWP/docs/CHANGELOG.md)

- **现有能力/事实**：记录从 UI 原型到登录、持久化、重连、多图、群管理、空间的历史进展，以及大量“待实测”。
- **证据**：E7–E9；历史版本说明不能覆盖当前源码，例如 0.1.0.9 与 beta.1 表对好友接入状态表述不同。
- **UWP/UI 耦合**：图标、磁贴、Toast、系统图片库、UWP AppContainer、DPAPI 均为 Windows 专属。
- **可直接复用**：缺陷史可作为回归用例来源：同秒消息、跨午夜、发送回显、票据刷新、旧缓存图片、目录分页。
- **必须重构**：按当前源码重新建立能力表，不照抄“✅ 已接入”。
- **OneBot 缺失**：没有标准 QQ 空间 API，也没有“应用数据目录缓存”标准接口。
- **风险**：历史“已部署启动”被误读为真实账号端到端成功。

#### [Services/IQQService.cs](../.upstream/QQWP/src/QQWP/Services/IQQService.cs)

- **现有能力**：55 个异步方法覆盖登录、会话、联系人/群、文字/图片/文件、撤回、表情、群管理、好友申请和空间；4 个事件为消息、会话、好友申请、会话失效。
- **UWP/UI 耦合**：事件注释承诺在 UI 线程触发；`SendFileAsync(StorageFile)` 直接暴露 UWP 类型；返回 Models 带 `INotifyPropertyChanged` 和展示字段。
- **可直接复用**：方法清单是能力盘点的良好基线；私聊/群聊区分、主动撤回、群文件分页上下文、好友申请处理等业务意图清晰。
- **必须重构**：拆成 `IQQProtocol`（无 UI、无 OneBot）、`IMediaStore`、`ISecureCredentialStore`、`IQQEventSink`；所有方法带 `CancellationToken`；文件输入改为流/平台无关媒体描述；事件改为有界 `Channel<BotEvent>`，不承诺 UI 线程。
- **OneBot 缺失**：没有结构化消息段输入/输出、稳定 OneBot ID、能力查询、历史/实时标记、notice 事件、原始协议元数据、outbox 状态。
- **风险**：大接口诱导把 OneBot action 名泄漏进协议层；`Task` 返回值无法表达“本地已排队但服务端未确认”。

#### [Models/Models.cs](../.upstream/QQWP/src/QQWP/Models/Models.cs)、[ChatMention.cs](../.upstream/QQWP/src/QQWP/Models/ChatMention.cs)、[ChatWindow.cs](../.upstream/QQWP/src/QQWP/Models/ChatWindow.cs)

- **现有能力**：账号、联系人、群、成员、文件、会话、消息、空间、搜索结果；多图通过 `ImageItems` 子消息共享 ID；@ 位置使用 UTF-16 偏移；聊天窗口按时间/ID 插入并处理跨日、撤回和发送回执。
- **UWP/UI 耦合**：`Observable : INotifyPropertyChanged`、`TimeFormat`、Segoe 字体 Glyph、展示文本、`AvatarUri`、`ms-appx` 图片均属于 UI；`ChatWindow` 持有 `ObservableCollection` 且为 `internal`。
- **可直接复用**：多图 owner 关系、图片 MD5/资源 ID/NT index/群文件 ID、群文件分页游标、@ 编辑跟踪算法、同日排序与去重窗口测试思路。
- **必须重构**：Core DTO 改为不可变记录，去掉通知/字体/展示属性；消息保留有序 `IMessageSegment[]`；图片每项独立 `MediaId`/候选 URL/下载状态；`ChatMention` 改明确的 Unicode 码点或 UTF-16 契约并验证边界；窗口逻辑只留在 Desktop 或独立 UI 组件。
- **OneBot 缺失**：`MessageKind` 只有 Text/Image/File/System，无法无损失表示 `face`、`at`、`reply`、`record`、`video`、`json`、`xml`、`node`；没有匿名标识、临时会话类型、发送者角色/等级/地区、持久化 OneBot ID。
- **风险**：当前 `SetImages` 让所有图片共享消息 ID，适合气泡，不适合 OneBot 的逐段稳定标识；引用只保留 `ReplyText`，丢失源消息 ID，跨重启后无法稳定生成 `[CQ:reply]`。

### 3.2 登录、原生加密和传输

#### [Protocol/NativeCrypto.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/NativeCrypto.cs)

- **现有能力**：P/Invoke MD5、TEA、ECDH、energy、signer、WebP；`SelfCheck` 覆盖 MD5/TEA/signer/WebP 冒烟；`SignerSession` 持久化 16 字节 GUID、Luhn IMEI，每 55 分钟刷新 material。
- **证据**：源码事实；E7/E8 只支持历史 UWP 构建与向量结果。本次未运行。
- **UWP/UI 耦合**：`CryptographicBuffer`、`ApplicationData.LocalFolder/LocalSettings`、`FileIO`、固定 `qqwp_native.dll` 名。
- **可直接复用**：ABI 参数校验、GUID 版本/变体、原子写+设置备份、55 分钟刷新、WebP 64 MiB 输出限制、自检向量。
- **必须重构**：随机数改 `RandomNumberGenerator`；路径/原子写/设置注入 `IFileSystem`；凭据和设备标识分开；库名按 RID 解析；所有 P/Invoke 加 `SafeHandle`/显式缓冲生命周期或至少严格容量校验；解决原生全局 RNG 并发；把 WebP 从协议 Core 移到媒体适配层。
- **OneBot 缺失**：无直接关系；但登录能力必须映射为登录态/失效事件，而不是 UI 状态枚举。
- **风险**：`SignerSession.BuildReserve` 输出固定 1024 字节，未先查询/保证任意 body 的签名容量；`SelfCheck` 只证明固定向量，不证明当前时间/真实 body 的签名被服务端接受。

#### [Protocol/WtLoginClient.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/WtLoginClient.cs)

- **现有能力**：`keyrotate.qq.com` ECDH；`wtlogin.trans_emp` 二维码/轮询；`wtlogin.login`；TLV 0x119 解密并提取 TGT/D2/D2Key/KSID/WtKey/SKey/A1/pskey/NoPic；`wtlogin.exchange_emp`；`StatSvc.register`；30 秒心跳由此启动。
- **证据**：E7–E10。pskey 是否被 Web 接受、刷新是否总返回新 0x512 等仍被上游标为未验证。
- **UWP/UI 耦合**：`Windows.Web.Http.Filters` 禁缓存、`Windows.Data.Json`、UWP HTTP 栈。
- **可直接复用**：TLV 布局、扫码状态、密钥回退顺序、设备画像常量、票据字段迁移、拒绝文本提取、A1 刷新前提检查。
- **必须重构**：HTTP/JSON 换 `HttpClient`+`System.Text.Json`；握手/QR/登录各自可取消且有时限；密钥和临时票据只驻内存并尽量清零；登录状态机与 UI 分离；票据版本化持久化；pskey 域名和设备画像配置化；二维码过期/取消/断线均产生明确结果。
- **OneBot 缺失**：OneBot 11 没有标准扫码登录 API；应由管理 IPC/Desktop 暴露，协议只发布状态。
- **风险**：`OpenOicq` 多处依赖包尾 `0x03`，`UnwrapQrTmpPwd` 在两次解密失败后直接把拼接字节当明文，兼容逻辑可能掩盖损坏票据；`ParseT512` 会先清空旧 pskeys，若响应缺字段会丢失可用旧票；刷新状态判断与旧会话复用需真机矩阵验证。

#### [Protocol/SsoTransport.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/SsoTransport.cs)

- **现有能力**：`msfwifi.3g.qq.com:8080` 长连接、4 字节大端帧、TEA/零密钥、D2 会话、sequence 关联、zlib、30 秒心跳、15 秒请求超时、1 MiB 帧上限。
- **UWP/UI 耦合**：`StreamSocket`、`HostName`、`DataWriter`、`AsStreamForRead`。
- **可直接复用**：`QqProfile` 常量、封包字段顺序、sequence/command 双重匹配、心跳参数、加密模式选择。
- **必须重构**：`Socket`/`NetworkStream`+有界读取；一个 supervisor 管理连接生命周期；`Channel<SsoReply>` 解耦接收和业务；发送/接收序列原子化；请求字典限制容量；连接代际防止旧 loop 关闭新连接；心跳禁止 `async void`；错误分类为可重试/认证失败/协议错误；解压设输出上限；未知命令不得静默丢弃。
- **OneBot 缺失**：没有 `OnlinePush.RespPush`/`PbPushTransMsg` 完整确认和分发，无法保证通知语义。
- **风险**：`DecodeFrame` 异常被空 catch 吞掉；`Sequence` 自增非原子，多个并发请求可撞号；`_pending[seq]` 覆盖旧等待者；没有持久化 sync cookie 之外的断点续传；单帧 1 MiB 仍可能被 zlib 放大。

#### [Protocol/BinaryWire.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/BinaryWire.cs)

- **现有能力**：大端读写、16 位 TLV、Protobuf varint/bytes/fixed32/fixed64、JCE 整数/字符串/simple list/map/list/struct、RequestDataV3 包装与 payload 提取。
- **UWP/UI 耦合**：无，是协议层最接近直接复用的文件。
- **可直接复用**：编码布局、TLV 查找、JCE 16 层深度限制、容器数量上限、字段 7/地图/嵌套地图提取。
- **必须重构**：`Span<byte>`/`ArrayBufferWriter` 或成熟 protobuf 库；所有整数读取先检查边界；限制 tag、varint、length、容器数和总分配；明确不支持 protobuf group；`ReadVarint` 第 10 字节需拒绝溢出；区分“字段不存在”和“字段类型错误”；补模糊测试。
- **OneBot 缺失**：协议字节与 OneBot 无关，应留在 `QQBot.Protocol`。
- **风险**：`ByteReader.U8/U16/U32/U64` 直接索引数组；`Long()` 把 `len-4` 强转 int；`PbReader` 将 `h>>3` 强转 uint；损坏包可触发未捕获异常。当前很多上层用 `catch {}` 掩盖，导致“消息消失”而非可观测协议错误。

### 3.3 收发、时间线与会话

#### [Protocol/RealQQService.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.cs)

- **现有能力**：服务组合根；会话保存/恢复/删除；登录后列表预载；票据刷新；重连；联系人/群列表；群详情；OIDB/OIDB-TRPC；群成员/公告/文件/管理；好友与空间入口。
- **证据**：源码事实；E4/E7/E8 只提供历史“接入/编译”证据。
- **UWP/UI 耦合**：`ApplicationData`、DPAPI、`CoreApplication/CoreDispatcher`、`App.IsWindowActive`、`Notifications`、静态 `App.Service` 生命周期。
- **可直接复用**：会话文件版本、GUID 一致性、网络失败保留票据/明确拒绝删票据、群列表 Web 兜底、OIDB 外层封包、群详情 mask、成员分页。
- **必须重构**：拆成 AccountSession、LoginService、ContactDirectory、ConversationRepository、TicketManager、ReconnectSupervisor；所有状态实例化；缓存/票据/偏好接口注入；用 `ILogger` 脱敏；以 Channel 发布事件；禁止服务层直接改 UI/磁贴；移除后台 20 秒与前台共享可变服务实例的模式。
- **OneBot 缺失**：没有 OneBot 账号配置、能力集、稳定事件键、outbox、管理 IPC、SQLite 持久化、标准失败码。
- **风险**：`EnsureConnectedInternalAsync` 把任何 `SsoRejectedException`（包括刷新/注册链路）当成最终凭证失效并删除 session；`GetContactsAsync/GetGroupsAsync` 吞错返回空/旧数据，上层可能误判“没有好友/群”；群详情 `GroupUin` 回退直接等于 groupCode，需真机核实；日志包含 UIN/票据长度/服务器原文，需脱敏。

#### [Protocol/RealQQService.Receive.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Receive.cs)

- **现有能力**：每轮 `syncFlag=0` 开始、`2` 结束；最多 16 批；保存 sync cookie；处理 C2C/群推送、已读、好友申请、配置推送、强制下线；删除前先落缓存；发送回显匹配 `_inFlightSends`。
- **UWP/UI 耦合**：`RunOnUiThread`、`App.IsWindowActive/ActiveChatKey`、Toast。
- **可直接复用**：syncFlag 修复、删除前落盘、账号隔离检查、pairLastReadTime 跳过旧未读、配置推送确认、离线原因解析。
- **必须重构**：接收循环与投影分离；历史消息只入仓储，实时消息才入事件通道；明确 ACK 顺序和 at-least-once 去重；取消异常不得当断线；通知和限流可观测。
- **OneBot 缺失**：没有完整 `RespPush`/`PbPushTransMsg`；没有撤回、成员变化、管理员变化、群文件上传、入退群、poke、honor 等 notice；没有匿名/临时会话识别。
- **风险**：`HandleIncomingPbMessage` 总 `catch {}`，坏消息无计数；`PollMessagesOnceAsync` 总 `catch { return false; }`，请求拒绝、超时、断线不可区分；同一消息改善图片时不会刷新事件/会话；后台主动丢弃除下线外所有推送，完全依赖轮询。

#### [Protocol/RealQQService.History.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.History.cs)

- **现有能力**：群 `0x88d_0` 取当前序号、`PbGetGroupMsg` 向前翻页；私聊 `PbGetOneDayRoamMsg` 游标；后台 40 群发现、5/15 群补尾；私聊前台最近 10 个补 15 条；已读序号差。
- **证据**：E2/E6；上游明确“未覆盖旧消息可进群查看”。
- **UWP/UI 耦合**：`RunOnUiThread`、`App.IsWindowActive/ActiveChatKey`、Toast。
- **可直接复用**：群序号区间、私聊漫游游标、历史与实时共用解析器、只更新较新会话摘要、read=MaxValue 表示未知。
- **必须重构**：历史查询与实时事件彻底分离；每会话游标持久化；限制每轮预算并支持取消；群 seq 全链路 ulong；批量 OIDB 响应逐项容错；补拉不得重复发 OneBot message 事件。
- **OneBot 缺失**：OneBot 没有通用“拉取所有历史”标准 API；`get_msg` 应由持久化 ID 索引提供，不能现场扫全部历史。
- **风险**：`GetMessagesAsync` 把 `_lastRemoteSync` 在请求前置为当前时间，失败才回滚，并发请求可能误以为已同步；群历史请求只取 count-1 跨度；后台策略固定且不代表全量同步；`ParseCount` 缺失会更新游标但返回 0，可能过早结束。

#### [Protocol/MessageTimeline.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/MessageTimeline.cs)

- **现有能力**：按时间+群 seq 排序；ID、群 seq、random+10 秒、私聊 seq+10 秒去重；同时间稳定插入；图片升级不替换气泡。
- **UWP/UI 耦合**：无，但依赖 UI 模型 `ChatMessage.SetImages`。
- **可直接复用**：去重/排序规则和离线测试案例，是移植优先级最高的纯逻辑之一。
- **必须重构**：索引按 `(account, chat, kind, protocolId)` 分区；保留 ulong seq；有限 LRU/TTL；禁止用“同秒+同 random”跨会话匹配；发送 pending、服务端回显、历史补收使用显式关联键；图片升级改为不可变替换+仓储事件。
- **OneBot 缺失**：没有持久化 ID 分配、事件稳定键、历史/实时来源。
- **风险**：`FindDuplicate` 对每个列表线性扫描；随机碰撞在 10 秒窗口会吞消息；`current.Id.StartsWith("s-")` 依赖本地 ID 格式；升级 images 时可能把 incoming 子对象的 owner 关系改到旧对象，需单独测试。

#### [Protocol/RealQQService.MessageParser.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.MessageParser.cs)

- **现有能力**：识别 C2C/群、发送者、msgType、seq/random/uid/time；文本、经典/扩展表情、@、图片、市场表情、文件、引用、XML/JSON 卡片摘要；忽略部分系统消息。
- **UWP/UI 耦合**：`Windows.Data.Json`、`Faces` 文本 token、UI 模型、`ResolveTitle`。
- **可直接复用**：经典元素 tag 2/4/8/12/13/45/51/53 分支、群识别、引用预览、文件 UUID、图片与文本清理规则。
- **必须重构**：先解析成协议原始消息+有序段，再由 OneBot 投影；每段保留类型和原始数据；XML/JSON 用安全解析器并限制深度/大小；未知段记录 `unsupported` 能力而非伪造文本；匿名/长消息/分片显式建模。
- **OneBot 缺失**：不能生成完整 `face/at/reply/image/record/video/json/xml/node`；只有 `MentionsMe`，没有所有 @ 目标；引用预览不等于 `reply` 段。
- **风险**：`IsIgnoredSystemMsgType` 可能吞掉未来通知类型；`msgContent` 和 `rich` 同时存在时逻辑优先 rich；非文字统一变 `[非文字消息]`，对 OneBot 是信息损失；时间缺失回退 `DateTimeOffset.Now` 会污染排序和事件时间；ID 在群 seq=0 或私聊 uid=0 时可能碰撞。

#### [Protocol/RealQQService.Conversations.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Conversations.cs)

- **现有能力**：会话排序、置顶/静音/标未读/删除/清历史、本地搜索、已读上报、好友置顶/免打扰与群提醒同步、按账号偏好文本文件。
- **UWP/UI 耦合**：`Notifications.UpdateLiveTile`、UI 线程事件、`ApplicationData`。
- **可直接复用**：未读差、群/私聊已读封包、偏好 revision 防止旧列表覆盖新推送、未知 mask 不覆盖、账号隔离 key。
- **必须重构**：本地偏好与 QQ 云端状态分离；写操作与已读状态机分离；缓存改 SQLite/仓库；搜索下沉有界查询；OneBot 不暴露本地“删除会话”为标准 action。
- **OneBot 缺失**：没有标准“设置会话免打扰/置顶”API；不应映射成群管理操作。
- **风险**：`MarkUnread` 只改本地；`RemoveConversation` 不删历史，重收可能复活；`ClearHistory` 不清 seq/random 索引，后续去重可能误命中；私聊已读取本地最后消息时间，若收到旧历史会误报已读；fire-and-forget 上报吞掉全部错误。

#### [Protocol/ConversationSync.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/ConversationSync.cs)、[RealQQService.PreferenceProbe.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.PreferenceProbe.cs)、[PreferenceProbe.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/PreferenceProbe.cs)

- **现有能力**：好友/群 SNS 字段解析、缺字段与空值、mask→静音/群助手、好友申请通知识别、只读诊断采样和脱敏字段形状报告。
- **证据**：E1、E4、E9；真实账号兼容仍待核对。
- **UWP/UI 耦合**：诊断最终由 UI 展示，但核心解析无 UWP。
- **可直接复用**：`Changes.Read`、`UnreadCount`、`PhoneRules`、revision、报告不保存原始包/完整 ID 的隐私设计。
- **必须重构**：偏好数据模型独立于 UI；诊断默认关闭、显式 opt-in、限时限量；账号/peer 只保留内部关联；不能自动上传。
- **OneBot 缺失**：不是 OneBot 标准能力，属于管理/诊断扩展。
- **风险**：好友推送尝试 4/15/0 三种前缀，启发式过宽可能误判；群置顶只在变更推送可用，首次恢复会丢失。

### 3.4 媒体、文件、表情与群目录

#### [Protocol/RealQQService.Send.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Send.cs)

- **现有能力**：文字/表情/@/引用、单图/多图/图文混排、群 `CustomFace`、私聊 `NotOnlineImage`、sticker subtype、主动撤回、群/私聊文件上传发送、Highway 会话、100 MB 文件限制。
- **证据**：E6–E9；媒体真机验收仍为清单。
- **UWP/UI 耦合**：`StorageFile`、`ApplicationData`、`RunOnUiThread`、UI 模型。
- **可直接复用**：`BuildSendMsgPacket`、13 字节 `attr6Buf`、图片资源 ID、引用 src 字段、群/私聊图片元素、撤回封包、文件申请/秒传/上传 succ 流程。
- **必须重构**：统一 `SendRequest`/outbox；发送前落 `pending`，ACK 后原子确认；超时结果标 unknown 而非直接失败；重试使用稳定 client message key；媒体上传与消息发送分阶段；流式文件；引用/@ 使用结构化段；撤回以协议结果为准，不伪造本地成功。
- **OneBot 缺失**：语音/视频/闪照/匿名/合并转发/JSON/XML/位置/音乐等发送段；`auto_escape` 需要独立纯文本路径；文件不是 OneBot 11 标准消息段，不能假装 `image`。
- **风险**：`SendTextAsync` 两次尝试使用新 seq 但同 random，超时后可能双发；图片重试重新上传；`SendFileAsync` 没有 in-flight/echo 关联，回显会形成重复；撤回 notice 固定 `IsMine=true`，可能错误渲染；文件上传全部读入内存，100 MB×并发会压垮 Host；`BuildFileUploadExt` 等硬编码客户端画像需验证。

#### [Protocol/HighwayClient.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/HighwayClient.cs)

- **现有能力**：图片读取/WebP 转 PNG/JPEG 缩放；64 KiB/128 KiB 分块、MD5、ticket 滚动、端点大小端回退、15 秒连接/30 秒分块超时。
- **UWP/UI 耦合**：`BitmapDecoder/BitmapEncoder`、`InMemoryRandomAccessStream`、`StorageFile`、`DataWriter`。
- **可直接复用**：Highway 帧格式、分块头、ticket 字段、端点候选、上传进度、25 MB 图片限制。
- **必须重构**：图片编解码注入跨平台实现；字节流式读取；每端点/全局取消；限制重试次数；响应严格校验 `0x29` 尾包（当前只读取但未检查）；外部 URL 下载做 SSRF 防护。
- **OneBot 缺失**：OneBot `get_image/can_send_image` 需要统一媒体仓库，不能只返回临时 qpic URL。
- **风险**：无鉴权远程图片下载 fallback；图片压缩失败仍发送原始 bytes；`_seqCounter` 是进程静态且 `Interlocked.Add(...,2)` 从 1002 开始，多账号共享；失败后换端点会从第 0 块重传，无断点续传。

#### [Protocol/RealQQService.Images.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Images.cs)、[RealQQService.MediaUrls.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.MediaUrls.cs)

- **现有能力**：legacy/NT 图片元素配对、重复图片保留、候选 URL 排序、MD5 回退 URL、NT index/rkey、群/私聊图片重新寻址、缓存多图序列化。
- **UWP/UI 耦合**：依赖 UI `ChatMessage`；`ImageAddress` 本身平台无关。
- **可直接复用**：`MessageImages` 配对算法、候选归一化、NT rkey 刷新/失败退避、缓存读写格式的测试案例。
- **必须重构**：`ImageItem` 独立 DTO；URL 解析用 `UriBuilder`；下载器限制 host/redirect/私网/大小/类型；缓存 key 与临时鉴权分离；URL 失效后异步更新并发布媒体状态，不修改消息身份。
- **OneBot 缺失**：OneBot image 段的 `file/url/cache` 生命周期管理、闪照类型、媒体持久化索引。
- **风险**：`IsValidUrl` 接受任意 http(s) 主机；`ImageAddress.NormalizeCacheKey` 只移除 `rkey/rf`，其他临时 token 仍可能使缓存失效；NT 与 classic URL 可用性没有当前真机证据。

#### [Protocol/GroupDirectory.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/GroupDirectory.cs)、[RealQQService.Send.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Send.cs) 文件部分、[RealQQService.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.cs) 文件下载部分

- **现有能力**：`0x6d8_1` 目录、文件夹/文件顺序、下一页 context；`0x6d8_2/3` 容量与数量；`0x6d6_2` 下载地址；群文件申请/上传/feed；离线文件申请上传/下载。
- **UWP/UI 耦合**：下载目录/StorageFile/ApplicationData。
- **可直接复用**：请求字段、服务端顺序、stalled pagination 处理、容量独立失败、FTN cookie、URL/IP/DNS 候选。
- **必须重构**：文件仓库接口、安全文件名、下载临时文件+原子改名、流式哈希、大小/时长限额、取消、路径遍历防护；群文件管理操作独立能力。
- **OneBot 缺失**：OneBot 11 没有群文件 API；可作为扩展 action，但必须明确非标准。不能把任意群文件映射成 `send_group_msg`。
- **风险**：`DownloadToLocalAsync` 只清理失败文件，不校验 `Content-Length`/实际大小；cookie 会随候选域名复用；IP 回退可能产生不安全 HTTP；文件上传前复制到永久 downloads 可能留下垃圾。

#### [Protocol/RealQQService.Friends.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Friends.cs)、[RealQQService.Stickers.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Stickers.cs)、[FaceCodec.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/FaceCodec.cs)、[FaceRoam.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/FaceRoam.cs)

- **现有能力**：资料查询、备注/删好友、申请验证方式检查、好友申请列表/处理；本地收藏与云端收藏只读；经典/扩展表情编解码；收藏 URL 校验和顺序。
- **证据**：E9 明确部分好友/图片接口尚未真实账号联调；表情显示仍需与手机 QQ 对照（[CHANGELOG.md:23](../.upstream/QQWP/docs/CHANGELOG.md#L23)）。
- **UWP/UI 耦合**：收藏文本用 `ApplicationData/FileIO`；模型有 UI 属性。
- **可直接复用**：好友操作结果码检查、备注后回读确认、申请 owner 校验、表情 tag、收藏去重/顺序/ID 防穿越。
- **必须重构**：好友申请独立有界列表和幂等处理；本地收藏改媒体库；云端只读 capability；删除/同意等写操作需要权限和审计。
- **OneBot 缺失**：`set_friend_add_request/get_stranger_info/get_friend_list` 可映射；没有云端收藏、删好友、改备注标准 API。
- **风险**：好友申请只识别部分字段，可能漏掉系统/群申请；本地 `stickers.txt` 全局而非按账号，跨账号可能看到同一收藏（源码注释称本机共享，这是产品选择但需明确）；`FaceRoam` 只保证字符串形态，不保证资源存在。

#### [Protocol/QzoneClient.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/QzoneClient.cs)

- **现有能力**：空间动态读取/点赞/评论/发布、群 Web 兜底、群公告读写、图片上传。
- **证据**：E7/E8/E10；上游明确 pskey Web 接受度、刷新和部分字段未验证。本次按任务范围未逐行审计全部 1506 行，仅核对与协议审查相关的依赖和入口。
- **UWP/UI 耦合**：`Windows.Storage`、图片 URI、空间模型。
- **可直接复用**：暂不进入 OneBot 核心；若保留管理扩展，先单独审计 HTTP 鉴权、CSRF/token、限流、错误码与内容安全。
- **必须重构**：作为可选 `IQzoneExtension`，与消息协议隔离；失败不得影响在线状态。
- **OneBot 缺失**：OneBot 11 无空间标准 API。
- **风险**：Web 接口易变、验证码/风控、pskey 误用、凭据出现在 URL/日志；不应成为首版阻断链路。

## 4. 横切风险清单

### 消息正确性

1. **历史事件污染**：当前 `HandleIncomingPbMessage` 同时服务实时和历史入口；必须在解析前打 `DeliveryKind`，只有实时推送和确认后的本人回显可生成 OneBot message 事件。
2. **ID 不稳定**：本机 pending ID、服务端回显 ID、群 seq ID、私聊 uid ID 会变化；OneBot ID 必须在首次接收时写入 SQLite 并永久映射。
3. **重复与漏消息并存**：random/seq/时间启发式去重会误吞；超时重发又会双发。需要 at-least-once 接收+稳定事件键，发送采用 client nonce/outbox。
4. **未读可能错清**：本地最后消息时间、已读推送宽松回退、历史补收都会影响已读；未读必须是带来源和版本的状态，不能直接覆盖。
5. **撤回不完整**：本地主动撤回不等于远端撤回同步；管理员撤回与他人撤回需 notice，不能复用“我撤回”的本地气泡。
6. **结构丢失**：未知消息统一 `[非文字消息]` 会掩盖协议变化；应保留 unsupported 元数据、计数和诊断。

### 会话、缓存与资源

1. 上游 `_history` 无界；目标必须按账号/会话设置保留策略，消息正文 opt-in，图片独立限额。
2. `cache_<uin>.bin` 明文且一次全量序列化，消息多时持锁时间长；改 SQLite WAL、短事务、增量写入和迁移。
3. 偏好文本文件和收藏文本文件不是事务存储；目标用统一元数据表，账号隔离。
4. 后台/前台共享 service，多实例和冷启动有竞态；目标一账号一 supervisor、有界队列、优雅停连。
5. 文件/图片读入内存，解压和下载无完整限额；必须流式化和限额。

### 重连、认证与并发

1. 5 秒轮询+30 秒心跳不是限流友好的后台策略；改自适应退避、抖动、服务端提示和离线补拉。
2. 连接重试最多 0/2/4 秒，之后无持续恢复计划；认证失败与临时断线必须分流。
3. `_reconnectGate` 只覆盖部分路径；登录、票据刷新、发送、rkey、列表刷新之间仍可能并发修改 `_login/_transport`。
4. 原生全局 RNG 与 Highway 静态 seq 不支持多账号并发；目标禁止进程全局可变状态。
5. 票据刷新 4.5 小时只是启发式；真实 TTL/服务端拒绝矩阵未验证，必须以 401/拒绝码驱动并保留旧票直到新票完整解析。
6. session 删除与保存没有跨账号文件锁/代际检查；账号切换时旧任务可能写错缓存。

### 安全与隐私

1. 日志出现 UIN、票据长度、服务器错误原文；默认结构化脱敏，禁止票据、二维码、原始包。
2. OneBot HTTP/WS 是远程入口，所有 QQ 号、消息段、URL、路径都要校验；`get_credentials/get_cookies/get_csrf_token` 默认拒绝。
3. 媒体下载必须防 SSRF、DNS rebinding、重定向绕过、私网/回环/metadata 地址和超大响应。
4. 群管理/删好友/撤回/同意申请是写操作，需能力开关、权限校验、审计和幂等。
5. GPL 与签名来源许可未确认前，不发布二进制或对外服务。

## 5. OneBot 11 缺失能力矩阵

标准依据：[公开 API](../.upstream/onebot-11/api/public.md)、[消息事件](../.upstream/onebot-11/event/message.md)、[通知事件](../.upstream/onebot-11/event/notice.md)、[元事件](../.upstream/onebot-11/event/meta.md)、[消息段](../.upstream/onebot-11/message/segment.md)。

| OneBot 能力 | QQWP 基础 | 首版建议 |
|---|---|---|
| `send_private_msg/send_group_msg/send_msg` 文本、face、at、reply、image | 有协议构造，但 UI 文本 token/偏移模型 | 重构后支持；结构化段输入；auto_escape 独立 |
| `delete_msg/get_msg` | 有主动撤回；get_msg 需自行建索引 | 持久化 ID 后支持；撤回结果以服务端为准 |
| `get_friend_list/get_group_list/get_group_member_list/get_group_info/get_stranger_info` | 有 | 支持，但字段允许 best-effort，缺字段不得编造 |
| `set_group_ban/whole_ban/kick/admin/card/leave` | 有 | 支持并加权限/审计；匿名相关暂不支持 |
| `set_friend_add_request` | 好友申请有；群申请无 | 好友可做；群申请返回 1400 |
| 群/私聊 message 事件 | 有实时解析，缺稳定 ID/结构化段 | 核心；历史不得投影为实时 |
| friend/group recall notice | 仅本地撤回 | 缺失；需 `ReqPush/PbPushTransMsg` 解码 |
| group_increase/decrease/admin/ban/upload notice | 无完整分发 | 缺失；先补推送确认和事件去重 |
| friend_add notice | 仅刷新申请列表 | 部分；需稳定通知 |
| record/video 收发 | 无 | 不支持；返回 1400，不把缩略图当图片 |
| forward/node、长消息 | 无 | 不支持；设置递归/体积限制后再做 |
| json/xml 卡片 | 仅摘要 | 保留原文后可接收；发送默认不支持 |
| anonymous、临时会话 | 未建模 | 不支持；不得把临时会话当好友正常上报 |
| poke、honor、lucky_king | 无 | 不支持 |
| `get_image/get_record/can_send_*` | 仅有临时图片 URL | 媒体仓库后支持 image；record 不支持 |
| `get_cookies/get_credentials/get_csrf_token` | 有 skey/pskey，但不应暴露 | 默认拒绝；如开放需独立授权 |
| `send_like`、群匿名/改名/专属头衔、群荣誉、重启/清理缓存 | 无或非协议层 | 扩展/管理面；标准未实现项明确 1400 |
| 元事件 lifecycle/heartbeat | UWP 在线状态不等于 OneBot 连接状态 | Transport/Host 生成，与 QQ 连接分离 |

**错误语义**：按 [ARCHITECTURE-CONTRACT.md:24](ARCHITECTURE-CONTRACT.md#L24)，不支持能力抛 `ProtocolCapabilityException`，Dispatcher 返回 `retcode=1400` 与 `wording`；网络失败、认证失效、参数错误、服务端拒绝必须使用不同可观测结果，禁止空列表冒充成功。

## 6. 建议移植顺序

### 阶段 0：证据与安全门槛（不写业务代码也可完成）

1. 固定 upstream commit、许可清单和原生来源说明；公开签名算法授权未确认前只内部构建。
2. 在 CI 运行 491 原生向量、ABI/空缓冲/容量模糊测试；建立目标 RID 原生库。
3. 建立测试账号真机验收脚本：扫码→上线→C2C/群文字→表情/@/引用→图片→撤回→断网恢复→票据刷新→强制下线；记录版本、时间、脱敏字段，不记录票据/原始包。
4. 实现前先冻结 Core DTO、持久化消息 ID、Channel 事件与能力枚举。

### 阶段 1：平台无关协议底座

1. `BinaryWire` + `ImageAddress` + `FaceCodec/FaceRoam` + `ConversationSync` + `MessageTimeline` 的纯逻辑移植和黄金向量。
2. `INativeCrypto` 包装现有 C ABI；修复/串行化全局 RNG；`IFileSystem/ISecureCredentialStore/IClock/IRandom` 注入。
3. `SsoTransport` 改跨平台 socket、单接收循环、有界 pending、原子 seq、错误分类和取消。
4. `WtLoginClient` 改 HttpClient/System.Text.Json，完成扫码与票据刷新真机验证后再进入下一阶段。

### 阶段 2：最小在线消息链路

1. 账号状态机、票据持久化、连接 supervisor、心跳/轮询退避。
2. 消息解析→Core 有序消息段→SQLite/稳定 OneBot ID→实时 Channel。
3. 仅文字、经典/扩展 face、@、reply、image 的发送；先实现 outbox 和去重，再做便利 API。
4. 历史补收单独入库，不产生实时事件；群 seq 全 ulong，私聊游标持久化。

### 阶段 3：目录、已读、通知与管理

1. 联系人/群/成员只读查询和 best-effort 字段。
2. 已读状态机、置顶/免打扰本地管理（不冒充 OneBot 标准）。
3. `RespPush/PbPushTransMsg` 确认与撤回/成员/管理员/入退群/文件 notice。
4. 群管理写操作、好友申请；每项先真机验证再暴露。

### 阶段 4：媒体与扩展

1. 跨平台图片编解码、Highway 流式上传、媒体仓库、SSRF/大小/超时限制。
2. 群文件/离线文件作为非标准扩展。
3. 语音/视频、长消息/合并转发需独立协议设计；空间最后作为可选扩展。

## 7. 建议接口契约

以下为目标契约建议，不是上游现有 API，也不是已实现声明。

```text
IQQProtocol
  AccountId, LoginState, Capabilities
  StartAsync(ct), StopAsync(ct), ObserveLoginAsync(ct)
  GetPrivateInfo/GetFriendList/GetGroupList/GetGroupInfo/GetGroupMembers(ct)
  GetMessageByStableIdAsync(messageId, ct)
  SendMessageAsync(ChatId, MessageDraft, ct) -> SendReceipt
  RecallAsync(messageId, ct)
  ReadAsync(ChatId, ReadPosition, ct)
  Events -> Channel<BotEvent>             // bounded; FullMode explicit

MessageDraft
  ClientMessageId: Guid                 // persisted before first send
  Segments: IReadOnlyList<IMessageSegment>
  ReplyToMessageId?: long
  Metadata: PlatformNeutralMap

ProtocolMessage
  AccountId, ChatId, SenderId, TimestampUtc
  ProtocolSequence: ulong, ProtocolRandom: uint, ProtocolUid: ulong
  StableMessageId: long                  // OneBot int32-compatible mapping
  Segments: IReadOnlyList<IMessageSegment>
  DeliveryKind: Historical | Realtime
  RawMetadataRef?: string               // opt-in, bounded, redacted

SendReceipt
  ClientMessageId, StableMessageId?
  State: Pending | Accepted | Rejected | Unknown
  ProviderCode?, Error?

BotEvent
  StableEventId: string                  // account+source+protocol identity
  Kind: Message | Notice | Request | Meta
  AccountId, OccurredAtUtc, Payload

IQqTransport
  ConnectAsync(ct), SendAsync(frame, ct)
  RequestAsync(command, body, ct) -> Reply
  Received -> Channel<TransportFrame>
  Disconnected -> Channel<TransportError>

INativeCrypto / IMediaStore / ISecureCredentialStore / IFileSystem
  全部异步可取消；容量、超时、租户/账号隔离在接口契约中明确。
```

### 必须写进测试的契约

- 历史补收 100 条不产生 message 事件；同一实时推送重放 10 次只产生一个稳定事件键。
- 进程重启后 `get_msg`、撤回、回复仍解析到同一 OneBot ID。
- 发送 ACK 与回显任意顺序、同秒、重复图片均不产生重复气泡/事件。
- 取消不是成功；断线不是登出；认证拒绝不能意外删除可恢复票据。
- 两账号并发登录/ECDH/发送不共享 RNG、seq、缓存或事件 ID。
- 不支持语音/合并转发返回 1400，而不是空文件或伪造成功。
- 恶意/损坏包、超大 varint、无限容器、zlib 炸弹、SSRF URL 均被有界拒绝并可观测。

## 8. 本次审查边界

- 未执行任何编译、测试、原生构建、QQ 登录、抓包或网络发送；因此所有“可运行”判断均不是本次验证结果。
- 已完整阅读任务指定文件；`QzoneClient.cs` 仅做入口/依赖/证据核对，未声称逐行完成其 1506 行审计。
- 上游 `research-group-qzone.md` 是文档研究而非真机报告；本文引用它只用于标注“未验证”，不把它当实现证明。
- 目标项目当前是否已有其它代理新增实现，不在本审查结论内；合并时以最终 diff 和 CI/验收记录为准。
