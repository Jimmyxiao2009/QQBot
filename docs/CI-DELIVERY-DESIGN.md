# QQBot CI/CD、安全与发行设计

> 状态：设计方案，尚未实施。
> 事实核对日期：2026-12-26。
> 范围：QQBot 跨平台 .NET 10 / Avalonia OneBot 11 协议端，包含 managed 程序、CMake native 库、Desktop/Headless 发行物、Docker 与 systemd。
> 边界：本文没有执行 GitHub Actions、没有在本机编译、没有安装 SDK、没有下载大依赖、没有发布任何制品、没有连接真实 QQ 账号。

## 1. 结论与设计决策

1. **六个 RID 全部使用同架构 GitHub-hosted runner 原生构建和测试**：`win-x64`、`win-arm64`、`linux-x64`、`linux-arm64`、`osx-x64`、`osx-arm64`。当前 GitHub 已提供 Linux、Windows、macOS 的标准 arm64 runner，不再需要把 QEMU 作为 ARM64 的主路径。[S1][S2]
2. **managed 与 native 分离构建、统一组装**：CMake 先为当前 RID 生成 shared library 和 CTest 可执行文件；通过 `cmake --install` 安装到 RID 专属 staging 目录，再由打包步骤按 allowlist 复制到 Desktop 与 Headless publish 目录；随后 `dotnet publish --self-contained true` 生成两个应用。
3. **Desktop 与 Headless 都是 self-contained**：用户不需要预装 .NET。首版不启用 trimming、PublishSingleFile 或 NativeAOT，避免 native 库、序列化反射和 Avalonia 资源在未验证前被裁掉。
4. **Avalonia 12.2.x 可用于 net10.0**：12.2.2 于 2026-12-15 发布，NuGet 明确列出 `net10.0` 兼容；Avalonia 12 桌面最低支持 .NET 8，推荐目标为 .NET 10。[S6][S7][S8]
5. **PR 无密钥、无写权限；发布只允许手动触发**。最终发布作业进入受保护的 `release` environment，要求人工批准，并禁止触发者自批。
6. **代码签名当前未配置**：Windows Authenticode、Apple Developer ID、macOS notarization、Cosign/Sigstore 长周期密钥均未配置。首版只能标注为 unsigned，并以 SHA-256、SBOM 和 GitHub artifact attestation 提供完整性与来源证明；attestation 不等于代码签名，也不等于安全证明。[S10][S21]
7. **真实账号与真实 QQ 服务测试不在 CI 承诺内**。CI 只使用本地 fake OneBot 11 端点、回环 WebSocket、合成报文和固定测试向量。真实登录、消息投递、风控、长时间在线与真机 GUI 全部列为 Not Verified。

## 2. 当前仓库基线与待办约束

截至本次检查，`QQBot/` 下只有 `.upstream/QQWP` 上游参考代码，没有新的 QQBot .NET 10 项目、CMake 工程或 QQBot 专用 workflow。上游是 UWP/.NET Native 旧项目，不能直接当作 Avalonia 跨平台工程发布。[L1]

必须注意的上游现状：

- 上游 native 构建脚本会自动从 GitHub 下载 `libwebp v1.4.0`，**没有校验哈希**。[L2]
- 上游只提供 MSVC/UWP 的 x64 与 ARM 构建路径，没有 CMake 跨平台构建。[L2]
- 上游自带 C 自测向量和 WebP/MD5/TEA/ECDH 测试，可作为 native 回归素材，但必须重新纳入 CMake/CTest。[L3]
- 根目录 `global.json` 当前为 `10.0.100` + `latestFeature`，适合开发，不足以锁定发行构建。[L4]

因此，发行实现前必须完成：

- 建立 `QQBot/global.json` 并固定经过验证的 GA SDK 功能带；release 作业记录实际 `dotnet --info`。
- 建立 `native/CMakeLists.txt`、toolchain/预设和 CTest；移除构建期未校验下载。
- 所有第三方 native 依赖使用固定版本/提交与 SHA-256，或使用可锁定的系统包/vcpkg/Conan 方案。
- 生成并提交 `packages.lock.json`；所有 restore 使用 `--locked-mode`。
- 为 Desktop、Headless、Core、Tests 建立独立项目，native 输出路径由 RID 唯一确定。

## 3. 已核实的公开事实

