# QQBot.Host

`net10.0` composition root for account supervision, secure persistence, bounded resources/logs and local management IPC. QQ authentication and OneBot serving are injected; this project never emulates either protocol.

## Composition

```csharp
var builder = new HostApplicationBuilder(configPath, dataDirectory)
    .UseProtocolFactory((runtime, accountId) => /* real IQQProtocol */)
    .AddConnectionFactory(runtime => /* UnifiedOneBotConnection */)
    .UseNativeDiagnostics(() => /* actual native self-check */);
await using var host = builder.Build();
await host.StartAsync();
```

Without `UseProtocol`/`UseProtocolFactory`, account startup reports `QQ protocol is not configured` and enters `Faulted`; no online result is fabricated. `HostRuntime.Snapshot()` and `Diagnostics()` expose actual configuration/storage/protocol state. Native status is `not_configured` unless a real diagnostics provider is registered.

## Persistence and security

- Configuration is strict JSON (unknown and case-insensitive duplicate properties rejected), environment-overridden and atomically replaced. Credentials/tokens are not valid configuration fields.
- Account directories live under `<data>/storage/accounts/<id>`. SQLite uses WAL, busy timeout and versioned schema migrations. Login sessions persist only a secure-store credential reference.
- Credential backends: Windows DPAPI CurrentUser, macOS Keychain `security`, Linux Secret Service `secret-tool`, and explicitly enabled Linux headless AES-GCM key-file storage. The headless mode requires `security.allowHeadlessKeyFile=true`; its key and encrypted files are owner-only and permissions are checked.
- Management uses one 32-byte installation token in an owner-only file, SHA-256 digests with `CryptographicOperations.FixedTimeEquals`, first-frame auth, 1 MiB JSONL frames, idle timeout and a bounded client count. Unix socket mode is owner-only. Non-loopback TCP management is rejected.
- Desktop write-only connection access tokens are stored in dedicated owner-only token files, never in JSON or RPC results. Account credentials use the secure credential store.

## Resource and logging rules

`SafeResourceLoader` accepts only allow-listed local roots, bounded Base64 (`base64://`, `base64:`, `data:application/octet-stream;base64,`) and public default-port HTTPS. It rejects userinfo, private/loopback/link-local/metadata addresses, validates every redirect, uses no cookies, and pins validated DNS IPs in `ConnectCallback` while retaining the original TLS host/SNI. Reads are size-bounded with an overall timeout.

Structured logs are bounded in memory and by rotating file count/size. Tokens, cookies, authorization values and sensitive URL queries are redacted. Message bodies are not logged by the Host. Live events/log channels use `DropOldest`.

## Management compatibility

`accounts.list`, `connections.list` and `logs.query` return `{ accounts }`, `{ connections }` and `{ entries }` respectively. Desktop shorthand `connections.save` accepts `{connection:{id,kind,target,accountId,enabled,accessToken}}`; `http`/`forward`, `reverse` and `post` map to Forward, reverse WebSocket and HTTP POST configuration. Reverse WebSocket entries support `Mode=universal|api|events`.

Authenticated notifications: `account.state`, `account.login-challenge`, `connection.state`, `log`, `metrics`, `onebot.event`. QR data is exposed as `qrCodePngBase64`; `QrToken` is never published.

Retry semantics differ by target: account and reverse-WebSocket `MaxAttempts=0` means unlimited automatic reconnect; HTTP POST `MaxAttempts=0` means no retry and is limited to `0..10`, preventing indefinite head-of-line blocking or duplicate delivery.

## Real limitations / integration responsibilities

- `IQQProtocol` is supplied by the CLI/application. A real protocol must emit `StateChangedBotEvent` on disconnect/session expiry and throw `LoginFailedException` for rejected credentials. Without those signals the supervisor cannot infer disconnection; polling is intentionally not used.
- OneBot listeners and reverse targets are supplied by `IOneBotConnection`/`UnifiedOneBotConnection`. If none is registered, connection state is `not_configured` and start/save commands return errors. Unified connections are single-start in v1: after `Stop`, recreate the Host to start again.
- The account supervisor is the sole consumer of `IQQProtocol.Events`. It synchronously invokes the registered per-account `IAccountEventPublisher.TryPublish`; projectors must implement that interface (or feed an account event hub) rather than reading `HostRuntime.Events` or the protocol reader.
- Multiple active connection hosts for one account must share one account event hub; each endpoint leases its own reader. `HostRuntime.Events` is reserved for management notifications and diagnostics.
- Windows named-pipe transport is not implemented; the default management endpoint on Windows is loopback TCP `127.0.0.1:6700`. Unix supports `pipe:<name>` (`Path.GetTempPath()/name.sock`) and `unix:<absolute-path>`.
- Runtime credential-store provider processes (`security`/`secret-tool`) depend on the OS service being available; unavailable providers fail explicitly rather than falling back silently.
- Local-file authorization checks canonical paths, but a concurrently replaced file/symlink after validation is a residual filesystem TOCTOU risk. Callers should use private allow-listed directories.

## Verification status

Only static source/XML checks were run locally. Compilation, protocol integration and runtime tests are CI-only and must be recorded in the repository acceptance document before this feature is called verified.
