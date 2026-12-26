# QQBot.Protocol

平台无关协议层，目标 `net10.0`，启用 nullable 与 warnings-as-errors。
只依赖 BCL，并引用 `QQBot.Core` 契约与 `QQBot.Native` 门面；不使用 UWP、UI 或第三方包。

## 已完成

- `Wire/BinaryWire.cs`：Byte/TLV、protobuf、JCE 编解码与请求包装，字段及字节序保持上游算法。
- `Messaging/ProtocolMessageParser.cs`：消息头、文字/表情、图片、文件、卡片、引用与 @ 解析。
  Windows.Data.Json 已替换为 System.Text.Json；名称、标题、历史由调用方委托提供。
- `Messaging/MessageImages.cs`：legacy/NT 图片配对、候选 URL 生成、去重与优先级排序。
- `Messaging/FaceCodec.cs`、`Faces.cs`：经典/扩展表情编码、查找、CQ 可读 token。
  不保留 `ms-appx` 图片资源绑定，图片素材由 Host/UI 决定。
- `Sync/MessageTimeline.cs`：按时间和 sequence 稳定插入、群/私聊去重、pending echo 移动、图片升级。
- `Sync/GroupDirectory.cs`：群文件请求、分页、服务端顺序、容量文本。
- `Sync/ConversationSync.cs`、`PreferenceProbe.cs`：未读、免打扰/群助手规则、置顶/免打扰推送、脱敏偏好比较。
- `Messaging/ImageUrl.cs`、`ImageAddress.cs`：rkey 更新、查询参数清理、缓存 key、URL 形态验证。
- `Network/SsoPacketCodec.cs`、`SsoTransport.cs`：TcpClient/NetworkStream SSO 帧、TEA 模式、
  sequence+command 匹配、zlib 输出上限、有界 pending、单接收循环、30 秒心跳与取消。
- `Network/NativeQqCrypto.cs`：Native 门面适配；进程级 SemaphoreSlim 保守串行化 ECDH/signer，
  不声称原生全局 RNG 可重入。
- `Login/WtLoginClient.cs`：HttpClient/System.Text.Json 握手、二维码轮询、TLV 票据解析、
  A1 刷新与 StatSvc.register；登录/扫码取消和过期均为明确结果。
- `Login/QrLoginSession.cs`：平台无关 PNG/过期/状态 challenge，终端失败抛
  `SessionExpiredException`/`LoginFailedException`；踢线推送抛 `QqSessionExpiredException`。
- `Login/SecureTicketStore.cs`：版本化票据仅经 `ISecureCredentialStore` 持久化；
  device GUID 经 `IDeviceMaterialStore`，不写 ApplicationData。
- `Media/SafeHttpDownloader.cs`：HTTPS/public-IP/允许主机/大小限制、禁 Cookie、禁重定向，
  自定义 ConnectCallback 固定已验证 DNS 结果，避免再次解析造成 rebinding 窗口。
- `Media/HighwayClient.cs`：100 MiB 有界流式上传、64/128 KiB 分块、ticket 滚动、尾包校验、
  有限重试；部分确认后的失败抛 `HighwayUploadUnknownException`，明确不是 exactly-once。
- `Media/ImageLoader.cs`：25 MiB 有界读取与格式/尺寸检查；WebP/缩放由宿主 `IImageProcessor` 注入。

## 有意未完成

- `RealQQService.MediaUrls.cs` 的网络部分：OIDB/SSO 请求、在线状态、缓存并发与图片下载不属于纯逻辑，
  且上游可能携带凭据；后续由 Host 的安全资源服务实现。本批只保留无 I/O 的 URL 变换。
- Qzone 与经典协议真实服务端联调未实现；本层不包含完整 `IQQProtocol` 组合根。
- 上游 `HighwayClient.cs` 只有上传，没有可移植的下载命令；下载边界实现为安全 HTTP 媒体下载，
  不伪造 Highway 下载协议。
- `FaceRoam.cs`、`RealQQService.Cache.cs` 文件缓存、图片缓存序列化：不在首批指定文件集合内。
- `ChatWindow`：包含 UI 日期分隔/翻页状态，未作为纯协议模型移植；时间线算法已独立移植。
- `ProtocolMessage`/`ProtocolMessageImage` 是协议 DTO，不是 Core 模型；Core 事件适配在下一批进行。

## 安全边界

`ImageAddress.IsValidUrl` 仍仅是字符串/URI 形态检查，不代表下载许可；网络下载必须使用
`SafeHttpDownloader`。下载器不实现证书校验回调、不发送 QQ Cookie、不跟随重定向。
所有测试均为离线测试，不包含真实 QQ 登录或服务端验证；真机仍需验证握手字段、票据刷新、
StatSvc.register、心跳/踢线、Highway 端点与重试语义。

## 离线测试覆盖

`tests/QQBot.Protocol.Tests/Network/` 覆盖 SSO 封包字段/加密模式/长度校验/zlib 上限、
原子 sequence、扫码确认/过期/取消状态机、完整票据恢复、踢线原因解析、HTTP/SSRF/重定向/
大小/取消、Highway 端点字节序与预取消，以及 PNG 尺寸读取。测试使用 fake crypto/HTTP/
credential store，不加载原生库、不打开 QQ 连接；本次未在本机编译或运行。
