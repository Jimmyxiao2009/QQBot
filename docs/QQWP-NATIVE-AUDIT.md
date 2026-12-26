# QQWP 原生层只读审计

## 0. 范围、证据与结论边界

- Timeline：`tree-c885efd4b00cfcdf`；任务：`native`、`audit`。
- 审查对象：`/root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native`、`tools` 下原生构建/测试脚本，以及 UWP `.csproj` 的 P/Invoke 打包方式。
- 上游基线：`efb4b78fb1b1b3ff2b0f50d4a82a56d3e46b33fa`（2026-12-15）；审查开始及结束时上游 Git 工作区均为干净状态。
- 方法：源码、脚本、XML、许可文本的静态阅读；向量条目与 `VERIFY` 路径的静态计数；现有 DLL 的 PE 头、导出表、导入表静态解析。
- **没有编译、没有运行 selftest、没有加载 DLL、没有执行协议测试，也没有修改上游。** 下文“491”是静态推导的全通过路径检查数，不是本次测试结果。
- 配套测试计划见 [NATIVE-TEST-MATRIX.md](/root/workspace/QQBot/docs/NATIVE-TEST-MATRIX.md)。

## 1. 执行摘要

原生核心是可移植性较好的定宽 C 实现：公开 ABI 只有指针、字节数组、`uint32_t`、`uint64_t` 和 32 位 `int`，没有把宿主 C 结构体指针或虚地址暴露给 C#。核心 491 项检查的静态计数与 README/构建脚本声明一致，向量来源也比较多元（ARM oracle、原始捕获、Python hashlib/Base64 等）。现有 x64/ARM DLL 的 PE 元数据均包含 10 个具名导出，和头文件一致。

但**不能据此认定可在 QQBot 中直接复用或已经验证通过**，主要问题如下：

| 优先级 | 发现 | 影响 |
| --- | --- | --- |
| P0 | `qqwp_ecdh` 使用进程全局 `g_rng_state`、`g_rng_counter`，micro-ecc 的 RNG 函数指针也是全局的；没有锁或线程本地状态 | 并发 ECDH 存在 C 数据竞争，可能产生错误随机数、串扰输出，严重时破坏密钥交换；不能直接多线程复用 |
| P1 | 现有 x64/ARM DLL 均动态导入 `VCRUNTIME140_APP.dll`、UCRT 和多个 `api-ms-win-*`，并非“零外部导入” | 文档与二进制事实不符；部署必须带匹配架构的 VCLibs/CRT，不能按独立零依赖 DLL 处理 |
| P1 | selftest 只编译为 x64 桌面 EXE，直接调用 C 函数；不经过 P/Invoke、AppContainer、打包布局或目标 CPU | 桌面主机通过也不能证明 UWP ARM/x64 包可加载、调用约定正确或依赖完整 |
| P1 | libwebp 在构建时按 tag `v1.4.0` 在线下载，无提交 ID 固定、无哈希校验，并写入被忽略的上游目录 | 非离线、非完全可复现，存在供应链与目录状态风险 |
| P1 | `QQWP_NODEFAULTLIB` 分支定义了 `memset/memcpy/DllMain`，但正式脚本未启用，且远不足以覆盖 libwebp/CRT/编译器辅助函数 | “打开宏即可零依赖”不成立；该分支会掩盖真实链接模型 |
| P1 | 缺少 ASan/UBSan、模糊测试、导出 ABI 检查、并发测试、畸形 WebP/ECDH/TEA 测试 | 491 项确定性向量不能替代内存安全、互操作和异常输入验证 |
| P2 | 仅 x64/ARM；工具链路径硬编码；无 x86/ARM64/Linux/Android 产物 | 不能直接服务现代 .NET RID 矩阵，ARM64 桌面与 Android 需单独移植构建 |
| P2 | `state256` 是无版本不透明状态，只有 `sizeof <= 256` 断言；没有 magic/version/ready 值校验 | 可被误用、跨版本复用或截断；当前 C# 长度正确，但 ABI 韧性不足 |

## 2. 源码与构建链

### 2.1 组成