| 主题 | 核实结果 | 来源 |
| --- | --- | --- |
| 标准 arm64 runner | Linux `ubuntu-24.04-arm`、Windows `windows-11-arm`、macOS `macos-15` 均为标准 GitHub-hosted runner | [S1][S2] |
| `-latest` 指向 | 当前 `ubuntu-latest` 为 Ubuntu 26.04，`windows-latest` 为 Windows Server 2025，`macos-latest` 为 arm64 macOS 26 | [S2] |
| Intel macOS | 必须显式使用 `macos-15-intel` 或 `macos-26-intel`；`macos-latest` 不是 Intel | [S1][S2] |
| Windows ARM64 工具链 | `windows-11-arm` 镜像包含 CMake 4.5.1、Windows SDK 和 .NET 10 SDK 10.0.405 | [S3] |
| setup-dotnet | 当前主版本为 v6；支持 `global-json-file`、`dotnet-version: 10.0.x`、`cache`、`cache-dependency-path` | [S4] |
| .NET RID | 六个目标 RID 都是便携/官方 RID：`win-x64`、`win-arm64`、`linux-x64`、`linux-arm64`、`osx-x64`、`osx-arm64` | [S5] |
| Avalonia 12.2 | 12.2.2 已发布；NuGet 显示 net10.0 兼容；桌面支持 Windows/macOS/Linux x64/ARM64 | [S6][S7][S8] |
| Linux Avalonia 依赖 | X11 基本包为 `libx11-6 libice6 libsm6 libfontconfig1`；Skia 默认按 glibc 构建，musl 需要定制 SkiaSharp | [S8] |
| artifact attestation | `actions/attest@v4` 可生成 provenance 或 SBOM attestation；需要 `id-token: write` 与 `attestations: write` | [S10][S22] |
| 私有仓库限制 | GitHub Docs 当前说明：Free/Pro/Team 的 artifact attestation 仅 public repository 可用；private/internal 需要 Enterprise Cloud | [S23] |
| 手动发布门禁 | Environment required reviewers 可要求人工批准，并可阻止 self-review | [S11] |
| Cache 安全 | cache 不签名；低信任触发默认只读，任何能读 cache 的人都可能受到缓存投毒影响 | [S13] |
| CodeQL | 支持 C/C++、C# 和 GitHub Actions；C/C++ 与 C# 支持 `build-mode: none` | [S14] |
| NuGet audit | .NET 10 默认审计 transitive package；应显式设置 `NuGetAuditMode=all` | [S15] |
| 格式检查 | `dotnet format --verify-no-changes` 在需要修改时返回非零退出码 | [S16] |
| Docker multi-platform | Buildx 支持多平台；QEMU 是模拟路径，也可以使用多个原生节点或交叉编译 | [S17] |

## 4. Runner 能力与六平台矩阵

### 4.1 发行矩阵

| RID | `runs-on` | 原生性 | Desktop 发行物 | Headless 发行物 | 本机运行验证 |
| --- | --- | --- | --- | --- | --- |
| `win-x64` | `windows-2025` | x64 原生 | ZIP（未来可加未签名 MSIX/NSIS） | ZIP | native CTest、Headless 回环集成、`--version`/`--self-test` |
| `win-arm64` | `windows-11-arm` | ARM64 原生 | ZIP | ZIP | native CTest、Headless 回环集成、PE architecture 检查 |
| `linux-x64` | `ubuntu-24.04` | x64 原生 | TAR.GZ | TAR.GZ + Docker amd64 | CTest、ASan/UBSan、Headless、容器 smoke |
| `linux-arm64` | `ubuntu-24.04-arm` | ARM64 原生 | TAR.GZ | TAR.GZ + Docker arm64 | CTest、ASan/UBSan、Headless、容器 smoke |
| `osx-x64` | `macos-15-intel` | Intel 原生 | 未签名 `.app` ZIP | TAR.GZ | native CTest、Headless、Mach-O architecture 检查 |
| `osx-arm64` | `macos-15` | Apple Silicon 原生 | 未签名 `.app` ZIP | TAR.GZ | native CTest、Headless、Mach-O architecture 检查 |

选择说明：

- 不使用泛化的 `*-latest` 作为发行 RID 映射，避免镜像升级悄悄改变架构。
- macOS 15 系列已公告于 2027-08-02 开始弃用、2027-11-29 退役；`osx-x64` 必须在该日期前迁移到 `macos-26-intel`、universal 构建或自托管 Intel runner。[S24]
- Windows 的 `windows-2025-vs2026` 与 `windows-11-vs2026-arm` 标签已进入弃用过渡；使用不带 VS 年份的 `windows-2025` 和 `windows-11-arm`。[S3][S24]
- 公开仓库标准 runner 资源可参考 GitHub 文档；私有仓库的 CPU/内存配额不同，不应把公开仓库规格当作私有仓库 SLA。[S1]

