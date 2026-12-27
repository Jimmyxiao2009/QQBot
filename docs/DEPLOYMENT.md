# QQBot 部署指南

本文以 Linux x64 Headless 为目标。Headless 是 self-contained 包，不需要安装 .NET SDK，也不包含 Avalonia。Windows/macOS 包当前均未做代码签名或公证。

## 1. Altare Ubuntu 26.04 x64 Sandbox：无需 root、systemd、Docker

以下命令全部在普通用户下执行。假设已下载 `qqbot-headless-linux-x64.tar.gz` 和对应的 `qqbot-headless-linux-x64.tar.gz.sha256`。

```sh
mkdir -p "$HOME/qqbot"
cd "$HOME/qqbot"
# 将上一目录下载的两个文件复制到这里后：
sha256sum -c qqbot-headless-linux-x64.tar.gz.sha256
tar -xzf qqbot-headless-linux-x64.tar.gz
cp config.altare.example.json qqbot.json
chmod 700 "$HOME/qqbot" "$HOME/qqbot/data" 2>/dev/null || true
chmod 600 qqbot.json
./qqbot version
./qqbot doctor --data-dir "$HOME/qqbot/data"
./qqbot config validate --config qqbot.json --data-dir "$HOME/qqbot/data"
```

`doctor` 应报告本机原生库可加载。若失败，先核对架构是否为 x64，不要跳过检查。

### 凭据存储

Altare 示例显式使用：

```json
{"credentialStore":"linux-keyfile","allowHeadlessKeyFile":true}
```

因此不依赖桌面 Secret Service、D-Bus 或 `secret-tool`。票据以 AES-256-GCM 加密后保存在 `data/security/`，Unix 权限为目录 0700、文件 0600。

**安全边界：** 加密密钥与密文位于同一数据目录。这能避免明文落盘，但不能防御同一 Linux 用户、root、恶意进程或完整数据备份的读取。它不是 TPM/安全芯片，也不等同于 OS keyring。请保护 `$HOME/qqbot/data` 和备份，不把 `credential.key` 与密文分开发给不可信方。默认 `platform` 在 Linux 上仍表示 Secret Service；无桌面会话时应使用上述显式配置。

### 扫码登录

```sh
./qqbot accounts login --account qq-test \
  --config "$HOME/qqbot/qqbot.json" \
  --data-dir "$HOME/qqbot/data" --timeout 180
```

CLI 会打印 `data/login-qrcodes/qq-test.png` 的路径和阶段，不打印二维码 token。用你有权使用的 QQ 手机版扫码，并在手机上完成所有人工确认/安全验证。二维码文件是临时敏感材料，不应上传到公网、OneBot 或日志。Alpha 尚需人工在登录成功后删除该 PNG：

如果 Sandbox 没有图形文件浏览器，可在本机另开终端下载临时 PNG（替换主机名和用户名）：

```sh
scp 'USER@SANDBOX:$HOME/qqbot/data/login-qrcodes/qq-test.png' ./qq-test.png
```

只在受信任的本机打开并扫码，完成后同时删除本机和 Sandbox 的副本。

```sh
rm -f "$HOME/qqbot/data/login-qrcodes/qq-test.png"
```

若命令显示二维码已过期，重新执行登录命令。超时只结束本地等待，不等于服务端挑战已取消。

### 后台运行、崩溃恢复与日志

```sh
./scripts/qqbotctl.sh start
./scripts/qqbotctl.sh status
./scripts/qqbotctl.sh logs 100
./scripts/qqbotctl.sh restart
./scripts/qqbotctl.sh stop
```

监督器使用 `nohup`、PID 文件和 `flock`，不需要 systemd。Host 异常退出后按 1、2、4…秒指数退避重启，最长 60 秒；正常停止时先阻止重启，再让 Host 处理 SIGTERM。单实例锁防止重复启动。数据目录跨进程重启保持，SQLite WAL 和原生票据仍由 Host 管理。

日志：

- 应用结构化日志：`data/logs/`，由 `logging.maxFileBytes` 和 `retainedFiles` 限制。
- 监督器输出：`data/supervisor.log`，超过 5 MiB 后在下一次启动检查时轮转为 `.1`。
- `qqbotctl.sh logs` 优先读取应用日志。

