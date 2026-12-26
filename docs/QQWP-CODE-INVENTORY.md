# QQWP 关键源码清单与移植处置

- Timeline：`tree-c885efd4b00cfcdf`；任务：`protocol`、`audit`。
- 基线：QQWP `efb4b78fb1b1b3ff2b0f50d4a82a56d3e46b33fa`。
- 行数由 `wc -l` 对上游文件统计；不是 IL 行数，不含自动生成/资源文件。
- 目标项目名称来自 [ARCHITECTURE-CONTRACT.md](ARCHITECTURE-CONTRACT.md)。**本清单不表示已移植，也不表示服务端已验证。**
- 处置语义：**原样复用**＝算法/格式可保留但需跨平台封装；**提取重构**＝只迁移纯逻辑并改 DTO/接口；**重写**＝平台或生命周期依赖必须替换；**仅参考**＝不进入核心；**不移植**＝UWP UI/系统集成。
- 详细证据、风险和 OneBot 缺口见 [QQWP-PROTOCOL-AUDIT.md](QQWP-PROTOCOL-AUDIT.md)。

## 1. 文档、接口和测试基线

| 文件（行数） | 职责 | 主要依赖 | 建议目标 | 处理方式 |
|---|---|---|---|---|
| [docs/protocol.md](../.upstream/QQWP/docs/protocol.md)（36） | 会话字段、同步/后台/图片语义、真机复测清单 | 上游实现、Lumia 950 观察 | `docs/`、Protocol 测试 | 提取字段长度/未知值/空值规则为测试；Windows 调度不移植 |
| [docs/CHANGELOG.md](../.upstream/QQWP/docs/CHANGELOG.md)（56） | 历史行为与修复记录 | README、历史版本 | `docs/` | 仅参考；缺陷史转回归用例，不复制“已接入”结论 |
| [docs/HANDOFF.md](../.upstream/QQWP/docs/HANDOFF.md)（175） | 早期交接、签名可移植性更正、稳定性修复 | 上游研究、Windows 工具链 | `docs/` | 仅参考；保留“待小号实测”和授权未确认警示 |
| [docs/api-inventory.md](../.upstream/QQWP/docs/api-inventory.md)（54） | 55 方法静态盘点、未覆盖接口、验收重点 | 静态文本匹配 | `docs/ACCEPTANCE.md` 输入 | 转能力矩阵和验收清单；明确静态匹配不是运行证据 |
| [docs/research-group-qzone.md](../.upstream/QQWP/docs/research-group-qzone.md)（905） | 群/空间协议文档研究 | 外部开源实现 | `docs/research/` | 仅参考；所有“未验证”继续保持未验证 |
| [README.md](../.upstream/QQWP/README.md)（55） | 安装、功能、构建、许可 | UWP、原生构建 | `README.md`、`UPSTREAM.md` | 仅参考；保留上游 commit/许可，不复制 Windows 安装说明 |
| [IQQService.cs](../.upstream/QQWP/src/QQWP/Services/IQQService.cs)（156） | UI 服务接口、55 异步方法、4 事件 | Models、UWP StorageFile | `QQBot.Core/IQQProtocol.cs` | 提取业务能力后重写；移除 UI 线程承诺和 UWP 类型，增加取消/能力/结构化段 |
| [ProtocolTests.cs](../.upstream/QQWP/tools/ProtocolTests.cs)（376） | 离线协议/时间线/图片/偏好测试 | Roslyn、部分纯逻辑文件 | `tests/QQBot.Protocol.Tests` | 提取重构并扩为 xUnit；本次未运行 |
| [test-protocol.ps1](../.upstream/QQWP/tools/test-protocol.ps1)（13） | 独立编译离线测试子集 | Windows Roslyn 路径 | CI 脚本 | 仅参考；改 GitHub Actions/.NET 测试，不在本机执行 |
| [audit-api.ps1](../.upstream/QQWP/tools/audit-api.ps1)（22） | 静态 API 调用点盘点 | PowerShell、源码文本 | CI/文档工具 | 仅参考；静态检查不得标为真实验证 |
| [QQWP.csproj](../.upstream/QQWP/src/QQWP/QQWP.csproj)（81） | UWP 5.4.7、10240、C# 7.3 项目配置 | UWP SDK/MSBuild | 无 | 不移植；目标已有 `net10.0` 边界 |
| [LICENSE](../.upstream/QQWP/LICENSE)（673） | 上游 GPL-3.0 许可全文 | 无 | 根 `LICENSE`、发布包 | 保留许可与来源；公开签名来源授权另行确认 |
| [Native/LICENSE-UPSTREAM.txt](../.upstream/QQWP/src/QQWP.Native/LICENSE-UPSTREAM.txt)（674） | 原生上游 GPL 许可全文 | 无 | `QQBot.Native`、发布包 | 原样保留 |