| 文件/目录 | 作用 | 备注 |
| --- | --- | --- |
| [core.c][core] / [core.h][core-h] | 位读取、MT、两种变换、签名编码、MD5、security token、extra、material、UUID report | 纯 C，定宽整数，显式字节序 |
| [net/qq_codec.c][codec] | 字节读写、Protobuf/JCE/TLV 编解码 | 也被签名/保留报文路径使用；没有单独导出 |
| [net/qq_crypto.c][crypto] | TEA、P-256 ECDH、MD5(secret[:16]) | ECDH 调 vendored micro-ecc |
| [net/qq_energy.c][energy] | 旧 39 字节 energy、新 68 字节 Dandelion energy | 旧路径没有进入 10 个 DLL 导出 |
| [platform/material_cache.c][cache] / [refresh_policy.c][refresh] | material 缓存、显式刷新状态机 | 刷新状态机没有进入 DLL 导出 |
| [qqwp_exports.c][exports] / [.h][exports-h] | 10 个稳定 C ABI 导出、WebP 包装、保留报文组装 | 是 C# 实际边界 |
| [third_party/micro-ecc][micro] | P-256 运算 | BSD-2-Clause |
| [selftest.c][selftest] / [selftest_main.c][selftest-main] | 491 项核心检查和封装/WebP 检查 | 仅 x64 桌面测试程序 |

### 2.2 正式构建脚本

[build-native.ps1][build] 的实际流程：

1. 如 `third_party/libwebp/src/webp/decode.h` 不存在，下载 GitHub `v1.4.0.zip`，解压后移动到 `src/QQWP.Native/third_party/libwebp`。该目录被 [.gitignore][gitignore] 排除；本次审查确认当前上游快照中 libwebp 源码不在场。
2. 只识别两个硬编码工具链位置：`C:\BT2017\VC\Auxiliary\Build\vcvarsall.bat` 或 VS2015 默认安装路径；没有 `vswhere`、PATH 发现或显式工具链参数。
3. 公共编译定义强制 `uECC_PLATFORM=uECC_arch_other`、`uECC_WORD_SIZE=4`，关闭其他曲线与压缩点，启用 `QQWP_BUILD_DLL`。
4. 先用 x64 主机参数编译并执行 `qqwp_selftest.exe`，通过后才构建 UWP DLL。
5. x64 使用 `x64 uwp 10.0.15063.0`，ARM 使用 `amd64_arm uwp 10.0.15063.0`；DLL 参数包含 `/MD /O2 /DNDEBUG /DWINAPI_FAMILY=WINAPI_FAMILY_APP /APPCONTAINER /NOIMPLIB /NOEXP /NODEFAULTLIB:kernel32.lib`。
6. 最后执行 `dumpbin /exports` 与 `dumpbin /imports`，但脚本不自动断言导出集合、导入白名单或架构。

`/NODEFAULTLIB:kernel32.lib` 只排除一个默认库，**不是** `/NODEFAULTLIB`；`/MD` 明确要求动态 CRT。现有 DLL 的导入表与此完全一致。

### 2.3 现有 DLL 的静态元数据

| 项目 | x64 | ARM |
| --- | --- | --- |
| 路径 | `src/QQWP/Native/x64/qqwp_native.dll` | `src/QQWP/Native/ARM/qqwp_native.dll` |
| 大小 | 301,568 bytes | 153,600 bytes |
| PE Machine | `0x8664` | `0x01c4`（ARM32） |
| SHA-256 | `094720e7b4611156abc0c2fb46df1d9e637547c503f38aac0dd848c2edb76bf7` | `89242d1e0b01aa6668924bca9673dda5fcd30a6bd52d7eae02bd310e62b1a45e` |
| 导出 | 10 个，全部具名 | 10 个，全部具名 |
| 导入 DLL | `VCRUNTIME140_APP.dll`；UCRT heap/runtime；core profile/processthreads/sysinfo/libraryloader/interlocked | 同左，另见 ARM 的 `IsProcessorFeaturePresent` |
| 导入函数数（静态求和） | 22 | 24 |

