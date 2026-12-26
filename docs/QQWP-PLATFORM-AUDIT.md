# QQWP 平台依赖与安全审查

## 范围、基线与结论

- Timeline：`tree-c885efd4b00cfcdf`；任务：`init`、`audit`。
- 审查基线：`/root/workspace/QQBot/.upstream/QQWP`，Git HEAD `efb4b78fb1b1b3ff2b0f50d4a82a56d3e46b33fa`。
- 覆盖：`src/QQWP` 全部 **66 个 C# 文件（19,959 行）**，以及 `tools/ProtocolTests.cs` 和 7 个 PowerShell 脚本；结合项目文件、UWP 清单和上游说明交叉核对。
- 方法：只读 `glob` / `grep` / `read`，未修改上游，未编译，未运行上游脚本或测试。下文的“发现”是静态审查结果，不声称已经在运行时复现。
- 新项目约束：`net10.0`、Avalonia `12.2.2`、SQLite `11.0.1`、warnings-as-errors；见 [Directory.Build.props](/root/workspace/QQBot/Directory.Build.props#L1-L20) 与 [Directory.Packages.props](/root/workspace/QQBot/Directory.Packages.props#L1-L20)。

**结论：不能把 UWP 外壳和 `RealQQService` 直接当作跨平台核心。** 可移植性较好的是 BinaryWire、Face、GroupDirectory、MessageTimeline、ConversationSync、PreferenceProbe、解析与构建报文的大部分算法；强耦合集中在 UWP 调度、Storage、图片解码、应用生命周期、模型通知和本机路径。新端应只移植协议语义，在 Core 边界重新定义凭据、资源、日志、事件和传输契约。

## 1. 完整 Windows / 平台 API 依赖清单

以下“替代”是新项目建议，不是声称存在完全等价 API。

| 上游 API / 依赖 | 位置与证据 | 用途 | 跨平台替代 / 处理 |
| --- | --- | --- | --- |
| `Windows.ApplicationModel.Core.CoreApplication`、`CoreDispatcher`、`CoreDispatcherPriority`、`Windows.UI.Core` | [RealQQService.cs:1373–1409](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.cs#L1373-L1409)、[App.xaml.cs:127–138](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/App.xaml.cs#L127-L138)、MainPage/ChatPage | 强制事件和模型变更回到 UI；后台无 View 时直接执行 | Core 发布不可变快照事件；Desktop 的 Avalonia `Dispatcher.UIThread` 适配；Cli 无 UI。禁止 Protocol 直接引用 UI 线程 |
| `Windows.UI.Xaml.Application/Window/Frame/Page/Controls/Navigation` | 全部 Views、App、Common UI 文件 | 页面、导航、弹窗、数据绑定 | Avalonia 窗口、`Frame`/导航服务、ViewLocator、MVVM；不要移植 XAML 代码后置逻辑 |
| `Windows.UI.Xaml.DependencyProperty`、`DependencyObject`、`Image`、`BitmapImage` | [RemoteImage.cs:185–218](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/RemoteImage.cs#L185-L218)、[FaceText.cs:24](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/FaceText.cs#L24) | 附加属性、缩略图缓存、图片控件 | Avalonia `StyledProperty` / view-model；图片字节解码下沉到 Native 或 SkiaSharp 适配 |
| `Windows.Graphics.Imaging.BitmapDecoder/BitmapEncoder/BitmapTransform`、`InMemoryRandomAccessStream`、`DataReader/DataWriter` | [HighwayClient.cs:89–166](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/HighwayClient.cs#L89-L166)、[RemoteImage.cs:50–78](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/RemoteImage.cs#L50-L78) | 图片读取、缩放、JPEG 重编码、WebP 转 PNG | `System.IO.Stream` + SkiaSharp/ImageSharp；保留尺寸、格式、EXIF、像素上限测试 |
| `Windows.Storage.ApplicationData.Current.LocalFolder/LocalSettings` | 见第 2 节逐文件清单 | 应用私有目录、设置字典 | Core `IPathProvider`/`ISettingsStore`；Host 目录由配置指定；键值设置用 JSON/SQLite；权限 0700/0600 |
| `Windows.Storage.StorageFile/StorageFolder/FileIO/PathIO` | Cache、Session、Stickers、Prefs、Log、UiHelpers、Highway、Qzone、PictureLibrary | 文件读取、写入、复制、改名、目录枚举 | `System.IO` / `System.IO.Compression`；统一 `IBlobStore`、原子替换、文件大小限制；不把 `StorageFile` 暴露到领域接口 |
| `ms-appdata:///local/...`、`ms-appx:///Assets/...` | [ImageDiskCache.cs:72–95](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/ImageDiskCache.cs#L72-L95)、[PictureLibrary.cs:13–46](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/PictureLibrary.cs#L13-L46)、[Faces.cs:16](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/Faces.cs#L16) | 本机缓存 URI、内置表情 URI | 逻辑 `ResourceId` + `IResourceResolver`；Desktop 仅把已授权目录映射成 `avares://` 或本地文件 URI；禁止协议层识别 URI scheme |
| `Windows.Storage.Pickers.FileOpenPicker/FileSavePicker` | [UiHelpers.cs:45–82](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/UiHelpers.cs#L45-L82)、ImageViewer、ChatPage、GroupDetailPage | 文件选择与另存 | Avalonia `FilePickerOpenOptions` / `FilePickerSaveOptions` / StorageProvider；Desktop 适配，Core 不知道 Picker |
| `Windows.Storage.KnownFolders.PicturesLibrary` | [PictureLibrary.cs:52–70](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/PictureLibrary.cs#L52-L70) | 保存到系统图片库 | 用户选择目录；桌面端 `StorageProvider`；移动端由 Host 声明的资源根目录保存 |
| `Windows.Security.Cryptography.DataProtectionProvider` | [RealQQService.cs:766–813](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.cs#L766-L813) | 登录凭据保护/解密 | 平台 `ISecretStore`：Windows DPAPI/凭据管理器、macOS Keychain、Linux Secret Service；无密钥环时使用显式 passphrase + AEAD 和严格权限，不静默降级明文 |
| `Windows.Security.Cryptography.CryptographicBuffer` | NativeCrypto、Cache、PictureLibrary | 随机数、字节缓冲转换、SHA-256 | `RandomNumberGenerator`、`SHA256`、`Convert.ToHexString`；密钥用 `CryptographicOperations.ZeroMemory` |
| `Windows.Security.Cryptography.Core.HashAlgorithmProvider/HashAlgorithmNames` | [PictureLibrary.cs:35–38](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/PictureLibrary.cs#L35-L38) | 收藏表情文件名哈希 | `System.Security.Cryptography.SHA256.HashData` |
| `Windows.Data.Json.JsonObject/IJsonValue` | [WtLoginClient.cs:115–120](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/WtLoginClient.cs#L115-L120)、[RealQQService.MessageParser.cs:379–449](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.MessageParser.cs#L379-L449) | 握手公钥、消息卡片 JSON | `System.Text.Json`；字段缺失/类型错误返回领域错误，不使用 `Windows.Data.Json` |
| `Windows.Web.Http.HttpClient/HttpBaseProtocolFilter/HttpCache*` | [WtLoginClient.cs:104–113](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/WtLoginClient.cs#L104-L113) | 获取 ECDH 公钥，禁止缓存 | .NET `HttpClient`/`SocketsHttpHandler`；连接由 Transport/Host 统一管理，保留 TLS 证书校验 |
| `Windows.Networking.HostName`、`Windows.Networking.Sockets.StreamSocket`、`Windows.Storage.Streams` | [SsoTransport.cs:79–90](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/SsoTransport.cs#L79-L90)、[HighwayClient.cs:272–282](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/HighwayClient.cs#L272-L282) | SSO 与 Highway 原始 TCP | Core `ITcpConnection` 抽象；.NET `TcpClient`/`NetworkStream`；保留 TEA/ECDH 协议语义，增加连接/帧/超时/取消测试 |
| `Windows.ApplicationModel.Activation`、`LaunchActivatedEventArgs`、`ToastNotificationActivatedEventArgs`、`ShareTargetActivatedEventArgs` | [App.xaml.cs:158–194](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/App.xaml.cs#L158-L194) | UWP 启动、Toast、ShareTarget 激活 | CLI 参数/环境变量；Desktop 打开文件/分享动作；Toast 是可选 Desktop 能力 |
| `Windows.ApplicationModel.DataTransfer`、`Windows.Data.Html` | ChatPage、ShareTargetPage、UiHelpers | 剪贴板、拖放、系统分享 HTML | Avalonia Clipboard + 文件拖放；Core 只接收字节/文本/资源 ID；HTML 必须清洗 |
| `Windows.ApplicationModel.ExtendedExecution.ExtendedExecutionSession` | [App.xaml.cs:77–103](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/App.xaml.cs#L77-L103) | 前台会话延长后台执行 | `IHostedService` + 前台/后台策略；桌面常驻托盘服务；不能依赖移动 OS 一定允许后台 |
| `Windows.ApplicationModel.Background.BackgroundTaskBuilder/TimeTrigger/SystemCondition`、`BackgroundAccessStatus` | [App.Background.cs:19–59](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/App.Background.cs#L19-L59) | 每 15 分钟同步、取消与 deferral | Host 定时 `BackgroundService`；进程生命周期、取消令牌、单实例锁、重连退避由 Host 管理 |
| `Windows.Foundation.Metadata.ApiInformation` | [App.Background.cs:19](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/App.Background.cs#L19) | UWP API contract 能力检测 | 运行时 OS/feature service；编译目标已统一，不需要 UniversalApiContract |
| `Windows.UI.Notifications`、`Windows.Data.Xml.Dom` | Notifications、App、ChatPage | 磁贴、徽标、Toast | `INotificationSink`；Desktop 系统通知适配，默认关闭；OneBot 事件不受 UI 通知影响 |
| `Windows.System.Launcher`、`VirtualKey`、`SystemNavigationManager` | ChatPage:1064、GroupDetailPage:487、ImageViewer、App:206、各 Views | 打开下载文件、键盘/返回键 | Desktop `ILauncher` + 安全打开确认；Core/OneBot 不执行本机可执行文件 |
| `Windows.Globalization.Collation`、`Windows.UI.Colors`、`RequestedTheme` | AlphabetHelper、AvatarConverters、ThemeSettings | 中文拼音分组、颜色/主题 | Core 接收排序键；Avalonia 主题/本地化；不能依赖 Windows Collation |
| `DllImport("qqwp_native.dll", Cdecl)` ×10 | [NativeCrypto.cs:15–52](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/NativeCrypto.cs#L15-L52) | MD5/TEA/ECDH/energy/signer/WebP ABI | Native 加载器按 RID 选择 `qqwp_native.dll` / `libqqwp_native.so` / `libqqwp_native.dylib`；校验架构和符号；协议只依赖 `INativeCrypto` |
| UWP 项目、AppContainer、Windows XAML targets、VCLibs、.NET Native | [QQWP.csproj:8–20](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/QQWP.csproj#L8-L20)、[34–80](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/QQWP.csproj#L34-L80) | 构建/打包/运行 | 新 SDK 风格模块项目；原生 RID 资产；CI 构建，发布物哈希与签名 |
| UWP manifest 身份、ShareTarget、internetClient、picturesLibrary | [Package.appxmanifest:8–61](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Package.appxmanifest#L8-L61) | 应用身份、权限、分享入口 | 不复用 appxmanifest；新身份/权限模型；服务端监听地址、文件访问、IPC 全部显式配置 |

### 按文件组的实际耦合分布

- **App（2 文件）**：`App.xaml.cs` 是 UI/生命周期/后台执行/崩溃日志组合根；`App.Background.cs` 依赖 UWP 注册与取消。必须拆成 Host 生命周期服务与 Desktop 激活适配。
- **Models（3 文件）**：无直接 `Windows.*` using，但通过 `INotifyPropertyChanged`、`ObservableCollection`、本地时间格式化、显示文案、`FileLocalPath`、`ImageOwner` 自引用与 URI 与 UI/存储耦合；不能作为跨进程 DTO 原样复用。
- **Services/IQQService.cs（1 文件）**：协议门面含 `StorageFile`，事件文档承诺 UI 线程；这是跨平台前必须替换的接口。
- **Protocol（23 文件）**：纯算法集中在 `BinaryWire`、`FaceCodec`、`FaceRoam`、`GroupDirectory`、`MessageTimeline`、`ConversationSync`、`PreferenceProbe`、`RealQQService.Images/MediaUrls/MessageParser` 的大部分；平台耦合集中在 `NativeCrypto`、`SsoTransport`、`HighwayClient`、`WtLoginClient`、`QzoneClient`、`RealQQService.cs/Cache/Conversations/Send/Receive/History/Stickers`。
- **Common（20 文件）**：`AlphabetHelper`、`FaceText`、`AvatarConverters`、`Converters`、`PageHeader`、`ThemeSettings`、`Notifications` 属于 UI；`RemoteImage`、`UiHelpers`、`PictureLibrary`、`ImageDiskCache`、`ImageDownloads` 同时跨 UI、网络、Storage、原生解码；`AppLog`、`Observable`、`WeightedCache`、`Grouping`、`TimeFormat`、`ImageAddress`、`Faces`、`PictureFormat` 较易拆出纯逻辑。
- **Views（15 文件）**：全部为 UWP 页面，不可直接移植；只保留用户流程、发送限制和可测试状态机。清单见第 6 节。
- **Properties/AssemblyInfo.cs**：UWP 程序集元数据，重建项目即可。

## 2. 凭据、文件、配置、缓存、日志逐项盘点

| 数据/文件 | 写入与读取 | 当前保护 | 迁移要求 |
| --- | --- | --- | --- |
| `session.dat` / `.tmp` | [RealQQService.cs:722–948](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.cs#L722-L948) | 明文二进制序列化 TGT/D2/D2Key/WtKey/Ksid/SessionId/Skey/Pskeys/EncryptedA1/A1Key/TgtKey/NoPicSig，再用 `DataProtectionProvider("LOCAL=user")` 保护；临时文件+改名 | 新 `ISessionRepository` + `ISecretStore`；版本化 AEAD 信封；限制读取大小；日志绝不记录秘密 |
| `device.bin` / `.tmp` | [NativeCrypto.cs:242–384](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/NativeCrypto.cs#L242-L384) | **16 字节 GUID 明文**；同时备份到 LocalSettings `DeviceGuidHex` | 设备身份独立目录/命名空间，限制权限；跨平台迁移/导出需显式决定；损坏时不要静默覆盖 |
| `cache_<uin>.bin` / `.tmp` | [RealQQService.Cache.cs:48–390](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Cache.cs#L48-L390) | **未加密**；包含同步 Cookie、会话标题、消息正文、发送者、远端图片 URL/MD5/索引、文件 ID/本机路径 | SQLite 存储结构化数据；凭据仍进 SecretStore；缓存设置加密/保留期/清理；提供导出前敏感数据检查 |
| `prefs_<uin>.txt` / `.tmp` | [RealQQService.Conversations.cs:515–576](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Conversations.cs#L515-L576) | **未加密**；置顶、免打扰、群助手与掩码规则 | SQLite 配置表或版本化 JSON；原子事务；按账号隔离 |
| `stickers.txt` / `.tmp` | [RealQQService.Stickers.cs:53–80](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Stickers.cs#L53-L80) | **未加密** URI 列表；进程内缓存 | 资源 ID 列表进 SQLite；删除收藏同步删除无引用资源 |
| `imgcache/<sha-prefix>.<ext>` | [ImageDiskCache.cs:59–98](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/ImageDiskCache.cs#L59-L98) | 未加密；文件名取规范化 URL 的 SHA-256 前 16 字节 hex | 内容寻址资源库；校验哈希、字节/数量上限；URL 中 token 不进日志 |
| `outbox/` | [UiHelpers.cs:86–92](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/UiHelpers.cs#L86-L92)、[134–189](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/UiHelpers.cs#L134-L189) | 未加密；粘贴/拖放/分享复制文件；`RemoteImage` 清理不覆盖 | Host 临时资源区，TTL/启动清理/配额；发送完成与失败均可回收 |
| `stickers/<sha256>.<ext>` | [PictureLibrary.cs:28–49](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/PictureLibrary.cs#L28-L49) | 未加密图片内容 | 资源库 + 元数据表；与收藏列表分开 |
| `downloads/` | [RealQQService.cs:1905–1965](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.cs#L1905-L1965)、[Send.cs:695–703](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Send.cs#L695-L703) | 未加密下载与发送副本；文件名仅替换非法字符 | Host 下载服务生成内部 ID；路径由服务端管理；配额/清理/禁止自动执行 |
| `KnownFolders.PicturesLibrary/QQWP` | [PictureLibrary.cs:52–70](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/PictureLibrary.cs#L52-L70) | 用户图片库；写入失败会删除半成品 | 用户授权目录；避免应用启动即要求广泛权限 |
| `qqwp.log` | [AppLog.cs:12–170](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/AppLog.cs#L12-L170) | 未结构化、未脱敏；128 KiB 上限/保留尾 80 KiB | `ILogger` 分类、级别、轮转、结构化字段、敏感字段过滤器；限制目录与导出权限 |
| `crash.log` | [App.xaml.cs:145–155](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/App.xaml.cs#L145-L155) | 异常全文+StackTrace；覆盖旧报告 | 脱敏崩溃报告；限制文件；提供用户主动导出 |
| LocalSettings | App.Background、NativeCrypto、ThemeSettings、MainPage、ChatPage.Faces | 无通用加密；备份 GUID 为 hex | `ISettingsStore` 版本化 schema；秘密禁止进入普通设置 |

## 3. 安全与可靠性风险（按优先级）

### 高

1. **未认证/无应用层 TLS 的经典 SSO 通道**：主机固定为 `msfwifi.3g.qq.com:8080`，直接 `StreamSocket`，报文由 TEA/ECDH 保护，但没有标准 TLS 身份校验，见 [SsoTransport.cs:37–38](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/SsoTransport.cs#L37-L38)、[79–90](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/SsoTransport.cs#L79-L90)、[251–264](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/SsoTransport.cs#L251-L264)。这不是“把 `HttpClient` 打开 TLS”即可修复的协议问题；需明确威胁模型：出口信任、DNS/中间人、设备凭据泄露。至少记录协议风险、禁止抓包内容默认诊断、默认不导出原始报文，并评估可验证服务端身份。
2. **服务器可控 URL 下载 + Cookie 跟随，缺少目的地址策略**：群/私聊文件从协议响应构造 `http://` 或 `https://` 候选地址，并附 `FTN5K`/Cookie，见 [RealQQService.cs:1782–1812](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.cs#L1782-L1812)、[1872–1925](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.cs#L1872-L1925)。图片同样接受任意 http/https host，见 [ImageAddress.cs:8–18](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/ImageAddress.cs#L8-L18)。若服务端/链路被攻破，可诱导访问内网、本机服务或泄露 Cookie。新 Host 必须统一实施：DNS 解析后过滤 loopback/私网/链路本地/元数据地址，防 DNS rebinding，重定向逐跳复核，默认 HTTPS、禁止降级，限制端口/协议/目的域，Cookie 仅发给原域。
3. **应用数据目录包含可用登录凭据与私密消息副本**：虽然 session 有系统保护，`cache_<uin>.bin` 未加密保存同步 Cookie、消息与图片 URL；device GUID 明文且双份备份。备份、崩溃报告、支持包或导出整个应用目录可能泄露账号。必须文档化禁止上传目录，提供结构化脱敏导出，迁移时清理旧目录。
4. **下载文件由用户/服务器命名，存在危险内容处理面**：只替换 `Path.GetInvalidFileNameChars()`，保留服务器文件名；聊天和群页直接用 `Launcher.LaunchFileAsync` 打开，见 ChatPage:1064–1065、GroupDetailPage:487–488。新端默认存为内部资源 ID，不执行/不自动打开；需要打开时显示类型、来源、大小与确认。Linux/macOS 还需处理 `/`、保留名、Unicode/控制字符、超长名、大小写与符号链接。
5. **远程图片没有下载字节上限**：`ImageDownloads` 用 `ReadAsByteArrayAsync` 全量读入，仅 15 秒超时，见 [ImageDownloads.cs:155–181](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/ImageDownloads.cs#L155-L181)；`RemoteImage` 64 MiB 缓存上限是**写入后**清理，不能阻止单个超大响应占用内存。粘贴/分享路径也没有输入字节上限。Host 资源服务需流式计数上限、超时、并发与像素/解压炸弹限制。
6. **日志/异常可能暴露路径、票据长度、协议错误与完整崩溃栈**：`AppLog` 当前错误消息实际仅写异常类型，降低了泄漏面，但其他 `Debug.WriteLine`、Toast、服务端错误文本和 `crash.log` 仍可能含敏感信息。不要把请求 URL（含 token）、Cookie、session 字段、二维码加入结构化日志。

### 中

7. **解析器存在内存/边界压力面**：SSO 帧限制 1 MiB、Highway 响应限制 128 KiB、JCE 有深度/数量上限，是正向控制；但 `ByteReader.U8/U16/U32/U64` 不检查剩余长度，`ByteReader.Long` 将 `uint len` 转 int 可溢出，`JceReader` 多个 primitive 直接索引，`DeflateStream.CopyTo` 无输出上限，见 [BinaryWire.cs:96–143](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/BinaryWire.cs#L96-L143)、[399–490](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/BinaryWire.cs#L399-L490)、[RealQQService.MessageParser.cs:351–369](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.MessageParser.cs#L351-L369)。跨平台重构时统一加边界检查、checked 长度、总解压上限和 fuzz 测试。
8. **`cache_<uin>.bin` 是信任输入但校验不足**：版本/魔数/UIN 有检查，部分图片计数有上限，但其他字符串/集合计数与文件大小没有整体上限，异常被静默吞掉，见 Cache:68–281。迁移到 SQLite 可减少不可信二进制反序列化，仍需 schema 迁移与损坏恢复测试。
9. **大量异步操作吞异常**：登录恢复、缓存、重连、解析、UI 页面常见 `catch { }`；故障可表现为“无响应/空列表”，不适合无人值守服务。Core 需 typed error + 指标/日志，保留 cancellation 语义，不把业务失败伪装成功。
10. **发送重试可能重复发送**：文本最多两次 `MessageSvc.PbSendMsg`，首次网络失败后重连再发，见 [RealQQService.Send.cs:153–171](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Send.cs#L153-L171)；系统分享按多个目标顺序发送，失败后“重试”没有逐目标状态，见 ShareTargetPage:420–460。新端使用持久幂等键与逐目标结果；协议无法保证 exactly-once 时必须明确 at-least-once。
11. **定时轮询触发未观察任务**：`StartPollTimer` 每 5 秒 `_ = PollMessagesOnceAsync()` 并启动偏好刷新，见 [RealQQService.cs:465–469](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.cs#L465-L469)。跨平台 Host 需单飞、背压、取消和重连退避，不能依赖 UWP 进程被挂起。
12. **凭据在 byte[] 中长存且不清零**：`WtLoginClient` 字段、`SavedSessionData`、`SsoTransport` 票据、反序列化明文都无可销毁封装。.NET 无法保证清零，但应缩小副本、避免字符串化票据、及时释放并在可行处 `ZeroMemory`。
13. **原生 ABI 信任边界**：P/Invoke 输出长度依赖原生函数，WebP 有 64 MiB 像素缓冲上限，但 MD5/TEA/ECDH/energy/signer 输入输出主要靠调用方保证，见 [NativeCrypto.cs:17–128](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/NativeCrypto.cs#L17-L128)、[163–188](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/NativeCrypto.cs#L163-L188)。需要 ABI 测试、输入上限、库加载失败诊断与独立进程/沙箱策略评估。
14. **Qzone 依赖 Cookie 和宽松重定向**：`UseCookies=false` 但手工加入 skey/p_skey，`AllowAutoRedirect=true`，见 [QzoneClient.cs:64–127](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/QzoneClient.cs#L64-L127)。新 HTTP 客户端应禁止跨域携带凭据、逐跳检查，并设置响应大小限制。
15. **解析 HTML 用 Regex 且输出进入 UI**：Qzone 大量 Regex 解析远端 HTML，见 QzoneClient:20–58、802–833；不是通用 XML/HTML 解析器，遇到恶意/畸形页面可能误解析或高 CPU。限制响应大小/超时，纯文本渲染，避免 WebView 执行远端 HTML。

### 已知数据丢失/线程缺陷

16. **草稿不包含待发送图片**：`ChatDraft` 只存文本/回复/提及，`_pendingImages` 未序列化，离开页面会丢附件，见 ChatPage:170–182、Models.cs:27–33。
17. **分享发送失败重试会重复已成功目标**：没有逐目标持久状态，系统可能仍收到“完成”回调，见 ShareTargetPage:69–73、420–460。
18. **动态评论先清空输入再等待网络**：失败后草稿丢失且异常未捕获，见 [FeedDetailPage.xaml.cs:78–85](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/FeedDetailPage.xaml.cs#L78-L85)。
19. **模型线程安全不足**：`Observable.Set` 无锁/无线程归属，`ChatWindow` 集合未同步；服务用 `_lock` 内修改可变通知对象，再靠 Dispatcher 补救，见 [Observable.cs:7–22](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/Observable.cs#L7-L22)、[ChatWindow.cs:6–76](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Models/ChatWindow.cs#L6-L76)、RealQQService.cs:1373–1409。新 Core 应为不可变快照，UI 仅 Dispatcher 线程修改 ViewModel。
20. **日志策略导致诊断缺失**：`AppLog.Write` 第一行判断 `if (level != "E") return;`，所有 Info/Warn 都被丢弃，见 [AppLog.cs:23–39](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Common/AppLog.cs#L23-L39)。这不是“日志完整”，新端应支持分级并默认最小必要记录。
21. **删除会话无确认且连带删除草稿**：MainPage 点击后直接调用服务，服务会 `Account.Drafts.Remove(target.Key)`，见 MainPage:457–462、RealQQService.Conversations.cs:90–100。新 UI 必须区分移除列表、清历史、删草稿并二次确认。
22. **后台执行会话初始化竞态**：`_bgSession` 在 await 返回后才赋值，没有 in-flight gate；短时间多次 Resuming/Activated 可并行申请多个 ExtendedExecutionSession，先完成者可能失去引用，见 [App.xaml.cs:77–103](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/App.xaml.cs#L77-L103)、[207–227](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/App.xaml.cs#L207-L227)。新 Host 生命周期需单飞初始化并释放失败/被替换实例。

## 4. 工具脚本与构建链

| 脚本 | 平台依赖 | 安全/可靠性 | 替代 |
| --- | --- | --- | --- |
| [audit-api.ps1](/root/workspace/QQBot/.upstream/QQWP/tools/audit-api.ps1#L1-L22) | PowerShell 文本/正则 | 只读，无网络；只做文本匹配，不是编译/AST 证明 | Roslyn 语义检查或 CI 架构测试 |
| [build-native.ps1](/root/workspace/QQBot/.upstream/QQWP/tools/build-native.ps1#L1-L150) | Windows PowerShell、`%TEMP%`、VS2015/2017、UWP SDK、`vcvarsall`、`cmd /c`、MSVC、`/APPCONTAINER` | 首次下载 libwebp v1.4.0 ZIP，仅 TLS1.2，**无固定 commit/SHA256/签名校验**；下载后编译并执行 selftest | CMake/Ninja + GCC/Clang/MSVC；锁定版本+SHA256/签名；CI 分离 selftest 与发布构建 |
| [deploy-local.ps1](/root/workspace/QQBot/.upstream/QQWP/tools/deploy-local.ps1#L1-L19) | AppX、`Add-AppxPackage`、`shell:AppsFolder`、Windows PowerShell 5.1 | 强制停止同名进程、覆盖注册；**不校验包签名/证书/发布者/哈希**；固定 TEMP ZIP 名 | 显式 artifact 路径、签名/哈希/证书指纹校验、独立部署目录；平台包管理器 |
| [test-protocol.ps1](/root/workspace/QQBot/.upstream/QQWP/tools/test-protocol.ps1#L1-L13) | 默认 `C:\BT2017\...\csc.exe`、临时 `.exe` | 无网络，但直接执行本机编译器；平台耦合 | `dotnet test` xUnit；固定 SDK；确定性测试项目 |
| [gen-app-icons.ps1](/root/workspace/QQBot/.upstream/QQWP/tools/gen-app-icons.ps1#L1-L31) | PowerShell + `System.Drawing` | 无网络；读取仓库 App Store JPG，覆盖资产；商标/来源授权需注意 | SkiaSharp/ImageMagick；保留来源/许可，输出暂存目录 |
| [gen-assets.ps1](/root/workspace/QQBot/.upstream/QQWP/tools/gen-assets.ps1#L1-L84) | PowerShell + `System.Drawing` + Windows 字体 | 生成假二维码/假照片；字形随平台变化 | 固定开源字体 + SkiaSharp/Pillow |
| [gen-faces.ps1](/root/workspace/QQBot/.upstream/QQWP/tools/gen-faces.ps1#L1-L207) | PowerShell + `System.Drawing` + Windows 字体 | 生成近似表情，跨平台像素不一致 | 固定字体、黄金图对比或 SVG |

`tools/ProtocolTests.cs` 覆盖时间线/去重、历史窗口、表情、未读、偏好推送、URL、多图缓存和群文件解析；测试代码不直接调用 Windows API。运行器仍是 Windows-only，且未注入时钟，`DateTime.Today`/时区/午夜边界会使部分断言不稳定。没有覆盖真实登录、SSO/HTTP、后台、UI/Dispatcher、原生加密签名或 WebP 实际解码，不能把 491 组原生向量或这些纯逻辑测试当作全平台验证。

## 5. 跨平台迁移顺序与验收门禁

1. **冻结 Core DTO 与端口**：账号/会话/消息/资源/错误/事件全部平台无关；禁止 `Windows.*`、`StorageFile`、URI scheme、UI Dispatcher 和可变 ViewModel 进入 Core。
2. **Native ABI 先跑通**：Linux/macOS/Windows 三 RID，Cdecl 一致；加载器错误明确；MD5/TEA/ECDH/energy/signer/WebP 已知向量与往返测试。
3. **纯协议算法迁移**：BinaryWire、JCE/PB、消息解析、时间线、同步、群目录；增加畸形输入、取消、超时、重连与重复消息测试。
4. **Host 资源/秘密/日志边界**：session 平台保护、设备 GUID、SQLite schema、原子写、敏感导出、SSRF、下载配额、日志轮转。
5. **OneBot 与传输**：ASP.NET Core HTTP/WS/POST；管理 IPC 仅 loopback 或 Unix socket+token；事件背压、鉴权、frame/body 限制、CORS 与错误契约。
6. **Desktop/Cli/Sdk**：Avalonia 仅 View/ViewModel；CLI 常驻与诊断；Sdk 提供类型化客户端，不复制协议逻辑。
7. **最后才做功能对齐**：群文件、Qzone、收藏表情、系统分享/通知作为可选能力，不得阻塞核心收发。

验收至少包括：依赖方向架构测试、`dotnet build -warnaserror`、xUnit 纯逻辑与 API 契约测试、Three-RID 原生测试、无网络登录态测试、模拟 SSO/HTTP 集成测试、鉴权/SSRF/大小限制攻击用例、SQLite 损坏/迁移测试、Avalonia Dispatcher 冒烟、CLI 退出码与取消测试。本机编译按任务约束未执行，应交给 CI。

## 6. Views 文件覆盖索引

| 文件 | 平台/功能要点 |
| --- | --- |
| [AddFriendPage.xaml.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/AddFriendPage.xaml.cs) | XAML 导航、搜索、好友请求；async void 网络异常处理 |
| [ChatPage.xaml.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/ChatPage.xaml.cs) | 文本/图片/文件发送、草稿、剪贴板/拖放、Dispatcher、打开下载、图片菜单 |
| [ChatPage.Faces.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/ChatPage.Faces.cs) | XAML 表情面板、LocalSettings 最近表情、内置 URI |
| [ContactDetailPage.xaml.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/ContactDetailPage.xaml.cs) | 好友备注/置顶/免打扰/历史/删除；UI 服务调用 |
| [FeedDetailPage.xaml.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/FeedDetailPage.xaml.cs) | 动态点赞/评论/图片导航；评论草稿丢失风险 |
| [GroupDetailPage.xaml.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/GroupDetailPage.xaml.cs) | 群文件分页/下载/另存、群管理、本机文件打开 |
| [ImageViewerPage.xaml.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/ImageViewerPage.xaml.cs) | 大图、缓存、保存到图片库、键盘导航 |
| [LoginPage.xaml.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/LoginPage.xaml.cs) | QR PNG→BitmapImage、登录状态机、原生自检结果 |
| [MainPage.xaml.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/MainPage.xaml.cs) | 会话列表、分组、置顶/免打扰、DispatcherTimer、Toast 导航 |
| [MessageTemplateSelector.xaml.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/MessageTemplateSelector.xaml.cs) | XAML DataTemplateSelector |
| [PreferenceProbePage.xaml.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/PreferenceProbePage.xaml.cs) | 诊断采样、DispatcherTimer、协议探测 |
| [PublishPage.xaml.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/PublishPage.xaml.cs) | Qzone 图片选择与发布、ObservableCollection |
| [SearchPage.xaml.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/SearchPage.xaml.cs) | 搜索防抖、async void 异常风险、键盘事件 |
| [SettingsPage.xaml.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/SettingsPage.xaml.cs) | 后台同步、缓存、诊断日志、退出登录 |
| [ShareTargetPage.xaml.cs](/root/workspace/QQBot/.upstream/QQWP/src/QQWP/Views/ShareTargetPage.xaml.cs) | 系统分享、HTML/StorageItem/Bitmap、多目标发送与完成回调 |

---

审查限制：没有运行登录、抓包、模糊测试、原生符号验证或 UI 操作，因此不对协议当前可用性、服务端行为或漏洞可利用性作保证；所有安全结论均基于源代码路径与已读调用关系。