### 4.2 ARM64 模拟与原生的边界

**首选原生 runner**，原因：

- 六个 RID 都能在匹配架构上编译并执行 native CTest。
- 避免 QEMU 下 `.NET`、Skia、OpenGL/EGL、fork/exec、信号和系统调用差异。
- 避免社区 Action 只提供 x64 二进制导致 `exec format error`；GitHub 官方 Actions 当前兼容 arm64 runner，但第三方 Action 需逐个确认。[S1]

**允许的降级路径**：

- Linux 交叉编译只证明“能生成目标文件”，不证明目标程序可运行。
- QEMU user-mode 官方支持 Linux/BSD 用户态目标，不支持 Windows/macOS GUI，也不是硬件性能或驱动验证。[S18]
- Docker 多架构在单 x64 runner 上可通过 QEMU 构建，但会显著变慢，且不能替代原生容器 smoke。[S17]
- Windows on ARM 的 x64 仿真、macOS Rosetta 不能作为 ARM64 原生正确性证据。
- 若未来取消某个原生 runner，必须把对应平台标记为 **Cross-built / Not runtime verified**，不得自动满足发行门禁。

## 5. 构建契约

### 5.1 工具链固定

- .NET SDK：`global.json` 固定 GA 版本；`setup-dotnet@v6` 使用 `global-json-file`，同时记录解析出的 SDK 版本。
- Avalonia：所有 `Avalonia.*` 包保持同一版本；初始候选 `12.2.2`，升级必须经过依赖审查和六平台矩阵。
- CMake：记录 `cmake --version`；Windows 使用 Visual Studio generator 和显式 `-A x64|ARM64`，Linux/macOS 使用 Ninja。
- C/C++ 编译器：记录 MSVC/Clang/GCC 完整版本；release 不允许静默换编译器。
- NuGet：`RestorePackagesWithLockFile=true`，CI 使用 `dotnet restore --locked-mode`。
- 第三方源码：固定 tag/commit 与 SHA-256；禁止 `FetchContent` 在无校验情况下跟随浮动分支。

### 5.2 Native 构建

每个 RID  job 执行等价于：

```bash
cmake -S native -B out/native -G Ninja \
  -DCMAKE_BUILD_TYPE=Release \
  -DCMAKE_INSTALL_PREFIX="$PWD/stage/native/$RID" \
  -DQQBOT_TARGET_RID="$RID"
cmake --build out/native --config Release --parallel
ctest --test-dir out/native -C Release --output-on-failure
cmake --install out/native --config Release
```

Windows 使用镜像中已安装的 Visual Studio generator；generator 名称由 `cmake --help` 检查后固定，并记录到 `BUILD-INFO.json`，不在 workflow 中硬编码可能退役的 VS 年份：

```powershell
cmake -S native -B out/native -G "<installed-Visual-Studio-generator>" -A x64
cmake --build out/native --config Release
ctest --test-dir out/native -C Release --output-on-failure
```

ARM64 将 `-A x64` 改为 `-A ARM64`。CMake 文档确认 VS generator 支持 `x64`、`ARM64` 等平台值。[S19]

Native 输出约定：

- Windows：`qqbot_native.dll`
- Linux：`libqqbot_native.so`
- macOS：`libqqbot_native.dylib`

输出先安装到 `stage/native/$RID`，再由打包步骤按 allowlist 复制到 `stage/desktop/$RID` 和 `stage/headless/$RID`；不允许 managed 项目从 `bin/` 或上一次构建中复制 native 文件。

### 5.3 Managed publish

Desktop 与 Headless 分别执行：

```bash
dotnet publish src/QQBot.Desktop/QQBot.Desktop.csproj \
  -c Release -r "$RID" --self-contained true \
  -p:UseAppHost=true -p:DebugType=None -p:DebugSymbols=false \
  -o "stage/desktop/$RID"

dotnet publish src/QQBot.Headless/QQBot.Headless.csproj \
  -c Release -r "$RID" --self-contained true \
  -p:UseAppHost=true -p:DebugType=None -p:DebugSymbols=false \
  -o "stage/headless/$RID"
```

首版约束：