导入包括 `malloc/calloc/free`、`memcpy/memmove/memset`、CRT 初始化/异常处理函数等。由此可确认：[HANDOFF.md:139][handoff] 的 x64“零外部导入”描述不适用于当前仓库中的二进制。该文档同时仍写“导出 7 个接口”，也落后于当前头文件的 10 个导出（后增 WebP 两个，且 ARM/x64 描述需更新）。

## 3. ABI 导出表与 C# 映射

来源：[qqwp_exports.h][exports-h]、[qqwp_exports.c][exports]、[NativeCrypto.cs][managed]。所有函数均 `extern "C"`、`__declspec(dllexport)`、C 调用约定；C# 全部显式 `CallingConvention.Cdecl`。返回 `int`：`1` 成功、`0` 失败。

| 导出 | C 签名要点 | C# 映射与契约 |
| --- | --- | --- |
| `qqwp_md5` | `data*, uint32 size, out[16]` | `byte[] -> uint -> byte[]`；标准 MD5，空输入允许 `data=NULL,size=0` |
| `qqwp_tea_encrypt` | `key[16], input*, uint32 size, pad[9], output*, uint32 capacity, uint32* written` | 7 个 blittable 参数；填充长度由算法决定；容量不足返回 0 |
| `qqwp_tea_decrypt` | `key[16], input*, uint32 size, output*, uint32 capacity, uint32* written` | 要求 `size>=16`、8 字节对齐、`size<=capacity`；失败时擦除输出 |
| `qqwp_ecdh` | `priv[32], server_pub[65], client_pub[65], share_key[16], rng_seed[64]` | 原始大端 P-256 私钥/点；公点前缀必须 `0x04`；share 为 MD5(secret 前16字节) |
| `qqwp_energy_login` | 3 个 `uint32`、`uin`、`guid[16]`、`out[68]` | 固定 `environment_word=0x04040404`，等价 subcmd 9 |
| `qqwp_energy_subcmd` | 同 login，多 `uint32 subcmd` | C# 对 subcmd 9 特判调用 login，其余调用 subcmd |
| `qqwp_signer_prepare` | `state[256], uuid[16], uint32 seconds, entropy[5]` | 不透明状态；实际 C 结构为 144+12+4=160 字节（常规 ABI），编译期仅断言 `<=256` |
| `qqwp_build_reserve` | `state[256], uint64 uin, body*, uint32 body_len, 3×uint32, out*, uint32 cap, uint32* out_len` | 内部 Protobuf：字段16十进制UIN、19/20=1、24=secure；C# 缓冲 1024 |
| `qqwp_webp_get_info` | `data*, uint32 size, uint32* width, uint32* height` | 最少 12 字节，尺寸 1..8192 |
| `qqwp_webp_decode_bgra` | `data*, uint32 size, out_bgra*, uint32 capacity, uint32* width, uint32* height` | 输出预乘 BGRA；动图只复制首帧；尺寸上限 8192；C# 另限制 64 MiB |

未导出：`h1qq_*` 核心函数、`qq_codec` 解码器、`qq_legacy_energy_login`、`h1qq_refresh_*`、selftest。当前 C# 的 10 个 DllImport 与 10 个导出逐项对应。

### 3.1 ABI 安全边界

- C 数组形参已退化为指针，原生函数不知道 C# 数组真实长度；当前托管包装对关键输入做了长度检查，但 ABI 本身依赖调用方诚信。
- 公开参数没有结构体、枚举、`bool`、`size_t`、函数指针或 C++ 对象；主要跨边界值均为固定宽度。
- `uint64_t uin` 在 x64/ARM64 下仍为 64 位，C# 使用 `ulong`；没有 `long` 歧义。32 位 x86 的 `uint64_t` 栈对齐仍需实际 ABI 测试。
- 不透明 `state256` 不应序列化、跨架构复制或跨版本持久化。当前 C# 仅保存在本进程 `_state` 字段，设备 GUID 单独持久化，这一点正确。
- 没有 `qqwp_abi_version()`、能力查询或状态魔数。建议新增版本/大小能力导出，并在 `signer_prepare` 校验状态头。
- 失败时输出语义并不统一：MD5/sign 失败通常不写；TEA/WebP 会预先清长度或尺寸；`build_reserve` 先把 `*out_len=0`。调用方不能假设失败时所有输出保持不变。

