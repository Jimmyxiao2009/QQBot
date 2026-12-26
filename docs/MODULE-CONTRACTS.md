# QQBot 模块接口契约与文件所有权（初始建议）

## 1. 目标与约束

- Timeline：`tree-c885efd4b00cfcdf`；任务：`init`、`audit`。
- 目标框架：`net10.0`；桌面：Avalonia `12.2.2`；持久化：SQLite `11.0.1`；HTTP/WS/POST：ASP.NET Core；全局 `Nullable=enable`、`TreatWarningsAsErrors=true`、central package management。依据 [Directory.Build.props](/root/workspace/QQBot/Directory.Build.props#L1-L20)、[Directory.Packages.props](/root/workspace/QQBot/Directory.Packages.props#L1-L20)。
- 本文是**初始接口与分工契约**，不是已编译实现。代码示例应作为模块负责人实现边界；如需调整命名，只能由接口 owner 修改并同步依赖方，不能各自另建一套 DTO。
- 依赖方向、公开 API 和安全边界必须可被架构测试检查。Core 禁止引用 UWP/WinUI、Avalonia、ASP.NET Core、`Windows.*`、`StorageFile`、SQLite、`HttpClient` 具体类型、协议私有报文或 UI Dispatcher。
- 本机禁止编译；由负责人把编译与测试交给 CI。提交前必须保证零 warning，不能靠全局 `NoWarn` 隐藏接口废弃或 nullable 问题。

## 2. 项目布局与依赖方向

```text
Core ← Native ← Protocol ← Host ← Desktop
  ↑       ↑          ↑        ↑
  └──── OneBot ← Transport ───┘
  ↑
Sdk ← Desktop / Cli
```

准确的项目引用：

| 项目 | 允许引用 | 禁止引用/职责边界 |
| --- | --- | --- |
| `QQBot.Core` | BCL、`TimeProvider`、`System.Threading.Channels` | 不引用其他项目、UI、Web、SQLite、原生库、具体网络/存储实现 |
| `QQBot.Native` | Core | 不引用 Protocol/Host/UI；只做 ABI 加载、原生算法与纯 codec |
| `QQBot.Protocol` | Core、Native | 不引用 OneBot/Transport/Host/UI；只实现 QQ 协议与领域服务 |
| `QQBot.OneBot` | Core | 只做 OneBot 11 映射/校验/序列化；不实现 QQ、不监听端口、不访问凭据 |
| `QQBot.Transport` | Core、OneBot、ASP.NET Core | 不直接调用 Protocol；只处理 HTTP/WS/POST、鉴权、限流与请求转发 |
| `QQBot.Host` | Core、Protocol、Native、OneBot、Transport、Microsoft.Extensions.*、SQLite | 组合根、后台服务、配置、持久化、资源限制、IPC；不引用 Desktop/Cli/Sdk |
| `QQBot.Desktop` | Core、Host、Sdk、Avalonia | UI/ViewModel/平台适配；不直接引用 Protocol 实现或解析 OneBot JSON |
| `QQBot.Cli` | Core、Host、Sdk | 参数、常驻/单次命令、退出码；不引用 Desktop |
| `QQBot.Sdk` | Core、OneBot、`Microsoft.Extensions.Http` | 类型化客户端；不引用 Host/Protocol，不复制业务规则 |

## 3. Core：平台无关模型与端口

建议路径：`src/QQBot.Core/Abstractions/*.cs`、`src/QQBot.Core/Models/*.cs`、`src/QQBot.Core/Errors/*.cs`。

### 3.1 标识、时间与结果

```csharp
using System.Globalization;

namespace QQBot.Core;

public readonly record struct AccountId(ulong Value)
{
    public static AccountId Parse(string value) => new(ulong.Parse(value, CultureInfo.InvariantCulture));
    public override string ToString() => Value.ToString(CultureInfo.InvariantCulture);
}

public readonly record struct PeerId(ulong Value);
public readonly record struct MessageId(string Value);
public readonly record struct ResourceId(string Value);
public readonly record struct IdempotencyKey(string Value);

public enum PeerKind { Private, Group }

public sealed record Peer(PeerId Id, PeerKind Kind, string? Title = null);

public sealed record SendMessageResult(
    MessageId LocalId,
    MessageId? ServerId,
    DateTimeOffset SentAt,
    bool DeliveryConfirmed);

public enum BotErrorCode
{
    NotAuthenticated,
    SessionExpired,
    InvalidRequest,
    NotFound,
    Conflict,
    RateLimited,
    ResourceLimitExceeded,
    RemoteRejected,
    TransportFailure,
    ProtocolFailure,
    StorageFailure,
    NativeFailure,
    Unsupported,
    Internal
}

public sealed class BotException : Exception
{
    public BotException(BotErrorCode code, string message, Exception? inner = null)
        : base(message, inner) => Code = code;

    public BotErrorCode Code { get; }
}
```

规则：

- 对外 ID 用 `string`，内部数值用 `ulong`；所有格式化/解析使用 invariant culture。
- 所有异步 API 接受尾随 `CancellationToken`；不捕获 `OperationCanceledException` 后转成成功。
- 不返回 `null` 表示失败；可空引用只表达真实可选值。
- 错误只映射稳定 `BotErrorCode`，远端敏感原文不进入 OneBot 公共错误或日志。

### 3.2 会话与领域服务

```csharp
public enum LoginStage { Idle, Preparing, WaitingScan, WaitingConfirm, Online, Expired, Failed }

public sealed record LoginProgress(LoginStage Stage, string? Message = null);

public interface ISessionService
{
    AccountSnapshot? CurrentAccount { get; }
    Task<LoginProgress> RestoreAsync(CancellationToken cancellationToken);
    Task<LoginProgress> StartQrLoginAsync(CancellationToken cancellationToken);
    Task<LoginProgress> PollLoginAsync(CancellationToken cancellationToken);
    Task CancelLoginAsync(CancellationToken cancellationToken);
    Task LogoutAsync(CancellationToken cancellationToken);
}

public interface IQQService
{
    Task<SendMessageResult> SendTextAsync(
        Peer peer, string text, MessageId? replyTo, IReadOnlyList<Mention> mentions,
        IdempotencyKey idempotencyKey, CancellationToken cancellationToken);

    Task<SendMessageResult> SendMediaAsync(
        Peer peer, IReadOnlyList<ResourceId> resources, string? text,
        MessageId? replyTo, IReadOnlyList<Mention> mentions,
        IdempotencyKey idempotencyKey, IProgress<TransferProgress> progress,
        CancellationToken cancellationToken);

    Task<RecallResult> RecallAsync(
        Peer peer, MessageId messageId, CancellationToken cancellationToken);

    Task<IReadOnlyList<MessageRecord>> GetHistoryAsync(
        Peer peer, HistoryCursor? before, int limit, CancellationToken cancellationToken);

    Task<IReadOnlyList<ContactRecord>> GetContactsAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<GroupRecord>> GetGroupsAsync(CancellationToken cancellationToken);
}

public sealed record AccountSnapshot(AccountId Id, string DisplayName, bool IsOnline);
public sealed record Mention(uint Start, uint Length, PeerId Target, string Label);
public sealed record RecallResult(bool Accepted);
public sealed record TransferProgress(long CompletedBytes, long? TotalBytes);
public sealed record HistoryCursor(string Value);

public sealed record MessageRecord(
    MessageId Id, Peer Peer, AccountId SenderId, string SenderName,
    DateTimeOffset SentAt, MessageContent Content, bool IsOutgoing,
    MessageId? ReplyTo, IReadOnlyList<Mention> Mentions, bool MentionsMe);

public abstract record MessageContent;
public sealed record TextContent(string Text) : MessageContent;
public sealed record MediaContent(IReadOnlyList<ResourceId> Resources, string? Caption) : MessageContent;
public sealed record FileContent(ResourceId Resource, string FileName, long Size) : MessageContent;
public sealed record UnsupportedContent(string Summary) : MessageContent;
```

`IQQService` 是领域门面；真实协议会话状态不得暴露到 OneBot/UI。发送持久化与幂等由 Host 的事务边界协调，Protocol 只在确认远端接受后回写 server ID。

### 3.3 事件与进度

```csharp
public abstract record BotEvent(Guid EventId, DateTimeOffset OccurredAt, AccountSnapshot Account);
public sealed record MessageReceivedEvent(
    Guid EventId, DateTimeOffset OccurredAt, AccountSnapshot Account, MessageRecord Message) : BotEvent(EventId, OccurredAt, Account);
public sealed record MessageUpdatedEvent(
    Guid EventId, DateTimeOffset OccurredAt, AccountSnapshot Account, MessageRecord Message) : BotEvent(EventId, OccurredAt, Account);
public sealed record SessionStateChangedEvent(
    Guid EventId, DateTimeOffset OccurredAt, AccountSnapshot Account, LoginStage Stage) : BotEvent(EventId, OccurredAt, Account);

public interface IBotEventStream
{
    ValueTask PublishAsync(BotEvent botEvent, CancellationToken cancellationToken);
    IAsyncEnumerable<BotEvent> SubscribeAsync(CancellationToken cancellationToken);
}
```

- Host 实现广播语义，OneBot、Desktop、审计各有独立订阅；慢订阅者有有界队列和明确的丢弃策略，不能阻塞协议接收。
- 事件为不可变快照；Domain 模型不实现 `INotifyPropertyChanged`。
- UI 只允许在 Avalonia Dispatcher 上更新 ViewModel。Core 不提供 `RunOnUiThread`。

### 3.4 秘密、设备身份、资源、网络、日志端口

```csharp
public interface ISecretStore
{
    Task StoreAsync(string key, ReadOnlyMemory<byte> secret, CancellationToken cancellationToken);
    Task<byte[]?> ReadAsync(string key, CancellationToken cancellationToken);
    Task DeleteAsync(string key, CancellationToken cancellationToken);
}

public interface IDeviceIdentityStore
{
    Task<byte[]> GetOrCreateGuidAsync(CancellationToken cancellationToken);
}

public sealed record ResourceMetadata(
    string FileName, string MediaType, long? Length, string? Sha256 = null);

public interface IResourceService
{
    Task<ResourceId> ImportAsync(
        Stream content, ResourceMetadata metadata, CancellationToken cancellationToken);

    Task<ResourceId> FetchAsync(
        Uri remoteUri, CancellationToken cancellationToken);

    Task<Stream> OpenReadAsync(ResourceId resourceId, CancellationToken cancellationToken);
    Task<ResourceMetadata> GetMetadataAsync(ResourceId resourceId, CancellationToken cancellationToken);
    Task DeleteAsync(ResourceId resourceId, CancellationToken cancellationToken);
}

public interface ITcpConnection : IAsyncDisposable
{
    Task ConnectAsync(string host, int port, CancellationToken cancellationToken);
    Stream Stream { get; }
}

public interface ISessionRepository
{
    Task<PersistedSession?> LoadAsync(CancellationToken cancellationToken);
    Task SaveAsync(PersistedSession session, CancellationToken cancellationToken);
    Task DeleteAsync(CancellationToken cancellationToken);
}

public sealed record PersistedSession(
    AccountId Account, Guid DeviceId, DateTimeOffset TicketUpdatedUtc,
    ReadOnlyMemory<byte> ProtectedPayload, int Version);
```

补充规则：

- `ISecretStore` 禁止明文降级；实现由 Host 选择 Windows DPAPI/凭据管理器、macOS Keychain、Linux Secret Service。`PersistedSession.ProtectedPayload` 是已经由 SecretStore 保护的字节，不再含明文票据。
- `IResourceService` 是唯一允许远程下载的入口，执行第 7 节全部 SSRF/大小/配额策略。调用方不能传任意 `HttpClient`。
- `Stream` 的所有权属于调用方；实现必须尊重 `Stream.CanSeek`，不得假设 `StorageFile` 或可回滚文件。
- 日志使用 `Microsoft.Extensions.Logging.ILogger<T>`，Core 只定义日志分类常量；凭据、Cookie、完整 URL、二维码、原始报文禁止记录。
- 时钟使用 .NET `TimeProvider`；定时器由 Host 管理，UI 页面不持有全局网络定时器。

## 4. Native：ABI 与纯算法

建议路径：`src/QQBot.Native/INativeCrypto.cs`、`NativeLibraryLoader.cs`、`QQNativeCrypto.cs`、`IWebPDecoder.cs`、`WebPDecoder.cs`。

```csharp
public interface INativeCrypto
{
    byte[] Md5(ReadOnlySpan<byte> data);
    byte[] TeaEncrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> plain);
    bool TryTeaDecrypt(ReadOnlySpan<byte> key, ReadOnlySpan<byte> cipher, out byte[] plain);
    EcdhResult Ecdh(ReadOnlySpan<byte> serverPublicKey);
    byte[] BuildEnergy(uint utcSeconds, uint uin, ReadOnlySpan<byte> guid, uint subcommand);
    byte[] BuildReserve(ulong uin, ReadOnlySpan<byte> body, byte[] signerState);
}

public sealed record EcdhResult(byte[] ClientPublicKey, byte[] SharedKey);

public interface IWebPDecoder
{
    bool TryGetInfo(ReadOnlySpan<byte> data, out int width, out int height);
    bool TryDecodeBgra(ReadOnlySpan<byte> data, out byte[] bgraPremultiplied, out int width, out int height);
}
```

文件所有权：

- Native owner 唯一维护 P/Invoke、RID 映射、DllImport 签名和内存分配；`qqwp_native.dll`、`libqqwp_native.so`、`libqqwp_native.dylib` 的装载与错误只能出现在此项目。
- 10 个上游导出保持现有 ABI：MD5、TEA encrypt/decrypt、ECDH、energy login/subcmd、signer prepare、build reserve、WebP info/decode。
- 输入大小、输出容量、`uint`/`int` 转换必须 checked；原生失败映射 `BotException(NativeFailure)`，加载失败需包含 RID 和期望库名，但不泄露绝对路径。
- Native 单元测试归 `tests/QQBot.Native.Tests`；跨平台运行矩阵归 CI。向量通过后可移除对上游 Windows 构建脚本的依赖。

## 5. Protocol：QQ 协议实现

建议路径：

```text
src/QQBot.Protocol/
  BinaryWire.cs
  Jce/        Pb/
  Faces/
  SsoTransport.cs
  WtLoginClient.cs
  HighwayClient.cs
  QzoneClient.cs          # 可选能力
  RealQQService.cs        # IQQService/ISessionService 适配
  Session/
  MessageParsing/
```

边界：

- 纯 codec、消息解析、时间线/去重只依赖 BCL 和 Core DTO；不得引用 `QQWP.Common.RemoteImage`、`AppLog`、`App`、`CoreDispatcher`。
- 原始连接通过 Core `ITcpConnection`；HTTP 通过 Host 注入的 `IHttpClientFactory` 或内部协议网络适配，不在 Protocol 里读取全局 Host 配置。
- 登录秘密只驻留内存与 Core SecretStore；公开属性不得返回票据。资源加载调用 `IResourceService`，不识别 `ms-appdata:`/`ms-appx:`。
- 协议 owner 负责登录、心跳、重连、消息收发、去重、撤回、群文件、好友/群列表与协议错误映射；不得返回 UI 通知模型。
- 推荐拆分 `LoginStateMachine`、`ReceivePipeline`、`MessageSendPipeline`、`Timeline`，分别用 fake connection/fake native 做离线测试。

## 6. OneBot：协议映射，不监听网络

建议路径：`src/QQBot.OneBot/OneBot11.cs`、`ActionNames.cs`、`OneBotActionRequest.cs`、`OneBotActionResponse.cs`、`OneBotEventEncoder.cs`、`IOneBotActionDispatcher.cs`、`OneBotActionDispatcher.cs`。

```csharp
public sealed record OneBotActionRequest(
    string Action, JsonElement Params, JsonElement? Echo);

public sealed record OneBotActionResponse(
    int Status, int RetCode, JsonElement? Data, string? Message, string? Wording, JsonElement? Echo);

public interface IOneBotCodec
{
    OneBotActionRequest DecodeAction(ReadOnlySpan<byte> utf8Json);
    byte[] EncodeResponse(OneBotActionResponse response);
    byte[] EncodeEvent(BotEvent botEvent);
}

public interface IOneBotActionDispatcher
{
    Task<OneBotActionResponse> DispatchAsync(
        OneBotActionRequest request, CancellationToken cancellationToken);
}
```

首批 action 名称常量：`send_private_msg`、`send_group_msg`、`send_msg`、`delete_msg`、`get_msg`、`get_login_info`、`get_friend_list`、`get_group_list`、`get_group_member_list`、`get_group_member_info`、`get_status`、`get_version_info`、`set_group_kick`、`set_group_ban`、`set_group_whole_ban`、`set_group_card`、`set_group_leave`、`set_friend_add_request`、`set_group_add_request`、`get_image`、`get_file`、`can_send_image`、`can_send_record`、`upload_file`、`upload_image`。

映射约束：

- `self_id`/`user_id`/`group_id`/`message_id` 用字符串在 JSON 中输出，避免 JavaScript 大整数精度丢失。
- `message` 自动类型兼容 CQ 码字符串与消息段数组；输出默认消息段数组，文本/图片/回复/at 保留顺序。
- `message_id` 是持久化、可解析的逻辑 ID；撤回/获取消息通过统一 `IMessageIdStore`，不能用进程内随机 ID。
- OneBot owner 只能依赖 Core 门面和 Core DTO；未知 action 返回规范失败，不得吞异常或返回半成功数据。
- 事件有稳定 `time`、`self_id`、`post_type`、message/notice/request/meta_event 类型；心跳/生命周期 meta event 由 Host 提供时钟，不在 OneBot 内启动定时器。

## 7. Transport：ASP.NET Core 边界

建议路径：`src/QQBot.Transport/TransportOptions.cs`、`AddQQBotTransport.cs`、`Endpoints/OneBotHttpEndpoints.cs`、`Endpoints/OneBotWebSocketEndpoints.cs`、`OneBotHostedService.cs`、`Authentication/`、`Management/`。

```csharp
public sealed class TransportOptions
{
    public string? OneBotAccessToken { get; set; }
    public bool AllowCors { get; set; }
    public int MaxBodyBytes { get; set; } = 1024 * 1024;
    public int MaxWebSocketFrameBytes { get; set; } = 1024 * 1024;
    public int MaxConcurrentRequests { get; set; } = 128;
}

public interface IOneBotServer
{
    Task StartAsync(CancellationToken cancellationToken);
    Task StopAsync(CancellationToken cancellationToken);
}
```

职责：

- HTTP action、WebSocket action、WebSocket 事件、POST 事件上报均使用 ASP.NET Core Minimal API/Endpoint 路由；鉴权中间件与 action 分发必须可单测。
- 默认只绑定配置的地址；对外服务默认 loopback。访问 token 支持 `Authorization: Bearer`，兼容 query token 时必须警告其进入访问日志的风险；比较使用固定时间/常量时间语义。
- 无默认 CORS；需要跨域时列白名单。错误响应不含异常栈、内部路径或票据。
- 有界请求体、WebSocket frame、队列与并发；背压策略和错误码写入文档。慢客户端不能阻塞 SSO 接收循环。
- 管理 IPC 默认仅 loopback 或 Unix domain socket，必须 token 认证；Unix socket 文件权限 0600，禁止把管理 token 放进命令行/公开日志。
- Host 是安全策略执行者，Transport 只负责传递 `RemoteResourceRequest` 等受限指令，不直接信任用户 URL。

## 8. Host：组合根、持久化与安全执行

建议路径：

```text
src/QQBot.Host/
  HostOptions.cs
  AddQQBotHost.cs
  Services/BotHostedService.cs
  Services/EventStream.cs
  Persistence/SqliteConnectionFactory.cs
  Persistence/Migrations/
  Persistence/MessageIdStore.cs
  Persistence/SessionRepository.cs
  Security/SecretStore.cs
  Security/ResourceService.cs
  Security/DownloadPolicy.cs
  Resources/TemporaryResourceCleanup.cs
  Diagnostics/Redaction/
```

```csharp
public sealed class HostOptions
{
    public required string DataDirectory { get; set; }
    public string? ListenAddress { get; set; }
    public string? ManagementSocketPath { get; set; }
    public required string ManagementToken { get; set; }
    public int MaxDownloadBytes { get; set; } = 25 * 1024 * 1024;
    public int MaxImagePixels { get; set; } = 64 * 1024 * 1024;
    public long MaxResourceCacheBytes { get; set; } = 512L * 1024 * 1024;
    public TimeSpan TemporaryResourceRetention { get; set; } = TimeSpan.FromHours(24);
}

public static class HostServiceCollectionExtensions
{
    public static IServiceCollection AddQQBotHost(
        this IServiceCollection services, HostOptions options, IConfiguration configuration);
}
```

Host owner 的硬性责任：

1. **目录与数据库**：创建 `data/`、`resources/`、`tmp/`、`logs/`；限制权限；SQLite `journal_mode=WAL`、外键、busy_timeout；迁移版本化且可回滚测试。上游二进制缓存只作一次性导入参考，不作为新 schema。
2. **秘密与设备身份**：实现 `ISecretStore`、`IDeviceIdentityStore`、`ISessionRepository`；禁止配置/数据库普通列保存明文票据。
3. **SSRF/下载**：对不可信远程资源解析全部 A/AAAA 地址并拒绝 loopback、私网、链路本地、组播、未指定、云元数据地址；防 DNS rebinding（连接时复核）；逐跳重定向复核；默认 HTTPS、禁止降级；限制端口、并发、总字节、超时；Cookie 不跨域；流式写临时文件后校验大小/类型再原子发布。QQ SSO/Highway 的协议端点属于另一条显式配置/允许列表边界，不能与用户可控下载 URL 混用。
4. **消息 ID**：`MessageId` 到协议 seq/random/peer/server ID 的映射持久化；重复 action 的 idempotency key 有唯一约束和结果表。
5. **生命周期**：单实例锁、启动恢复、断线指数退避+抖动、取消传播、优雅停机；不要把 UI 的 15 分钟 UWP trigger 当作跨平台保证。
6. **诊断**：结构化日志、敏感字段 redaction、原始报文默认关闭、日志轮转、脱敏诊断包；禁止上传整个 data 目录。

## 9. Desktop：Avalonia UI 与平台适配

建议路径：

```text
src/QQBot.Desktop/
  App.axaml / App.axaml.cs
  Program.cs
  ViewModels/
  Views/
  Services/AvaloniaDispatcher.cs
  Services/StorageProviderService.cs
  Services/ClipboardService.cs
  Services/NotificationService.cs
```

边界：

- ViewModel 只依赖 Core DTO、Sdk 和 `IAsyncEnumerable<BotEvent>`；不依赖 `RealQQService`、SQLite、`StorageFile`。
- 所有 ViewModel 集合变更通过 `Dispatcher.UIThread`；事件订阅使用 `IAsyncDisposable` 在页面/窗口关闭时取消。
- 草稿是持久化状态，包含文本、回复、提及与资源 ID 列表；离开页面不得丢附件。删除会话需确认并区分“移除列表”和“删除历史/草稿”。
- 文件选择、剪贴板、拖放、通知、打开下载均为 Desktop 适配；导入资源时复制到 Host 资源库，不把本机绝对路径存进领域消息。
- 图片有下载/解码尺寸限制；失败保留重试状态，不能把超大响应一次性读入内存。
- UI owner 负责“分享发送中禁止返回/关闭”、逐目标状态和失败重试，避免重复发送。

## 10. Cli：可脚本化与常驻

建议路径：`src/QQBot.Cli/Program.cs`、`Commands/`、`CliHostBuilder.cs`、`ExitCodes.cs`。

```csharp
public interface ICliCommand
{
    string Name { get; }
    Task<int> InvokeAsync(string[] args, CancellationToken cancellationToken);
}

public static class ExitCodes
{
    public const int Success = 0;
    public const int InvalidArguments = 2;
    public const int NotAuthenticated = 3;
    public const int RemoteFailure = 4;
    public const int Cancelled = 130;
}
```

- 至少覆盖：`run`（常驻 OneBot）、`login qr`、`status`、`logout`、`doctor`、`db migrate`、`diag export`。
- 配置优先级：命令行 > 环境变量 > 配置文件 > 默认；秘密只能从环境/安全文件/交互输入获取，不出现在进程列表。
- Ctrl+C/SIGTERM 传播取消并优雅关闭；`doctor` 不打印 token、票据或完整路径列表；所有失败给稳定非零退出码。
- CLI 不引用 Avalonia；可以引用 Host 组合根，但不复制 Host 初始化逻辑。

## 11. Sdk：类型化外部客户端

建议路径：`src/QQBot.Sdk/IQQBotClient.cs`、`IManagementClient.cs`、`QQBotClient.cs`、`ManagementClient.cs`、`ServiceCollectionExtensions.cs`。

```csharp
public interface IQQBotClient
{
    Task<OneBotActionResponse> InvokeAsync(
        string action, object? parameters = null, CancellationToken cancellationToken = default);

    Task<OneBotActionResponse<LoginInfoResult>> GetLoginInfoAsync(CancellationToken cancellationToken);
    Task<OneBotActionResponse<SendMessageResult>> SendPrivateMessageAsync(
        string userId, object message, CancellationToken cancellationToken);
    Task<OneBotActionResponse<SendMessageResult>> SendGroupMessageAsync(
        string groupId, object message, CancellationToken cancellationToken);
    Task<OneBotActionResponse<MessageInfoResult>> GetMessageAsync(
        string messageId, CancellationToken cancellationToken);
}

public interface IManagementClient
{
    Task<HostStatus> GetStatusAsync(CancellationToken cancellationToken);
    Task<DiagnosticSummary> GetDiagnosticsAsync(CancellationToken cancellationToken);
}

public sealed record LoginInfoResult(string UserId, string Nickname);
public sealed record MessageInfoResult(string MessageId, string Message, bool IsGroup);
public sealed record HostStatus(bool IsRunning, bool IsOnline, string? AccountId, long QueuedEvents);
public sealed record DiagnosticSummary(string Version, DateTimeOffset StartedAt, long ReceivedMessages, long SentMessages);
```

- SDK 通过 DI 注入 `HttpClient`、base address 与 token；timeout、重试仅限幂等 GET，发送 action 不自动重试，除非调用方提供同一 idempotency key。
- SDK 的 OneBot 映射复用 `QQBot.OneBot`，不实现第二套 action 名称或 JSON 规范。
- 管理客户端只连接 loopback/Unix socket，token 不序列化到公共诊断。

## 12. 文件所有权与避免冲突

| Owner | 可创建/修改的路径 | 只可读取/引用 |
| --- | --- | --- |
| Lead / 集成负责人 | `*.sln`、`*.slnx`、`Directory.Build.*`、`Directory.Packages.props`、根 README、CI 集成 | 各模块目录，但合并前 review 全部 diff |
| Core owner | `src/QQBot.Core/**`、`tests/QQBot.Core.Tests/**` | Native/Protocol/OneBot 公共接口 |
| Native owner | `src/QQBot.Native/**`、`tests/QQBot.Native.Tests/**`、原生构建子目录（以分工为准） | Core ABI 契约 |
| Protocol owner | `src/QQBot.Protocol/**`、`tests/QQBot.Protocol.Tests/**` | Core/Native 公共接口 |
| OneBot owner | `src/QQBot.OneBot/**`、`tests/QQBot.OneBot.Tests/**`、OneBot 规范测试数据 | Core 公共接口 |
| Transport owner | `src/QQBot.Transport/**`、`tests/QQBot.Transport.Tests/**` | Core/OneBot 公共接口 |
| Host owner | `src/QQBot.Host/**`、`tests/QQBot.Host.Tests/**`、`src/QQBot.Host/Persistence/Migrations/**` | 所有下层公共接口 |
| Desktop owner | `src/QQBot.Desktop/**`、`tests/QQBot.Desktop.Tests/**` | Core/Host/Sdk 公共接口 |
| Cli owner | `src/QQBot.Cli/**`、`tests/QQBot.Cli.Tests/**` | Core/Host/Sdk 公共接口 |
| Sdk owner | `src/QQBot.Sdk/**`、`tests/QQBot.Sdk.Tests/**` | Core/OneBot 公共接口 |
| 审查/文档 owner | `docs/QQWP-PLATFORM-AUDIT.md`、`docs/MODULE-CONTRACTS.md` | 上游与所有模块 |

冲突规则：

1. 不得修改 `.upstream/QQWP/**`；它是固定审查/移植基线。
2. 不得修改其他 owner 的目录；需要新接口时先向 owner 发消息，由接口 owner 在一个提交中改契约与实现。
3. 共享 DTO 只在 Core；禁止 Protocol/OneBot/Transport 各自定义 `Message`、`Account`、`SendResult`。
4. 共享 JSON 形状只在 OneBot；Transport 不手工拼 action/event JSON。
5. 共享安全策略只在 Host；Transport/Sdk/Desktop 不另写 SSRF 白名单或下载限制。
6. 需要跨模块接口变更时，附兼容性说明、受影响调用点和测试；不得先改调用方再留编译错误。
7. 集成负责人审阅最终 diff，并运行 CI 构建/测试；本机不执行构建。

## 13. 接口验收清单

- [ ] Core 程序集依赖仅 BCL，无 UI/Web/Storage/原生/协议引用。
- [ ] Core DTO 可序列化、不可变、线程安全，包含版本/时间/ID/错误码。
- [ ] Protocol 离线 fake connection 测试覆盖登录恢复、心跳、重连、重复消息、撤回、取消。
- [ ] Native 三 RID 已知向量、错误 ABI、超大输入与加载失败测试。
- [ ] OneBot action/event 黄金 JSON、CQ 码往返、未知 action、大整数 ID、错误映射测试。
- [ ] Transport 鉴权、请求体/frame 上限、限流、WebSocket 背压、无 CORS 默认测试。
- [ ] Host SSRF（IPv4/IPv6/DNS rebinding/重定向）、大小/像素/磁盘配额、秘密存储、SQLite 迁移测试。
- [ ] 消息 ID 与幂等持久化，进程重启后可撤回/查询/去重。
- [ ] Desktop 草稿带图往返、乱序事件、页面释放订阅、下载打开确认。
- [ ] Cli SIGINT/SIGTERM、退出码、秘密不出现在参数/日志。
- [ ] `dotnet build` 与 `dotnet test` 在 CI 零 warning；本机未执行。