这不是开机自启服务；Sandbox 重启后需再次执行 `start`，或接入你已有的 Sandbox 任务计划。不要使用 root。

### 备份与恢复

先 `./scripts/qqbotctl.sh stop`，再一致地备份整个 `data/`（包括 SQLite、`security/credential.key`、加密票据和设备材料）及 `qqbot.json`。恢复时保持 0700/0600 权限。不要只复制 SQLite 或某一张票据。

## 2. OneBot 11 接入

默认正向 HTTP：

```text
http://127.0.0.1:5700
```

`config.altare.example.json` 只允许回环访问，不设置 Access Token。本机 OneBot 11 实现可直接连接，例如配置：

```json
{
  "type": "http",
  "host": "127.0.0.1",
  "port": 5700
}
```

反向 WebSocket 可把下面片段加入 `connections[0].oneBot.reverseWebSockets`：

```json
[{"id":"onebot-reverse","url":"ws://127.0.0.1:8080/ws","enabled":true}]
```

不同 OneBot 实现的字段名以该实现文档为准；先用 `get_status`、`get_login_info` 验证，不要预设真实账号在线。多账号必须使用独立入口或明确账号路由，不能共享有歧义的未认证入口。远程接入请使用 SSH 隧道、WireGuard 或 TLS 反向代理，并配置 Access Token；不要把管理 IPC 或二维码文件暴露到公网。

## 3. Docker（可选，不是 Altare 必需）

```sh
docker load -i qqbot-linux-x64.docker.tar
cp config.altare.example.json "$HOME/qqbot/data/config.json"
chmod 600 "$HOME/qqbot/data/config.json"
docker run -d --name qqbot --restart unless-stopped \
  --read-only --cap-drop=ALL --security-opt=no-new-privileges \
  --user "$(id -u):$(id -g)" \
  -v "$HOME/qqbot/data":/data \
  -p 127.0.0.1:5700:5700 \
  qqbot:0.1.0-alpha.1-linux-x64
```

`--user` 使用宿主机当前用户的 UID/GID，确保它仍可读写自己的 0700 数据目录；容器不需要 root。镜像默认从 `/data/config.json` 读取配置，因此运行前必须把配置文件放入该目录。

扫码仍需在有权限访问临时二维码文件的情况下进行。镜像不包含登录状态。

## 4. 跨网络扫码的限制与兼容方案

当前没有官方公开规则证明“扫码设备和被扫码设备必须同一 IP/局域网”。可以确认的是：新设备、异地或风险 IP 可能触发额外验证或拒绝；具体阈值未公开。相同公网出口有时能减少异常信号，但不是充分条件，公开项目也有统一出口后仍失败的案例。

当前 QQBot 的 SSO 是到 `msfwifi.3g.qq.com:8080` 的 TCP 直连，二维码握手访问 `keyrotate.qq.com`。仅设置 `HTTP_PROXY` 不会代理这条 TCP 连接。把二维码 PNG 转发到手机只改变展示，不改变登录出口。

兼容方案：

1. **推荐：本地协议端 + 私有隧道。** 在常用网络的小主机上运行 Host，手机直接扫本机二维码；远程业务通过反向 OneBot、SSH 隧道或 WireGuard 接入。远程应用不接触 QQ 票据。
2. **保留远程 Host：全流量统一出口。** 使用受信任 VPN/私有网络，使 SSO TCP、HTTPS 和媒体流量经同一出口，避免分流/DNS 泄漏。当前代码没有 QQ 专用 SOCKS/TUN 配置，需系统级网络实现，不能套用其他项目的环境变量。
3. **不支持的捷径：** 不轮换 IP、不伪造设备验证、不迁移其他协议实现的 keystore/session、不关闭账号保护。

完整证据和限制见 `docs/LOGIN-NETWORK.md`。

## 5. 验证状态

自动化 CI 可验证编译、单元/集成测试、原生向量、包结构、自包含启动、原生库加载、监督脚本和 Docker。**真实 QQ 扫码、票据恢复、断线重连、消息收发和长时间在线仍必须由授权用户真机验证，未验证前不得宣称成功。**