## 4. 测试向量数量与校验方式

### 4.1 核心 491 项

下表为对向量初始化项和 [selftest.c][selftest] 中 `VERIFY` 路径的**静态计数**：

| 类别 | 数量 | 来源/校验方式 |
| --- | ---: | --- |
| bit reader | 48 | 固定 ARM oracle 输入、预期值及 reader 后续三状态 |
| varint 32 | 32 | 固定 oracle，校验值与 reader 状态 |
| varint 64 | 32 | 固定 oracle，校验值与 reader 状态 |
| seed extend | 1 | 624 个预期 MT 状态字 |
| transform | 2 | selector 1/2 各 37 字节预期输出 |
| encoder | 69 | 原始 ARM encoder 的 68 字节输出 |
| digest | 48 | 注释声明 Python hashlib 独立 MD5；确定性 xorshift 数据与分段边界 |
| sign pipeline | 5 | 5 组未改动原始 getSign 捕获，token/extra/body/clock -> sign |
| state token | 48 | 独立 Base64(MD5(material)[:9]) 预期 |
| state extra | 48 | 独立 Protobuf 长度与 MD5(extra) 预期 |
| state result | 5 | 与 5 个 pipeline 捕获对齐，覆盖 material/token/extra/sign 全链 |
| material | 64 + 1 | 64 个原始 generator 输出，另 1 个 state 原始 material |
| report | 64 | 原始 UUID fallback 输出，注释标明修正 unsigned 32-bit `strtoul` |
| corrected pipeline | 5 | 修正 report 后重算 token/extra/sign |
| 独立负向/边界检查 | 19 | 空/坏指针、非法 selector、容量不足且输出不变等 |
| **合计** | **491** | 与 README、构建脚本中的“491”一致 |

另一个口径：向量数组条目共 415 个；state 的 48 个样本各做一次 token 和一次 extra 检查（增加 48），5 个 pipeline 样本另做一次 state result（增加 5），再加原始 material 1 项、seed 1 项、transform 2 项、负向检查 19 项，合计 491。部分向量在 pipeline/state/corrected 中被重复计算，因此 491 是检查次数，不是 491 个互不相同的原始样本。

### 4.2 491 之外的检查

[selftest_main.c][selftest-main] 在核心检查后执行：

| 检查 | 实际强度 | 局限 |
| --- | --- | --- |
| MD5 | `"abc"` 对固定 16 字节标准向量 | 只一个已知答案 |
| TEA | 固定 key/pad/明文的加密->解密往返 | 没有独立已知答案；不覆盖畸形密文/边界容量 |
| ECDH | 固定私钥、P-256 生成元、固定 seed，双方共享密钥相等 | 自洽性测试，不是 RFC 互操作向量；不覆盖无效点/零私钥/并发 |
| signer | login 与 subcmd9 相等、与15不等、prepare 成功、reserve 长度 >68 | 没有解析 reserve 或对独立 oracle；不能证明线上协议可用 |
| WebP | 内嵌 1×1 VP8L，校验尺寸和 BGRA 像素 | 不覆盖 alpha、动图、损坏文件、超大尺寸、其他编码 |

这些 wrapper 检查不计入 491。构建脚本在任一失败时以非零退出中止，这是良好门禁；但本次没有执行它。

### 4.3 测试证据等级

- **已验证（静态）**：491 的算术与代码路径一致；10 个 C 声明与 10 个 C# DllImport 对应；现有 DLL 导出/导入表与源码/脚本大体一致。
- **上游文档声称**：README、HANDOFF、CHANGELOG 声称曾通过 491、编译并部署 x64/ARM。
- **本次未验证**：任何运行结果、线上登录/收发、UWP AppContainer 加载、ARM 真机行为、WebP 完整兼容性、并发与内存安全。

## 5. 字节序、结构体、内存与并发

### 5.1 字节序与定宽整数

