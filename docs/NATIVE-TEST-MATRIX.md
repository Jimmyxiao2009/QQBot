# QQWP 原生测试矩阵与本次状态

## 0. 状态声明

- Timeline：`tree-c885efd4b00cfcdf`；任务：`native`、`audit`。
- 本文件是**测试清单/未来门禁**，不是运行报告。
- 本次仅做静态审查与计数；没有编译或运行任何测试。所有“未运行”不得复制为“通过”。
- 审计详情与 ABI 表见 [QQWP-NATIVE-AUDIT.md](/root/workspace/QQBot/docs/QQWP-NATIVE-AUDIT.md)。

## 1. 现有测试的静态清单

### 1.1 `h1qq_core_selftest`：491 项检查

| 测试组 | 检查数 | 数据/预期来源 | 校验内容 |
| --- | ---: | --- | --- |
| bit reader | 48 | 固定 ARM oracle | 结果、buffered、available、offset |
| varint 32 | 32 | 固定 ARM oracle | 结果与 reader 状态 |
| varint 64 | 32 | 固定 ARM oracle | 结果与 reader 状态 |
| seed extend | 1 | 624 字预期状态 | MT 扩展 |
| transform | 2 | 两组 38 字节预期 | selector 1/2 |
| encoder | 69 | 原始 ARM encoder | 68 字节精确输出 |
| digest | 48 | Python hashlib 独立结果 | 多长度、token/extra/body 分段 |
| sign pipeline | 5 | 原始 getSign 捕获 | 68 字节精确输出 |
| state token | 48 | Base64/MD5 独立结果 | 12 字节 token |
| state extra | 48 | Protobuf/MD5 独立结果 | extra 长度与摘要 |
| state result | 5 | 与 pipeline 捕获对齐 | material/token/extra/sign 全链 |
| material | 65 | 64 原始输出 + 1 state 原始值 | 144 字节大写十六进制 |
| report | 64 | 原始 UUID fallback | 34 字节精确输出 |
| corrected pipeline | 5 | 修正 unsigned report 后重算 | token/extra/sign |
| 负向/边界 | 19 | 显式条件 | 失败返回、输出不变、非法参数 |
| **合计** | **491** | | 全通过路径的静态推导 |

向量条目共 415 个；state 的 48 个样本各做一次 token 和一次 extra 检查，5 个 pipeline 样本另做一次 state result，再加原始 material、seed、transform 与负向检查，共 491。同一向量会重复参与不同检查，因此“491 项检查”不等于“491 个独立样本”。

### 1.2 wrapper/WebP 检查（不计入 491）

| 检查 | 当前实现 | 当前局限 |
| --- | --- | --- |
| MD5 | `"abc"` 已知向量 | 单样本 |
| TEA | 固定输入往返 | 无独立密文向量 |
| ECDH | 固定双方私钥/生成元/seed，共享值相等 | 无 RFC 向量、无无效点、无线程并发 |
| signer | login=subcmd9、≠subcmd15、prepare、reserve 长度 | 无 reserve 解析/独立 oracle |
| WebP | 内嵌 1×1 VP8L 精确像素 | 无 alpha/动图/损坏/超大样本 |

## 2. 平台执行矩阵（计划，全部未运行）

| 平台/架构 | 构建 | 核心491 | wrapper | 实际 P/Invoke | 包/加载 | 状态 |
| --- | --- | --- | --- | --- | --- | --- |
| Windows x64 桌面 selftest | 脚本可编译 | 脚本可运行 | 脚本可运行 | 否，直接调 C | 否 | 本次未运行；上游声称通过 |
| Windows x64 UWP APPX | 有 DLL | 可间接 | 可间接 | 必须新增包内测试 | VCLibs/CRT | 本次未运行 |
| Windows ARM32 UWP APPX | 有 DLL | 需目标运行 | 需目标运行 | 必须新增真机测试 | VCLibs/CRT/ARM 辅助 | 本次未运行 |
| Windows x86 UWP | 无产物 | 待建 | 待建 | 待建 | 待验证 | 未支持 |
| Windows ARM64 UWP | 无产物 | 待建 | 待建 | 待建 | 待验证 | 未支持 |
| Linux x64/ARM64 | 无 CMake/产物 | 待建 | 待建 | .NET RID 待建 | SONAME/依赖 | 未支持 |
| Android ARM64/x64 | 无 NDK 产物 | 待建 | 待建 | JNI/.NET 待建 | APK ABI/16 KB page | 未支持 |
| macOS x64/ARM64 | 无产物 | 待建 | 待建 | .NET RID 待建 | universal/签名 | 未支持 |