- 不启用 `PublishTrimmed`、`PublishSingleFile`、`PublishAot`、`PublishReadyToRun`；如后续启用，必须新增独立矩阵并验证 native 库加载和序列化。
- 不在 release 中输出 PDB、本地路径、`.env`、配置目录、SQLite/状态文件、日志、缓存或测试数据。
- 版本号来自受保护 tag，不使用 runner 时间或不可复现的本地版本。
- 发布目录采用 allowlist 打包，而不是“排除几个敏感目录”。

## 6. GitHub Actions 工作流设计

建议拆分以下工作流；名称可调整，但职责不能合并：

| 工作流 | 触发 | 权限 | 产物 |
| --- | --- | --- | --- |
| `ci.yml` | `pull_request`、push 到 main | `contents: read` | 测试报告、格式/扫描报告 |
| `native-matrix.yml` | main、schedule、手动预检 | `contents: read` | 六 RID native/publish 预览 artifact |
| `security.yml` | PR、main、每周 schedule | 默认 read；CodeQL job 单独 `security-events: write` | CodeQL、依赖、secret、SBOM 报告 |
| `container.yml` | PR、main、schedule | read；禁止 PR push registry | 本地镜像 smoke 结果、扫描报告 |
| `release.yml` | 仅 `workflow_dispatch`，输入受保护 tag | build read；attest job 仅 OIDC/attestation write；draft job `contents: write`；最终 job 单独提升 | draft release、最终 release、GHCR digest |

### 6.1 触发与信任边界

- 禁止使用 `pull_request_target` 执行 fork 代码。
- fork PR 不提供 secrets、不写 cache、不上传公开 release、不推 registry。
- PR 的测试账号、token、OneBot 端点全部是本地合成值。
- tag push 不自动发布；只允许手动 dispatch 进入 `release.yml`。
- schedule 只做维护扫描和完整矩阵，不创建 release。

### 6.2 必需的 CI 检查

1. **静态与格式**：`actionlint`、`zizmor`、YAML/JSON 校验、Markdown lint、`git diff --check`、`dotnet format --verify-no-changes`。
2. **Managed 测试**：Ubuntu/Windows/macOS 三 OS；单元测试、OneBot 11 契约测试、HTTP/WebSocket 回环集成、取消/重连/重复消息/鉴权/日志脱敏测试。
3. **Native 测试**：六 RID CTest；Linux x64/ARM64 ASan+UBSan；固定协议向量、边界长度、非法输入、WebP 解码、MD5/TEA/ECDH 自测。
4. **构建矩阵**：六 RID Desktop + Headless self-contained publish；解压后运行 Headless `--version` 与 `--self-test`。
5. **制品检查**：文件名、RID、架构、哈希、禁止文件、SBOM、license notices、`SHA256SUMS`。
6. **安全扫描**：CodeQL、NuGet audit、native 依赖漏洞扫描、secret scan、license review、container scan。

### 6.3 PR 与发行矩阵的层级

- **PR 必需**：静态检查、managed 三 OS、native x64 三 OS、Linux x64 sanitizer、fake OneBot 集成。
- **main/nightly**：六 RID 完整 native + publish，提前发现 ARM64 回归。
- **release**：六 RID 全部重新从受保护 tag 构建，不使用 main 的旧 artifact；`fail-fast: false`，任何一个 RID 失败都阻断。

## 7. 缓存设计

缓存是性能优化，不是可信输入。

| 缓存 | Key 组成 | 说明 |
| --- | --- | --- |
| NuGet global packages | lockfile hash + RID + SDK major | `setup-dotnet` 的 `cache: true` + `cache-dependency-path`；restore 使用 `--locked-mode` [S4] |
| CMake 第三方依赖 | OS + arch + compiler + dependency lock hash | 只缓存解压并校验后的依赖，不缓存 secrets |
| ccache | OS + arch + compiler 完整版本 + build flags | Linux/macOS 使用 `CMAKE_C_COMPILER_LAUNCHER=ccache`；只缓存编译，不缓存链接 [S20] |
| Docker BuildKit | Dockerfile + base digest + scope | `type=gha,scope=qqbot-<arch>`；按架构隔离 |

安全要求：

- fork PR 显式使用只读 cache；不得为了提速覆盖为 write。
- 缓存 key 必须包含编译器、架构、CMake 配置和依赖锁哈希，避免跨架构污染。
- 不缓存 SDK 安装目录、token、NuGet.config、QQ 状态、日志、数据库或 publish 目录。
- cache restore 后仍执行完整测试；缓存命中不能跳过安全扫描。
- GitHub cache 不签名，可能被投毒；发布作业应从干净 runner 重新 restore/build，不能把 PR cache 当作发行输入。[S13]