- 位读取器显式小端拼字节；encoder 与 MD5 显式小端 load/store；TEA、QQ codec、report 的 `be32` 显式大端；energy 按算法分别显式处理大小端。未发现直接序列化宿主 `uint32_t` 内存的路径。
- micro-ecc 默认 `uECC_VLI_NATIVE_LITTLE_ENDIAN=0`，公钥/私钥按大端字节转换；构建脚本没有打开 native-little-endian 优化。保持该值跨平台一致很重要。
- `uint32_t` 算术回绕是算法语义的一部分；`uint64_t` 用于长度/容量防溢出。MD5 总长度、extra 所需容量、WebP 像素容量均使用 64 位中间值。
- 没有静态断言 `sizeof(uint32_t)==4`、`sizeof(uint64_t)==8`、`CHAR_BIT==8`。`stdint.h` 在目标平台通常保证，但 CMake 应补 `check_type_size` 与不满足即失败。

### 5.2 内存与所有权

- 自有核心与 TEA/ECDH 包装没有 `malloc/free`；主要使用有界栈数组。libwebp 会使用 CRT 堆，这也是 DLL 导入 heap 函数的来源。
- 容量检查总体较好：`qq_put` 使用 `n > capacity-size`；`build_extra` 用 64 位 required 与 `uint32_t capacity` 比较；WebP 用 `uint64_t required`；TEA 在计算总长前检查 `n<=cap` 与填充余量。
- 关键输出参数大都先判空。`h1qq_build_extra` 在容量不足时保留输出与 `*size`，selftest 专门覆盖。
- 异常输入下的别名安全没有完整契约。例如 `h1qq_build_extra` 在复制 QUA 前先写头，若 output 与 qua/material 重叠可能破坏输入；TEA/WebP 也未明确禁止输入输出重叠。当前 C# 使用独立数组，但新调用方不能默认任意别名安全。
- `qqwp_build_reserve` 失败路径对未初始化的 `h1qq_cached_result result` 做 `qq_clear`；写入字节本身不读取旧值，但初始化它更清晰。成功路径会擦除 result/extra/secure。
- 私钥、material、token 等秘密在部分路径用 volatile 字节循环擦除；普通 C 编译器仍可能保留临时副本，且 C# 的 `byte[]` 无法保证即时清零。不能把现有擦除当作完整的密钥生命周期保证。

### 5.3 并发与全局状态

[qqwp_exports.c:41-95][exports] 的 `g_rng_state[64]` 与 `g_rng_counter` 由每次 `qqwp_ecdh` 重置、使用、再清零；[uECC.c:189-200][micro-c] 的 `g_rng_function` 同样是全局指针。两个 ECDH 同时调用会互相覆盖 RNG 状态和函数指针。即使 C# 对 `SignerSession._state` 加锁，`NativeCrypto.Ecdh` 也没有共享锁。

建议：在 C API 内用按调用分配的 RNG context，或至少用进程级锁包住整个 ECDH；更优的是让 micro-ecc 支持 context 化 RNG，或在 ECDH 中使用平台 CSPRNG。不要依赖调用方碰巧串行。

## 6. 平台文件与编译器依赖

### 6.1 micro-ecc

- 构建强制 `uECC_arch_other`、32-bit words，避免缺失 `asm_arm.inc` 以及 MSVC/Clang ARM 汇编差异；只启用 secp256r1，关闭压缩点。
- vendored [platform-specific.inc][micro-platform] 默认 Windows RNG 会链接 `crypt32.lib/advapi32.lib`；构建通过定义 `_UECC_PLATFORM_SPECIFIC_H_` 跳过它，再由 `qqwp_ecdh` 注入自定义 RNG。因此正常路径不应导入 Crypt32/Advapi32，PE 导入表也未见它们。
- `uECC_arch_other` 是通用 C 路径，性能和侧信道行为不同于专用优化路径。micro-ecc 有随机盲化设计，但不能据此宣称常量时间或安全硬件实现。
- 自定义 `seeded_rng` 是 MD5(state || big-endian counter) 流，安全性完全取决于调用方提供的 64 字节 seed。托管包装使用 `CryptographicBuffer.GenerateRandom(64)`，正常路径合理；原生 API 单独暴露时没有熵质量强制。

### 6.2 Windows/UWP