## 2. 登录、密码学与传输

| 文件（行数） | 职责 | 主要依赖 | 建议目标 | 处理方式 |
|---|---|---|---|---|
| [NativeCrypto.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/NativeCrypto.cs)（443） | 原生 ABI、TEA/ECDH/energy/signer/WebP、设备 GUID/IMEI/material | qqwp_native、UWP Crypto/Storage/Common | `QQBot.Native`、`QQBot.Protocol/Crypto` | 提取重构；RNG/文件/设置/时钟注入，RID 加载，解决全局 RNG 并发；WebP 移媒体层 |
| [WtLoginClient.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/WtLoginClient.cs)（788） | ECDH 握手、扫码、登录/刷新、TLV 票据、上线注册 | NativeCrypto、SsoTransport、UWP HTTP/JSON | `QQBot.Protocol/Authentication` | 重写平台调用、保留封包；状态机/取消/票据原子更新/真机矩阵 |
| [SsoTransport.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/SsoTransport.cs)（436） | 长连接、帧编解码、请求关联、心跳、重连事件、QQ 9.0.1 画像 | UWP Socket/Streams、NativeCrypto | `QQBot.Protocol/Transport` | 重写为跨平台 socket+Channel；原子 seq、有界 pending、连接代际、错误分类、解压限额 |
| [BinaryWire.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/BinaryWire.cs)（559） | 大端/TLV/Protobuf/JCE 编解码、RequestDataV3 | 仅 BCL | `QQBot.Protocol/Wire` | 提取重构；补边界/容量/模糊测试，可换 Span/成熟 PB；格式原样保留 |
| [qqwp_exports.h](../.upstream/QQWP/src/QQWP.Native/qqwp_exports.h)（50） | 10 个 C ABI 导出声明 | stdint | `QQBot.Native` | 原样复用；与目标现有头文件已 diff 一致 |
| [qqwp_exports.c](../.upstream/QQWP/src/QQWP.Native/qqwp_exports.c)（260） | C 算法包装、ECDH RNG、签名、WebP 首帧 | core/net/platform、libwebp | `QQBot.Native` | 原样 vendored 后仅在 wrapper 修跨平台/并发；算法不翻译 |
| [core/core.c](../.upstream/QQWP/src/QQWP.Native/core/core.c)（321） | 签名/摘要核心调度 | 原生头表和平台缓存 | `QQBot.Native/core` | 原样复用；目标现有副本已 diff 一致 |
| [core/core.h](../.upstream/QQWP/src/QQWP.Native/core/core.h)（47） | 核心类型/API | stdint | `QQBot.Native/core` | 原样复用 |
| [core/selftest.c](../.upstream/QQWP/src/QQWP.Native/core/selftest.c)（151） | 原生核心自测 | 向量头文件 | `QQBot.Native`/CI | 原样复用，CI 运行；历史文档记录 491 项 |
| [core/test_vectors.h](../.upstream/QQWP/src/QQWP.Native/core/test_vectors.h)（195） | 黄金测试向量 | 无 | `QQBot.Native` | 原样复用 |
| [core/digest_vectors.h](../.upstream/QQWP/src/QQWP.Native/core/digest_vectors.h)（51） | 摘要向量 | 无 | `QQBot.Native` | 原样复用 |
| [core/state_vectors.h](../.upstream/QQWP/src/QQWP.Native/core/state_vectors.h)（53） | 状态向量 | 无 | `QQBot.Native` | 原样复用 |
| [core/encoder_vectors.h](../.upstream/QQWP/src/QQWP.Native/core/encoder_vectors.h)（72） | 编码向量 | 无 | `QQBot.Native` | 原样复用 |
| [core/material_vectors.h](../.upstream/QQWP/src/QQWP.Native/core/material_vectors.h)（70） | material 向量 | 无 | `QQBot.Native` | 原样复用 |
| [core/report_vectors.h](../.upstream/QQWP/src/QQWP.Native/core/report_vectors.h)（75） | 报告向量 | 无 | `QQBot.Native` | 原样复用 |
| [core/pipeline_vectors.h](../.upstream/QQWP/src/QQWP.Native/core/pipeline_vectors.h)（8） | 流水线向量 | 无 | `QQBot.Native` | 原样复用 |
| [core/encoder_tables.h](../.upstream/QQWP/src/QQWP.Native/core/encoder_tables.h)（11） | 编码常量表 | 无 | `QQBot.Native` | 原样复用 |
| [core/febound_tables.h](../.upstream/QQWP/src/QQWP.Native/core/febound_tables.h)（72） | 边界表 | 无 | `QQBot.Native` | 原样复用 |
| [core/material_tables.h](../.upstream/QQWP/src/QQWP.Native/core/material_tables.h)（93） | material 表 | 无 | `QQBot.Native` | 原样复用 |
| [core/selftest.h](../.upstream/QQWP/src/QQWP.Native/core/selftest.h)（6） | 自测声明 | 无 | `QQBot.Native` | 原样复用 |
| [net/qq_codec.c](../.upstream/QQWP/src/QQWP.Native/net/qq_codec.c)（87） | 原生 protobuf writer | codec.h | `QQBot.Native/net` | 原样复用 |
| [net/qq_codec.h](../.upstream/QQWP/src/QQWP.Native/net/qq_codec.h)（33） | codec API | stdint | `QQBot.Native/net` | 原样复用 |
| [net/qq_crypto.c](../.upstream/QQWP/src/QQWP.Native/net/qq_crypto.c)（61） | TEA/ECDH | crypto.h、micro-ecc | `QQBot.Native/net` | 原样复用；RNG 由 wrapper 显式提供 |
| [net/qq_crypto.h](../.upstream/QQWP/src/QQWP.Native/net/qq_crypto.h)（11） | crypto API | stdint | `QQBot.Native/net` | 原样复用 |
| [net/qq_energy.c](../.upstream/QQWP/src/QQWP.Native/net/qq_energy.c)（63） | energy 生成 | energy.h、core | `QQBot.Native/net` | 原样复用；服务端接受度待真机 |
| [net/qq_energy.h](../.upstream/QQWP/src/QQWP.Native/net/qq_energy.h)（11） | energy API | stdint | `QQBot.Native/net` | 原样复用 |
| [net/qq_energy_tables.h](../.upstream/QQWP/src/QQWP.Native/net/qq_energy_tables.h)（738） | energy 表 | 无 | `QQBot.Native/net` | 原样复用 |
| [net/qq_profile.h](../.upstream/QQWP/src/QQWP.Native/net/qq_profile.h)（20） | 原生 QUA/画像常量 | 无 | `QQBot.Native/net` | 原样复用，和设备画像配置保持一致 |
| [platform/material_cache.c](../.upstream/QQWP/src/QQWP.Native/platform/material_cache.c)（25） | material 缓存平台适配 | core | `QQBot.Native/platform` | 原样复用 |
| [platform/material_cache.h](../.upstream/QQWP/src/QQWP.Native/platform/material_cache.h)（13） | material 缓存 API | 无 | `QQBot.Native/platform` | 原样复用 |
| [platform/refresh_policy.c](../.upstream/QQWP/src/QQWP.Native/platform/refresh_policy.c)（19） | 刷新策略 | core | `QQBot.Native/platform` | 原样复用 |
| [platform/refresh_policy.h](../.upstream/QQWP/src/QQWP.Native/platform/refresh_policy.h)（12） | 刷新 API | 无 | `QQBot.Native/platform` | 原样复用 |
| [selftest_main.c](../.upstream/QQWP/src/QQWP.Native/selftest_main.c)（119） | 原生自测入口 | selftest、exports | `QQBot.Native`/CI | 原样复用；修跨平台入口后 CI 运行 |
| [third_party/micro-ecc](../.upstream/QQWP/src/QQWP.Native/third_party/micro-ecc/)（目录） | P-256 ECDH | 平台宏 | `QQBot.Native/third_party` | 原样复用；保留 BSD 许可 |