## 3. 必须补充的测试

### 3.1 P0：ECDH 并发

原因：`g_rng_state/g_rng_counter` 与 micro-ecc `g_rng_function` 都是进程全局状态，当前没有同步。

- 两个及以上线程同时调用 `qqwp_ecdh`，每线程使用不同固定 seed/私钥。
- 与串行执行结果逐字节比较；并发下共享密钥仍应分别与对端一致。
- 失败注入：无效公点、零私钥、全 `0xff` 私钥、短 seed、错误前缀。
- 通过条件：无数据竞争（TSan 支持时）、无串扰、无崩溃、失败不泄露部分输出。

### 3.2 ABI/打包

- 自动解析导出表，必须精确等于 10 个预期符号；禁止意外导出 C++/CRT 符号。
- 校验 PE Machine 与目标架构一致；校验导入 DLL/函数白名单。
- 对每个导出做最小参数、NULL、零长度、最大容量的 P/Invoke 调用。
- UWP Debug 与 Release（.NET Native）均在包内调用 `NativeCrypto.SelfCheck()`。
- 删除/替换错误架构 DLL，确认得到明确 `BadImageFormatException` 或构建失败，而不是静默回退。

### 3.3 内存安全与异常输入

- ASan/UBSan 构建运行 491 项和 wrapper；MSVC 至少启用 `/fsanitize=address` 的受支持 CI，或使用 clang-cl。
- TEA：长度 0..80、容量精确/少 1、非 8 倍数密文、错误 padding、随机密语料。
- bit reader/varint：0/1/31/32/33 位、截断、超长 continuation、64 位溢出。
- codec：随机/截断 Protobuf、JCE 深度上限、TLV 长度越界、超大计数。
- WebP：截断头、损坏 chunk、0/超大尺寸、alpha、动图多帧、 VP8/VP8L/VP8X。
- ECDH：非曲线点、无穷远点、错误长度、无效私钥；与系统/OpenSSL 互操作。

### 3.4 确定性与互操作

- MD5 使用标准已知答案，覆盖空串、55/56/63/64/65 字节及百万字节。
- TEA 增加独立已知密文，而不只是往返。
- ECDH 增加 P-256 标准 ECDH 向量（例如由 OpenSSL 独立生成），并保持 QQ 的 MD5(secret[:16]) 后处理。
- sign/energy/reserve 对固定 clock/body 生成 golden 文件，由独立实现核对，并解析 reserve 字段。
- 将 WebP 解码结果与系统解码器按像素比较，而不只检查一个 1×1 样本。

### 3.5 非功能

- ECDH 连续 1,000 次及 8 线程压力；记录失败率与耗时。
- WebP 最大允许尺寸与 C# 64 MiB 上限；超大输入必须快速失败。
- 秘密缓冲区擦除、失败路径日志脱敏检查。
- 断网/离线构建：固定 libwebp commit 后，禁止构建期访问网络。

## 4. CI 建议

| 作业 | 内容 | 门禁 |
| --- | --- | --- |
| native-linux-sanitize | GCC/Clang、ASan/UBSan、CTest、模糊测试 | 零 sanitizer 报告 |
| native-windows-x64 | MSVC selftest + wrapper + 导出/导入检查 | 491 全通过且 ABI 精确 |
| uwp-x64 | APPX 构建、部署、包内 P/Invoke | Debug/Release 均通过 |
| uwp-arm | ARM 工具链构建、设备/模拟器 P/Invoke | 目标架构实测 |
| supply-chain | libwebp commit/hash、许可、SBOM | 无未固定外部依赖 |
| android | NDK ARM64/x64、16 KB page、真机 smoke | 未来启用 |

## 5. 结果记录模板

每次实际执行应记录：

```text
日期/时区：
提交 SHA：
平台/架构/OS/SDK：
编译器/CRT/libwebp commit：
构建命令：
测试命令：
核心 checks / failed：
wrapper 结果：
ABI 导出/导入检查：
DLL SHA-256：
结论：通过 / 失败 / 阻塞
未覆盖项：
```

在任何记录缺失上述字段时，不应使用“原生测试全部通过”的表述。