- 项目是旧式非 SDK UWP 工程，`TargetPlatformVersion=10.0.15063.0`、Min=`10.0.10240.0`、`OutputType=AppContainerExe`、Release 启用 .NET Native。
- [QQWP.csproj:69-72][csproj] 仅把当前 `$(Platform)` 的 `Native/<arch>/qqwp_native.dll` 作为根目录 Content 复制；文件不存在时静默省略。建议改为不存在即构建失败。
- `Microsoft.VCLibs, Version=14.0` 是无条件 SDKReference，不是错误本身；但现有动态 CRT 依赖使它成为运行前提。应按最终包的实际导入核验 x64/ARM/ARM64 对应框架依赖，而不是沿用 HANDOFF 的“零导入”假设。
- P/Invoke 名称带 `.dll`，在 UWP 包根目录可被默认加载器找到；没有 `NativeLibrary.SetDllImportResolver` 或自定义搜索路径。包内布局必须保持根目录同名文件。
- UWP 不是现代 .NET RID 打包模型。不能把 `runtimes/win-x64/native` 的 NuGet 经验直接套到旧式 UWP Content；应为每个 UWP 架构生成独立 APPX。

### 6.3 其他平台

- 没有 CMake、Makefile、meson、Android `.csproj` 原生目标或非 Windows 构建脚本。
- C 核心原则上可移植；直接障碍主要是 `QQWP_API=__declspec(dllexport)`、`qqwp_exports.c` 的 `size_t`/Windows 分支、libwebp 源码获取与 MSVC 参数、旧 UWP 包装。
- Android 需要为 `android-arm64`、`android-x64` 等重新编译，并处理 NDK API level、16 KB page size（新设备）、`-fPIC`、符号可见性和 OpenMP/线程依赖；不能复制 Windows DLL。
- Linux/macOS 需要 `libwebp` 的 CMake/系统包集成与 `qqwp_native` 的 `linux-x64`/`osx-x64`/`osx-arm64` 产物；当前不存在。

## 7. CMake 改造建议

建议在上游之外的 QQBot 集成层建立独立原生构建，不要求修改 `.upstream`；若未来允许维护上游，再提交以下改造：

1. **工程边界**：`cmake_minimum_required` 明确版本；顶层添加 `qqwp_core` STATIC（核心/net/platform/micro-ecc）、`qqwp_native` SHARED（exports + libwebp）、`qqwp_selftest` 可执行；测试通过 `BUILD_TESTING`/`QQWP_BUILD_TESTS` 控制。
2. **语言与告警**：`C_STANDARD 99`、`C_EXTENSIONS OFF`、`/W4 /WX`（MSVC）与 `-Wall -Wextra -Werror -Wconversion -Wshadow`（GCC/Clang，第三方单独 target）；不要静默继承 `/wd4244 /wd4267 /wd4146`。
3. **ABI 检查**：CMake `check_type_size` 验证 `uint32_t=4`、`uint64_t=8`；C11 `_Static_assert` 或 MSVC 等价断言检查 `CHAR_BIT=8`、`sizeof(h1qq_material_cache)<=256`；生成导出清单并自动比对 10 个符号。
4. **平台导出宏**：统一为 Windows `__declspec(dllexport)`、GCC/Clang `__attribute__((visibility("default")))`；消费端头文件支持 dllimport；明确 `-fvisibility=hidden`。
5. **libwebp**：用 `FetchContent` 固定**完整 commit SHA**并校验 `URL_HASH`，或使用经审批的 vendored 源码/系统包；不下载到源码树。只启用 decode/demux，关闭不需要的 encoder、统计和示例；SSE2/SSE4.1/NEON 由 CMake 按架构和编译器检测。
6. **micro-ecc**：保持 secp256r1、压缩点关闭、`uECC_VLI_NATIVE_LITTLE_ENDIAN=0`；在 x86_64/ARM64 可选 words=8，但必须重跑全部向量与 ECDH 互操作；当前 words=4 是最保守基线。
7. **CRT 模型**：Windows UWP 明确 `/MD` 与 VCLibs 依赖；桌面可选 `/MT` 静态 CRT 以减少部署依赖，但必须清除 `QQWP_NODEFAULTLIB` 的误导分支并验证所有导入。不要承诺“零导入”，除非实际达成。
8. **测试**：CTest 注册核心 selftest、wrapper、ABI 导出检查、畸形输入与并发测试；CI 增加 ASan/UBSan（支持的桌面目标）与 valgrind；WebP 语料增加 alpha/animation/truncated/oversize。
9. **产物与安装**：`install(TARGETS qqwp_native LIBRARY ... RUNTIME ...)`；生成 `SBOM`、许可文件、`README` 与版本 JSON；输出架构、编译器、CRT 模型、libwebp commit、导出/导入清单。
10. **可复现性**：固定工具链版本、SDK、libwebp commit；禁止构建期无校验网络下载；记录源文件哈希和最终 DLL 哈希。