## 3. 服务组合与全部 RealQQService 分部类

| 文件（行数） | 职责 | 主要依赖 | 建议目标 | 处理方式 |
|---|---|---|---|---|
| [RealQQService.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.cs)（2098） | 会话、登录恢复、重连、列表、群详情、OIDB、群管理、空间入口 | 所有分部、UWP App/Storage/DPAPI、Qzone | `QQBot.Protocol`、`QQBot.Host` | 拆分重写：AccountSession/Login/Ticket/Reconnect/Directory；不整文件复制 |
| [RealQQService.Receive.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Receive.cs)（504） | 轮询、推送、sync cookie、删除确认、已读/好友/配置/下线 | Sso、Parser、Timeline、UWP UI/Notifications | `QQBot.Protocol/Receive` | 提取封包与状态规则；实时/历史分流，Channel 事件，可观测错误 |
| [RealQQService.History.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.History.cs)（515） | 群/私聊历史、游标、跨端补拉、会话摘要 | Parser、Timeline、OIDB、UWP UI | `QQBot.Protocol/History`、Core 仓储 | 提取重构；历史不入实时事件，游标持久化，全 ulong，限额取消 |
| [RealQQService.MessageParser.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.MessageParser.cs)（581） | 消息头/元素解析、文本/表情/@/图片/文件/引用/卡片 | BinaryWire、Faces、UWP JSON、Models | `QQBot.Protocol/Messages` | 提取重构为有序消息段；保留原始元数据；未知段不伪造文本 |
| [RealQQService.Send.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Send.cs)（1254） | 文字/图片/混合发送、撤回、文件、Highway 会话、封包构造 | Parser、Highway、NativeCrypto、UWP Storage/UI | `QQBot.Protocol/Send`、`QQBot.Core/Outbox` | 保留封包片段，重写 outbox/重试/取消/流式；结构化段输入 |
| [RealQQService.Conversations.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Conversations.cs)（579） | 会话 CRUD、搜索、已读、偏好同步 | Models、UWP Storage/Notifications/UI | Core 仓储、Host 管理 | 提取状态规则；SQLite 替换文本缓存；本地偏好不冒充 OneBot |
| [RealQQService.Cache.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Cache.cs)（391） | v1–v5 二进制缓存、会话/消息/seq/random/图片 | ByteWire、UWP Storage、Models | Core 持久化 | 仅参考格式迁移；目标改 SQLite WAL/增量/有界，不移植全量二进制缓存 |
| [RealQQService.Images.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Images.cs)（463） | legacy/NT 图片配对、URL/MD5/缓存序列化 | BinaryWire、ImageAddress、Models | `QQBot.Protocol/Media` | 提取重构为独立 ImageItem；URL 安全与缓存策略重写 |
| [RealQQService.MediaUrls.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.MediaUrls.cs)（400） | NT rkey、图片重新寻址 | OIDB TRPC、Images、UWP 无关主体 | `QQBot.Protocol/Media` | 提取重构；保留请求，增加限额/SSRF/可观测失败 |
| [RealQQService.Friends.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Friends.cs)（240） | 资料、备注、删好友、好友申请 | JCE/PB、Models | `QQBot.Protocol/Directory` | 提取重构；请求结果检查保留，取消/能力/审计补齐 |
| [RealQQService.PreferenceProbe.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.PreferenceProbe.cs)（127） | 好友/群列表请求、只读诊断采样 | JCE、Sso、PreferenceProbe | `QQBot.Protocol/Preferences` | 提取重构；诊断 opt-in、限时、脱敏 |
| [RealQQService.Stickers.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/RealQQService.Stickers.cs)（83） | 云端收藏只读、本地收藏文件 | FaceRoam、UWP Storage | Core 媒体库/可选扩展 | 重构存储和账号策略；云端只读 capability |
| [QzoneClient.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/QzoneClient.cs)（1506） | 空间、群 Web 兜底、公告、图片上传 | UWP HTTP/Storage/JSON、票据 | 可选 `IQzoneExtension` | 仅参考/延后；本次未逐行审计，不进入 OneBot 核心 |