## 8. 测试矩阵与可验证内容

### 8.1 自动化测试

| 层 | 内容 | 外部网络 |
| --- | --- | --- |
| Native unit | CTest、协议/加密/编码固定向量、畸形长度、边界值 | 无 |
| Managed unit | OneBot 11 数据模型、事件/动作映射、消息段、配置、状态机 | 无 |
| 协议契约 | HTTP、正向 WS、反向 WS、echo、鉴权、错误码、心跳、重连 | 仅回环 |
| 集成 | 启动 Headless → 连接 fake OneBot → 收发合成事件 → 优雅退出 | 仅回环 |
| 安全 | token 脱敏、日志不记录消息正文、路径遍历、超大 payload、限流 | 无 |
| 包装 | 解压、权限、apphost、native 加载、`--version`、`--self-test` | 无 |
| 容器 | 非 root、只读根文件系统、健康检查、数据卷、端口绑定 | 无 |
| 静态 | CodeQL C/C++/C#/Actions、依赖、secret、license、SBOM | 包数据库/GitHub API |

### 8.2 真实验证与 Not Verified 的边界

**可以在 CI 中真实验证**：

- 每个 RID 的 managed 与 native 是否编译成功。
- native 二进制架构是否与 RID 一致。
- CTest、managed test、回环集成是否通过。
- 自包含包是否能在匹配 runner 上启动并加载 native 库。
- Docker 镜像是否在匹配架构上以非 root、只读根文件系统运行。
- 包内是否含禁用文件、依赖清单是否完整、哈希是否一致。
- 是否生成可验证的 provenance/SBOM attestation（取决于仓库可见性与计划）。

**必须标注 Not Verified**：

- 真实 QQ 登录、扫码、会话恢复、消息收发、风控与服务端兼容性。
- 真实用户长期在线、断网恢复、进程守护、资源泄漏与数周稳定性。
- Desktop GUI 的视觉、字体、输入法、多显示器、GPU 驱动和实际交互。
- Apple Gatekeeper/notarization、Windows SmartScreen/签名信任链。
- 未配置签名的 Windows/macOS 安装体验。
- QEMU 下的性能、时序、信号与硬件相关行为。
- 生产 systemd 开机自启、权限、SELinux/AppArmor 与真实部署升级。

## 9. 打包、artifact 与 SBOM

### 9.1 命名

```text
qqbot-<version>-<rid>-desktop-unsigned.zip
qqbot-<version>-<rid>-desktop-unsigned.tar.gz
qqbot-<version>-<rid>-headless-unsigned.zip
qqbot-<version>-<rid>-headless-unsigned.tar.gz
SHA256SUMS
SBOM-<version>.cdx.json
BUILD-INFO.json
TEST-RESULTS.xml
```

- Windows 使用 ZIP；Linux/macOS 使用 TAR.GZ；macOS Desktop 为 `.app` 后压 ZIP。
- 文件名中的 `unsigned` 在配置真实签名前不得移除。
- `BUILD-INFO.json` 记录 commit、tag、workflow run、SDK、编译器、CMake、RID、runner 镜像、依赖锁哈希和签名状态。
- `SHA256SUMS` 不包含自身；在全部最终文件生成后一次性计算。

### 9.2 Artifact 策略

- CI artifact 保留 14 天，release candidate 保留 30 天，正式 release asset 由 GitHub Releases 保存。
- 每个 RID 单独上传，避免同名覆盖；`if-no-files-found: error`。
- 上传前执行 allowlist 检查，拒绝 `.env`、`.db`、`.sqlite`、`config.json`、`logs/`、`cache/`、`bin/`、`obj/`。
- 最终发布作业重新下载同一 workflow run 的 artifact，核对数量、哈希、RID 和测试报告，再组装 release。
- 不把 nightly 或 PR artifact 直接提升为正式 release。

### 9.3 SBOM 与 attestation

- 每个发布包生成 CycloneDX SBOM，覆盖 NuGet、CMake/native 依赖和容器 base image。
- 生成 SBOM 不等于完整漏洞扫描；无法识别的 native 包必须列入人工审查或 Not Verified。
- 在最终发布作业使用 `actions/attest@v4`：先以 provenance 模式对最终包与 `SHA256SUMS` 生成 attestation，再以 `sbom-path` 对 SBOM 生成 SBOM attestation。[S22]
- attestation 需要 `id-token: write`、`attestations: write`；私有仓库是否可用必须先确认 GitHub 计划。[S10][S23]
- 启用 immutable releases，并先创建 draft、上传全部 asset，再人工发布；正式发布后 tag 与 asset 不可修改。[S21]