## 8. RID 加载策略

### 8.1 现代 .NET（QQBot 若采用）

- 托管 P/Invoke 使用无平台后缀的逻辑名，例如 `[DllImport("qqwp_native")]`；由 .NET 映射到 `qqwp_native.dll`、`libqqwp_native.so`、`libqqwp_native.dylib`。
- NuGet/目录布局使用 `runtimes/<rid>/native/`，例如 `win-x64`、`win-arm64`、`linux-x64`、`linux-arm64`、`osx-arm64`；Android 使用 `android-arm64`/`android-x64` 并确保 `.so` 进入 APK 的正确 ABI 目录。
- 发布时选完整 RID 或启用 RID graph；`self-contained` 不等于自动包含第三方 native 资产，必须显式列入。
- 首次加载做能力/版本自检；加载失败要区分 `DllNotFoundException`、`BadImageFormatException`、`EntryPointNotFoundException`，不要像 WebP 包装那样用宽泛 `catch` 全部吞掉。
- 若继续保留 `"qqwp_native.dll"`，Windows 可用，但会阻碍跨平台逻辑名解析；建议只在 UWP 兼容层保留旧名，在新层使用逻辑名。

### 8.2 现有 UWP

- 继续为 x64、ARM（以及未来 ARM64）分别构建 `APPX`，每个包只包含匹配架构的根目录 `qqwp_native.dll`。
- 在 MSBuild 中对缺失 DLL、错误 PE Machine、缺少导出、导入不在批准清单设置硬失败。
- 对 Debug/Release 都执行包内 P/Invoke smoke test；Release 必须覆盖 .NET Native，不能只测 Debug。
- 不应在 UWP 中依赖 NuGet RID 目录自动挑选原生 DLL；包布局和架构由 APPX 决定。

## 9. 各平台风险矩阵

| 平台 | 当前状态 | 主要风险 | 放行条件 |
| --- | --- | --- | --- |
| Windows x64 UWP | 有 DLL；有上游通过声明 | 动态 VCLibs/CRT；未本次加载验证；仅 x64 selftest | 包内 P/Invoke + 依赖检查 + Debug/Release 实测 |
| Windows ARM32 UWP | 有 DLL；有上游通过声明 | ARM 真机未验证；VCRUNTIME/除法辅助；工具链老旧 | ARM 设备/模拟器完整测试；导入和框架包核验 |
| Windows x86 UWP | 无产物 | 32 位调用约定、栈对齐、SDK/VCLibs 组合未测 | 单独构建与测试，不依赖 x64 结果 |
| Windows ARM64 UWP | 无产物 | micro-ecc 配置、SDK/VCLibs、ARM64 ABI 未适配 | 新工具链与独立测试矩阵 |
| Windows 桌面非 UWP | 未支持 | 当前 `/APPCONTAINER`、UWP CRT 依赖不能直接假设适用 | 独立桌面 target 与依赖模型 |
| Linux | 无产物 | 无 CMake、libwebp 集成、SONAME/可见性/系统 CRT | 全向量 + ASan/UBSan + 发行版包测试 |
| Android | 无产物 | NDK、16 KB page、ABI、熵源、APK `.so` 打包、JNI 边界均未处理 | NDK CI 双 ABI + 真机 + 并发/畸形输入 |
| macOS | 无产物 | 代码签名/公证、Hardened Runtime、universal binary、libwebp 构建 | universal x64/arm64 与导出检查 |