## 4. 协议纯逻辑与媒体辅助

| 文件（行数） | 职责 | 主要依赖 | 建议目标 | 处理方式 |
|---|---|---|---|---|
| [MessageTimeline.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/MessageTimeline.cs)（87） | 排序、去重、图片升级 | Models | `QQBot.Protocol/Messages` | 提取重构；会话分区、ulong、有限索引、稳定关联键 |
| [ConversationSync.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/ConversationSync.cs)（172） | SNS 偏好、mask、好友通知、未读 | BinaryWire | `QQBot.Protocol/Preferences` | 提取重构；纯规则优先，UI 状态剥离 |
| [GroupDirectory.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/GroupDirectory.cs)（86） | 群文件请求/解析/容量 | BinaryWire、Models/TimeFormat | `QQBot.Protocol/Files` | 提取重构；DTO 去 UI，增加有界/错误分类 |
| [HighwayClient.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/HighwayClient.cs)（393） | 图片编解码、分块上传、端点回退 | UWP Imaging/Socket/Storage、NativeCrypto | `QQBot.Protocol/Media`、Desktop 图片适配 | 重写平台 I/O，保留 Highway 帧；流式、取消、SSRF、尾帧校验 |
| [FaceCodec.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/FaceCodec.cs)（36） | 经典/扩展 face 元素 | Faces、PbWriter | `QQBot.Protocol/Messages` | 提取重构；映射到结构化 face 段 |
| [FaceRoam.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/FaceRoam.cs)（54） | 云端收藏请求/解析 | BinaryWire | `QQBot.Protocol/Stickers` | 提取重构；保留 ID 校验/顺序 |
| [PreferenceProbe.cs](../.upstream/QQWP/src/QQWP/Services/Protocol/PreferenceProbe.cs)（115） | 字段形状采样与脱敏报告 | BinaryWire | Host 诊断 | 提取重构；默认关闭、显式同意、不上传 |
| [ImageAddress.cs](../.upstream/QQWP/src/QQWP/Common/ImageAddress.cs)（41） | URL 校验/NT host/缓存 key | BCL | `QQBot.Core/Media` | 提取重构；当前任意 http(s) 主机需加 allowlist/私网防护 |
| [Faces.cs](../.upstream/QQWP/src/QQWP/Common/Faces.cs)（363） | 表情目录、文本 token、编辑辅助 | BCL | `QQBot.Core/Messages` | 提取纯目录/算法；UI 图片映射另处理 |
| [PictureFormat.cs](../.upstream/QQWP/src/QQWP/Common/PictureFormat.cs)（20） | 图片魔数扩展名 | 无 | `QQBot.Core/Media` | 原样复用并补边界测试 |
| [WeightedCache.cs](../.upstream/QQWP/src/QQWP/Common/WeightedCache.cs)（54） | 有界加权 LRU | BCL | `QQBot.Core` | 提取重构；可换标准实现，测试淘汰/超大项 |
| [Observable.cs](../.upstream/QQWP/src/QQWP/Common/Observable.cs)（24） | INPC 基类 | BCL | `QQBot.Desktop` | 仅 UI 使用，不进 Core/Protocol |
| [TimeFormat.cs](../.upstream/QQWP/src/QQWP/Common/TimeFormat.cs)（55） | 中文时间/大小展示 | Models | `QQBot.Desktop` | 仅参考；协议只保留 UTC 时间 |
| [RemoteImage.cs](../.upstream/QQWP/src/QQWP/Common/RemoteImage.cs)（483） | 图片缓存、下载、WebP、XAML 附加属性 | UWP Imaging/Storage/XAML | Desktop 媒体层 | 不移植；仅复用限额/缓存清理思路，I/O 全部重写 |
| [ImageDiskCache.cs](../.upstream/QQWP/src/QQWP/Common/ImageDiskCache.cs)（101） | 磁盘路径缓存 | UWP Storage、ImageAddress | Desktop 媒体层 | 仅参考；目标有界文件缓存/原子写 |
| [ImageDownloads.cs](../.upstream/QQWP/src/QQWP/Common/ImageDownloads.cs)（215） | 图片下载合并/重试 | UWP HTTP/XAML | Desktop 媒体层 | 仅参考；核心下载改跨平台有界实现 |
| [Notifications.cs](../.upstream/QQWP/src/QQWP/Common/Notifications.cs)（165） | Toast/磁贴/角标 | UWP 通知 | `QQBot.Desktop`/Host 通知适配 | 不移植；OneBot 事件由 Transport 负责 |
| [AppLog.cs](../.upstream/QQWP/src/QQWP/Common/AppLog.cs)（173） | 文件日志 | UWP Storage | Host `ILogger` | 重写；脱敏、轮转、有界、结构化 |
| [App.xaml.cs](../.upstream/QQWP/src/QQWP/App.xaml.cs)（273） | UWP 启动、静态 Service、激活/导航 | UWP UI/ApplicationData | 无 | 不移植；Host 组合根重新设计 |
| [App.Background.cs](../.upstream/QQWP/src/QQWP/App.Background.cs)（73） | TimeTrigger 15 分钟、20 秒冷启动同步 | UWP Background/Task | `QQBot.Host/Scheduling` | 仅参考策略；重写常驻 supervisor，不依赖 Windows 调度 |
| [Common/Views/Assets](../.upstream/QQWP/src/QQWP/)（目录） | XAML 页面、转换器、图片资源 | UWP/XAML | `QQBot.Desktop` | 不移植 UI；仅 Desktop 可借鉴交互 |

