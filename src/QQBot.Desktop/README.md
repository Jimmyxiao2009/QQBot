# QQBot.Desktop

Avalonia 12.2.2 / .NET 10 native XAML management client. It is not a QQ chat client
and never opens Host databases or native libraries. All runtime state comes from
the local management IPC; disconnected pages clear their data and show an empty
state. There are no bundled sample accounts or fabricated metrics.

## Pages

- Overview: Host snapshot version, uptime, account/connection counts, metrics.
- Accounts: list, add (write-only credential), login/QR PNG challenge, start/stop,
  reconnect, session restoration, logout, remove, state/error projection.
- Connections: HTTP API, forward/reverse WS and HTTP POST; account binding,
  write-only access token, save/start/stop and per-target state/errors.
- Logs: virtualized filtered grid, pause/resume, redacted copy/export, bounded
  100–10,000 row buffer, bounded background channel and 120 ms batched UI drain.
- API debugger: account/action/JSON invocation, elapsed time, redacted results,
  latest OneBot event and bounded 50-item history. Dangerous OneBot actions open
  a typed confirmation dialog and send the exact action in both `confirm` and
  the invocation parameters.
- Settings: dark/light, zh-CN/en, non-secret Host endpoint preferences, export
  directory, client-side minimum displayed log level, UI buffer limit, cache clearing, desktop preferences import/export,
  client version and non-sensitive Host config validation/export.

## Injection and IPC

`IMangementClient` (spelling retained from the task contract) is the only runtime
state boundary. `ManagementIpcClient` sends UTF-8 JSON objects followed by `\n`,
rejects frames above 1 MiB, authenticates in the first frame, propagates
per-request cancellation and timeout, and projects disconnect faults into the UI.
Tokens come from `--token-file`, `QQBOT_MANAGEMENT_TOKEN`, or constructor
injection; they are never persisted in desktop settings or logged.

The desktop sends these methods from `docs/MANAGEMENT-CONTRACT.md`:

| Method | UI caller |
| --- | --- |
| `host.snapshot` | Overview, global refresh |
| `accounts.list/add/remove/login/logout/reconnect` | Accounts |
| `connections.list/save/start/stop` | Connections |
| `logs.query` | Logs refresh |
| `api.invoke` | API debugger |
| `config.validate/export` | Settings |

It consumes `account.state`, `account.login-challenge`, `connection.state`, `log`,
`metrics`, and `onebot.event`. The current contract has no connection-deletion
method, so the UI does not invent one.

Request shapes are centralized in `Infrastructure/ManagementApi.cs`. Secrets are
accepted only on add/save. Results and event payloads are redacted before display,
clipboard, export, or history. Redaction is defense in depth, not a substitute for
Host-side redaction. The contract has no Host settings method: theme, language,
endpoint preferences, buffer and backup are explicitly desktop-local.

## Launch

```sh
dotnet run --project src/QQBot.Desktop -- \
  --host 127.0.0.1 --port 19520 --token-file /path/to/user-only-token
```

Alternative environment variables: `QQBOT_MANAGEMENT_TOKEN`, `QQBOT_MANAGEMENT_HOST`,
`QQBOT_MANAGEMENT_PORT`, `QQBOT_MANAGEMENT_SOCKET`, `QQBOT_MANAGEMENT_TIMEOUT`.
Only loopback TCP and Unix domain sockets are accepted. Desktop preferences live
at `%APPDATA%/QQBot.Desktop/settings.json` (platform application-data directory).

## Verification status

No local build or NuGet restore is performed in the mobile authoring environment.
Static validation passed: 11 XML/XAML/project files parsed, 10 XAML files checked
for code-behind event handlers, resource keys and binding roots, 27 C# files and
153 matching zh-CN/en keys. `git diff --check` passed. Compilation,
Avalonia XAML compilation and runtime integration must pass GitHub Actions and be
recorded in `docs/ACCEPTANCE.md` before this feature is called verified.