## 10. Docker 与 systemd

### 10.1 Docker 镜像

- 目标平台：`linux/amd64` 对应 `linux-x64`，`linux/arm64` 对应 `linux-arm64`。
- 使用 multi-stage：固定 digest 的 .NET 10 SDK 构建 → 固定 digest 的 runtime-deps 运行 → 复制 self-contained Headless。
- 默认非 root，使用 Microsoft 镜像提供的 `app` 用户或固定 UID/GID。[S25]
- 默认 `--read-only`、`--cap-drop=ALL`、`--security-opt=no-new-privileges`，只挂载数据卷和必要 tmpfs。
- 不挂载 `/var/run/docker.sock`，不使用 `privileged`，不暴露 Docker API。
- OneBot 默认绑定回环地址；对外暴露必须经显式配置和反向代理。
- 构建时设置 `--platform=$TARGETPLATFORM`，禁止在最终镜像中遗留 SDK。
- OCI labels 记录 source、revision、version、licenses、base digest。
- CI 在 x64 与 ARM64 原生 runner 分别 `load: true` 后运行容器 smoke；最终多架构 manifest 只在人工批准后构建/推送。
- 若采用单 runner QEMU 构建多架构，只作为最终打包路径，不能替代前面的原生容器 smoke。[S17]
- 镜像扫描使用 Trivy/Grype/Docker Scout 至少一种，high/critical 阻断；扫描失败或数据库过期不得显示为 clean。

### 10.2 systemd

建议单元要点：

```ini
[Service]
User=qqbot
Group=qqbot
StateDirectory=qqbot
StateDirectoryMode=0700
ExecStart=/opt/qqbot/QQBot.Headless --config /etc/qqbot/config.json
Restart=on-failure
RestartSec=5
NoNewPrivileges=true
PrivateTmp=true
ProtectSystem=strict
ProtectHome=true
CapabilityBoundingSet=
AmbientCapabilities=
RestrictAddressFamilies=AF_UNIX AF_INET AF_INET6
UMask=0077
```

- `ProtectSystem=strict` 下只允许 `StateDirectory`/`ReadWritePaths` 写入。[S26]
- 不默认启用 `MemoryDenyWriteExecute=true`：常规 .NET JIT 可能受限；只有 NativeAOT 验证通过后再考虑。
- 不默认启用激进的 `SystemCallFilter`：必须先在目标发行版验证 .NET、Skia、DNS 和 TLS。
- CI 可执行 `systemd-analyze verify`；真实开机、SELinux/AppArmor、升级回滚仍为 Not Verified。
- 配置、状态和日志分离；配置权限 `0600`，状态目录 `0700`；日志默认不记录 token 和消息正文。

## 11. 安全与供应链控制

### 11.1 工作流安全

- 顶层 `permissions: contents: read`；只有需要上传 CodeQL 的 job 授予 `security-events: write`。
- 第三方 Action 固定完整 commit SHA，并附版本注释；Dependabot 每周更新 `github-actions`。[S12]
- 使用 `zizmor` 检查未固定 Action、危险触发、权限过大、脚本注入和缓存投毒模式。
- 不在 `run:` 中直接插入 issue title、branch name 等不可信文本。
- 发布 environment 限制 tag/分支，设置 required reviewers 与 prevent self-review。[S11]
- 发布密钥只存在于最终 job；build/PR job 不接触签名证书或 registry 密码。

### 11.2 代码与依赖扫描

- CodeQL：`c-cpp`、`csharp`、`actions`；PR 与每周 schedule。C/C++ 和 C# 可先使用 `build-mode: none`，若覆盖率不足再改 manual build。[S14]
- NuGet：`NuGetAudit=true`、`NuGetAuditMode=all`，并运行 `dotnet list package --vulnerable --include-transitive`。[S15]
- Dependency Review：PR 引入 high/critical 漏洞即失败；license allowlist 至少覆盖项目实际使用的 GPL-3.0、BSD、MIT 等，新增 license 必须人工审查。
- Native：固定依赖锁、生成 SBOM、运行 OSV/Trivy/Grype；NuGet audit 不覆盖 C/C++ 依赖。
- Secret：GitHub secret scanning + push protection 作为仓库设置；CI 额外运行 gitleaks 扫描当前树与完整历史。
- 格式：`dotnet format --verify-no-changes` 和 `git diff --check` 为必需检查。[S16]
- Scorecard/OpenSSF 检查每周运行；初始作为报告，阈值稳定后再改为阻断。