## 10. 合规与安全注意事项

### 10.1 许可与分发

- 根项目与 BBKH1-QQ 来源核心为 **GPL-3.0**；[LICENSE-UPSTREAM.txt][license-upstream] 与根 [LICENSE][license] 均在。分发二进制时需按 GPLv3 提供对应源码和构建脚本，保留修改声明；不能只发 DLL。
- micro-ecc 为 **BSD-2-Clause**，[LICENSE.txt][micro-license] 与 `Notices/micro-ecc-LICENSE.txt` 均在。二进制分发须在文档/材料中复现版权与免责声明。
- libwebp 为 **BSD-3-Clause**，`Notices/libwebp-COPYING.txt` 与 `Notices/libwebp-PATENTS.txt` 已在。构建下载的是外部源码，发行源码包应固定版本/提交并保留其完整许可与专利声明。
- GPL 覆盖的组合/链接边界、User Product 的 Installation Information、应用商店条款是否兼容，应由法律审查确认；本文件不构成法律意见。
- README 已声明非官方、无腾讯关联；QQ 名称/图标/协议标识存在商标与服务条款风险。不要将“技术可运行”表述为获得腾讯授权。

### 10.2 密码学与数据安全

- MD5、TEA、自定义 material 编码是为了兼容既有协议，不应当作现代安全原语推荐；尤其 TEA 不是 AEAD。
- ECDH 共享密钥仅取 secret 前 16 字节再做 MD5，是协议行为；不要改成更“安全”的 KDF，否则会破坏互操作。
- 当前 ECDH 并发问题、自定义 RNG、通用 C 侧信道风险和缺少形式化安全审计，均应在处理真实账号前解决或隔离。
- 原始网络包、GUID、token、登录票据和私钥属于敏感数据；测试日志只能记录长度、失败码与哈希，不能记录明文材料。

## 11. 建议的验收门禁

1. 修复或串行化 ECDH 全局 RNG；增加双线程/多线程压力测试与确定性结果验证。
2. 用固定 libwebp commit 重建，生成并审查 SBOM、导出表、导入表；更新 HANDOFF 的 7/10 导出与“零导入”描述。
3. 在 Windows CI 运行 x64 selftest，并分别部署 x64/ARM APPX，执行**实际 P/Invoke** smoke test；Release 覆盖 .NET Native。
4. 对 10 个导出做 PE Machine、导出集合、调用约定和最小/最大输入测试；缺失 DLL 必须让构建失败。
5. 增加 ASan/UBSan、WebP/TEA/ECDH/codec 模糊测试；修复发现的问题后再宣称内存安全。
6. 在新平台采用 CMake + RID 布局；Android 先完成 NDK/16 KB page/真机验证，不能复用 Windows 二进制。
7. 所有对外文档严格区分“静态审查”“上游声称通过”“本次实际运行通过”三种状态。

[core]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/core/core.c
[core-h]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/core/core.h
[codec]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/net/qq_codec.c
[crypto]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/net/qq_crypto.c
[energy]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/net/qq_energy.c
[cache]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/platform/material_cache.c
[refresh]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/platform/refresh_policy.c
[exports]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/qqwp_exports.c
[exports-h]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/qqwp_exports.h
[micro]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/third_party/micro-ecc
[micro-c]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/third_party/micro-ecc/uECC.c
[micro-platform]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/third_party/micro-ecc/platform-specific.inc
[micro-license]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/third_party/micro-ecc/LICENSE.txt
[selftest]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/core/selftest.c
[selftest-main]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/selftest_main.c
[build]: /root/workspace/QQBot/.upstream/QQWP/tools/build-native.ps1
[managed]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP/Services/Protocol/NativeCrypto.cs
[csproj]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP/QQWP.csproj
[handoff]: /root/workspace/QQBot/.upstream/QQWP/docs/HANDOFF.md
[gitignore]: /root/workspace/QQBot/.upstream/QQWP/.gitignore
[license]: /root/workspace/QQBot/.upstream/QQWP/LICENSE
[license-upstream]: /root/workspace/QQBot/.upstream/QQWP/src/QQWP.Native/LICENSE-UPSTREAM.txt
