# QQBot headless CLI

`net10.0` executable with no Avalonia/Desktop dependency. It shares the Host composition root and management protocol with Desktop.

## Commands

```sh
qqbot run --config ./qqbot.json --data-dir ./qqbot-data
qqbot status --json
qqbot version
qqbot doctor --json
qqbot config validate --config ./qqbot.json
qqbot accounts list
qqbot accounts login --account my-account --timeout 120
qqbot accounts logout --account my-account
qqbot connections list
qqbot connections start --connection onebot-main
qqbot connections stop --connection onebot-main
qqbot logs --limit 100 --level error
qqbot logs --follow --category account
```

`--config` defaults to `QQBOT_CONFIG`; `--data-dir` defaults to `QQBOT_DATA_DIR`. With a data directory and no explicit config, the default config is `<data-dir>/config.json`. Command-line values take precedence over environment values.

Non-run management commands connect to an existing loopback TCP or Unix socket and authenticate with the owner-only management token. `accounts login` first tries the existing Host; only if no Host is listening does it start one temporary Host, and it never creates a second listener. The temporary Host is stopped when login completes, fails, or is canceled.

`run` handles SIGTERM/Ctrl+C, stops accepting management connections before account shutdown, and emits bounded structured JSON-lines logs on stdout. Diagnostic/error text is not mixed into the structured log stream unless it is itself a log record.

Login writes the QR PNG to `<data-dir>/login-qrcodes/<account-id>.png`, with mode `0700` on the directory and `0600` on the file on Unix. It prints only the path, stage, expiry, and non-sensitive status. QR tokens, tickets, and management tokens are never printed. A login challenge can remain active after a CLI timeout; retrying starts a new explicit login request.

## Exit codes

| Code | Meaning |
| --- | --- |
| 0 | Success (including a completed `doctor` report that truthfully marks components unavailable/degraded) |
| 1 | Runtime/command failure |
| 2 | Invalid command line |
| 3 | Invalid/unreadable configuration |
| 4 | Required component/Host unavailable |
| 5 | Management request failed |
| 6 | Management authentication/token/socket permission failure |
| 7 | Canceled or login timeout |

## Composition and verification boundary

The CLI registers the real `QqProtocol` per account, a distinct native signer/device identity under `security/accounts/<account-hash>/`, account-scoped OneBot API/quick-operation handlers, a bounded `_async` queue per account, one event projector/publisher per account, an account event hub, and `UnifiedOneBotConnection` instances for configured OneBot connections. The Supervisor remains the only consumer of `IQQProtocol.Events`; it synchronously publishes realtime events to account publishers. CLI shutdown stops accepting new `_async` work and drains accepted work before stopping account protocols, including the temporary login Host.

`doctor` validates configuration through the Host loader, probes private storage write access, runs `NativeCryptoInterop.SelfCheck`, and reports native `unavailable`/`failed` rather than fabricating a pass. It does not log in to QQ and does not prove real QQ authentication.

Tests cover strict argument parsing/exit codes, authenticated framed IPC over fake sockets, frame limits/correlation/notification normalization, and QR file type/path/permission enforcement. No test mocks a successful QQ login. Build/test execution is intentionally deferred to CI or an authorized development machine.