### 11.3 敏感信息与测试数据

- CI 禁止真实 QQ 账号、cookie、token、二维码、原始网络包和用户消息。
- 测试配置使用合成 token 和本地 fake OneBot 服务。
- 日志统一脱敏；测试失败时不打印完整配置或消息正文。
- 上传 artifact 前扫描秘密和禁用路径；release 前再次扫描最终包。
- 不上传 `~/.config`、应用数据目录、数据库、缓存、SSH key、NuGet 认证配置或 runner 环境变量。

## 12. 代码签名状态

| 目标 | 当前状态 | 后果 | 启用条件 |
| --- | --- | --- | --- |
| Windows Authenticode | 未配置 | EXE/DLL 无 Publisher；SmartScreen 可能警告 | 受保护证书或 HSM、签名服务、时间戳、签名后验证 |
| macOS Developer ID | 未配置 | `.app` 未签名或仅 ad-hoc；其他机器可能被 Gatekeeper 阻止 | Apple Developer 账号、Developer ID Application 证书、entitlements |
| macOS notarization | 未配置 | 不能声称 notarized | notarytool 凭据、hardened runtime、staple 验证 [S9] |
| Linux 包签名 | 未配置 | 仅 SHA-256 + attestation | 发行方 GPG/keyless 策略与公钥分发 |
| 容器镜像签名 | 未配置 | 仅 registry digest + GitHub attestation | Cosign/keyless 或组织签名策略 |
| Git commit/tag 签名 | 未配置 | tag 完整性依赖 GitHub 保护规则 | 维护者签名密钥与验证规则 |

在签名启用前，release notes 必须明确写：

> Windows/macOS packages are unsigned. Verify SHA-256 and GitHub artifact attestation. No code-signing or notarization trust is claimed.

## 13. 手动发行门禁

### 13.1 仓库设置

- 分支保护/ruleset：main 必须通过 CI、native matrix、security、dependency review。
- 限制 tag `v*` 的创建与移动；正式 tag 指向已验证 commit。
- 创建 `release` environment：required reviewers、prevent self-review、限制分支/tag。
- 启用 immutable releases；启用 secret scanning push protection、dependency graph、Dependabot。[S21]

### 13.2 发布流程

1. 维护者手动 dispatch `release.yml`，输入已存在的 `vX.Y.Z` tag；工作流校验 `github.ref`、tag 格式、commit、CHANGELOG、版本和锁文件。
2. 六个 RID 从该 tag 全新构建；build job 无写权限、无发布密钥。
3. 运行完整测试、扫描、包装和架构检查，生成 SBOM；由独立 attest job 仅授予 `id-token: write`/`attestations: write` 生成包级 attestation。
4. `draft` job 使用 `contents: write` 创建/更新 **draft release**，上传全部 asset 与 `SHA256SUMS`，不发布、不推 GHCR。
5. 人工审查 draft：版本、平台完整性、测试报告、SBOM、漏洞例外、签名状态和 Not Verified 清单。
6. 批准 `release` environment 后，`publish` job：
   - 重新下载同一 run 的 artifact 并校验；
   - 构建/推送版本化多架构镜像，记录不可变 digest；
   - 为镜像生成 attestation；
   - 发布 draft release；
   - 输出 release URL、镜像 digest、校验和与验证命令。
7. 任何失败都保持 draft 或中止；不得绕过失败检查手工上传二进制。

### 13.3 回滚与补发

- 正式 release 和 tag 不可修改；修复必须发布新版本。
- 容器回滚使用上一个已知 digest，不使用可变的 `latest`。
- 密钥泄露时立即使 registry/API 凭据失效，并按事件流程处理；不得只删除日志。
- 漏洞例外必须记录 GHSA/CVE、影响、补偿控制、负责人和到期时间；不能静默 allow。

## 14. 验收清单

实施后，只有全部满足才可声称“发行流水线已验证”：

- [ ] 六个 RID 均在匹配架构 runner 上完成 native CTest 与 self-contained publish。
- [ ] Headless 包在匹配平台完成解压、启动、native 加载和 `--self-test`；Desktop 包完成解压、架构与 bundle 结构检查，GUI 交互另行标注验证状态。
- [ ] 所有第三方依赖锁定，native 下载有 SHA-256，无构建期浮动下载。
- [ ] NuGet、native、容器、secret、license、CodeQL 扫描有报告且门禁生效。
- [ ] SBOM、`SHA256SUMS`、`BUILD-INFO.json` 与最终包一致。
- [ ] artifact attestation 在仓库可见性/计划允许时成功生成并可验证。
- [ ] 手动 environment 批准生效，触发者不能自批。
- [ ] draft release 审核后发布，immutable release 生效。
- [ ] Docker amd64/arm64 原生 smoke 通过，最终 digest 记录在 release notes。
- [ ] 未配置签名与 Not Verified 项在 release notes 中明确披露。
- [ ] 没有真实账号、真实 token 或真实用户数据进入 CI。