## 5. Models 处置

| 文件（行数） | 职责 | 主要依赖 | 建议目标 | 处理方式 |
|---|---|---|---|---|
| [Models.cs](../.upstream/QQWP/src/QQWP/Models/Models.cs)（683） | 账号/联系人/群/成员/文件/会话/消息/空间/搜索 DTO 与展示属性 | Common.Observable、TimeFormat、头像 URL | `QQBot.Core/Models` | 提取业务字段为不可变 DTO；INPC/展示字段移 Desktop；消息改有序段 |
| [ChatMention.cs](../.upstream/QQWP/src/QQWP/Models/ChatMention.cs)（40） | @ 标签、UTF-16 位置、编辑跟踪 | BCL | `QQBot.Core/Messages` | 提取重构；明确 Unicode 偏移契约并测试 surrogate/边界 |
| [ChatWindow.cs](../.upstream/QQWP/src/QQWP/Models/ChatWindow.cs)（78） | 可见消息窗口、排序、跨日、回显/撤回替换 | ObservableCollection、ChatMessage | `QQBot.Desktop` | 仅参考；若复用则移出 Core 并补并发/ID 替换测试 |

## 6. 目标落地优先级摘要

1. **先移植纯格式与测试**：BinaryWire、ConversationSync、FaceCodec/FaceRoam、GroupDirectory、ImageAddress、Faces、MessageTimeline。
2. **再封原生与跨平台传输**：NativeCrypto ABI、现有 C 源码、SsoTransport、WtLoginClient；完成真实登录验收。
3. **随后建立消息内核**：Parser→Core 段→持久化 ID→实时 Channel；Send outbox；History 独立入库。
4. **最后接目录/通知/媒体/扩展**：群管理、notice、Highway、群文件、空间。
5. **明确不进入 OneBot 核心**：UWP UI、TimeTrigger、磁贴/Toast、图片库、静态 App.Service、二进制缓存文件格式、空间 Web 客户端。

## 7. 审查边界与未决项

- 本次未编译、未运行任何测试、未连接真实 QQ；行数和依赖均为静态审查结果。
- `QzoneClient.cs` 只核对入口/依赖/证据，不声称完成逐行审查。
- 目标 `src/QQBot.Native/qqwp_exports.h` 与 `core/core.c` 已与上游 diff 一致；这仅证明复制一致，不证明目标平台编译或服务端可用。
- 所有“原样复用”仍须保留 GPL/BSD 通知、上游来源和修改标记；签名算法授权在公开发布前仍需确认。