## 15. 来源

### 本地证据

- [L1] `QQBot/.upstream/QQWP/README.md`、`src/QQWP/QQWP.csproj`：上游为 UWP 旧项目。
- [L2] `QQBot/.upstream/QQWP/tools/build-native.ps1`：自动下载未校验 libwebp，MSVC/UWP 构建路径。
- [L3] `QQBot/.upstream/QQWP/src/QQWP.Native/selftest_main.c`、`core/selftest.c`：native 自测素材。
- [L4] `global.json`：`10.0.100` + `latestFeature`。

### 公开证据

- [S1] GitHub Docs, *GitHub-hosted runners reference*: <https://docs.github.com/en/actions/reference/runners/github-hosted-runners>
- [S2] actions/runner-images, *Available Images*: <https://github.com/actions/runner-images>
- [S3] Windows 11 VS2026 Arm64 runner image: <https://github.com/actions/runner-images/blob/main/images/windows/Windows11-VS2026-Arm64-Readme.md>
- [S4] actions/setup-dotnet README: <https://github.com/actions/setup-dotnet/blob/main/README.md>
- [S5] Microsoft Learn, *.NET RID catalog*: <https://learn.microsoft.com/en-us/dotnet/core/rid-catalog>
- [S6] Avalonia, *What's new in Avalonia 12.2*: <https://avaloniaui.net/blog/release-12-2>
- [S7] Avalonia 12.2.2 release: <https://github.com/AvaloniaUI/Avalonia/releases/tag/12.2.2>
- [S8] Avalonia Docs, *Supported platforms*: <https://docs.avaloniaui.net/docs/supported-platforms>
- [S9] Avalonia Docs, *macOS deployment*: <https://docs.avaloniaui.net/docs/deployment/macos>
- [S10] GitHub Docs, *Artifact attestations*: <https://docs.github.com/en/actions/concepts/security/artifact-attestations>
- [S11] GitHub Docs, *Deployments and environments*: <https://docs.github.com/en/actions/reference/workflows-and-actions/deployments-and-environments>
- [S12] GitHub Docs, *Secure use reference*: <https://docs.github.com/en/actions/reference/security/secure-use>
- [S13] GitHub Docs, *Dependency caching*: <https://docs.github.com/en/actions/concepts/workflows-and-actions/dependency-caching>
- [S14] GitHub Docs, *CodeQL for compiled languages*: <https://docs.github.com/en/code-security/concepts/code-scanning/codeql/codeql-for-compiled-languages>
- [S15] Microsoft Learn, *Auditing package dependencies*: <https://learn.microsoft.com/en-us/nuget/concepts/auditing-packages>
- [S16] Microsoft Learn, *dotnet format*: <https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-format>
- [S17] Docker Docs, *Multi-platform image with GitHub Actions*: <https://docs.docker.com/build/ci/github-actions/multi-platform>
- [S18] QEMU, *User space emulator*: <https://www.qemu.org/docs/master/user/main.html>
- [S19] CMake, *CMAKE_GENERATOR_PLATFORM*: <https://cmake.org/cmake/help/latest/variable/CMAKE_GENERATOR_PLATFORM.html>
- [S20] ccache manual: <https://ccache.dev/manual/latest.html>
- [S21] GitHub Docs, *Immutable releases*: <https://docs.github.com/en/code-security/concepts/supply-chain-security/immutable-releases>
- [S22] actions/attest v4 README: <https://github.com/actions/attest/blob/v4/README.md>
- [S23] GitHub Docs, *GitHub security features*: <https://docs.github.com/en/code-security/getting-started/github-security-features>
- [S24] runner-images issue #15456, macOS 15 retirement: <https://github.com/actions/runner-images/issues/15456>
- [S25] Microsoft Learn, *.NET container users*: <https://learn.microsoft.com/en-us/dotnet/core/containers/publish-configuration>
- [S26] systemd.exec manual: <https://freedesktop.org/software/systemd/man/latest/systemd.exec.html>
