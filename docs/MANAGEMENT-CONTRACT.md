# Local management contract v1

The desktop client never opens QQBot databases or native libraries. It talks to the Host through a loopback TCP or Unix domain socket. Each frame is one UTF-8 JSON object followed by `\n`, maximum 1 MiB. Requests have `id`, `method`, `params`; responses have `id`, `ok`, `result` or `error`. Notifications have `method: "host.event"` and `params`.

Authentication is mandatory: the first frame is `{"method":"auth","params":{"token":"..."}}`; a failed auth closes the socket. Tokens are generated per installation, stored with user-only permissions, redacted in logs and compared in constant time. Non-loopback management listeners are not supported in v1.

Methods:

| Method | Purpose |
| --- | --- |
| `host.snapshot` | version, uptime, metrics, account and connection summaries |
| `accounts.list` / `accounts.add` / `accounts.remove` | account configuration; secrets are write-only and never returned |
| `accounts.login` / `accounts.logout` / `accounts.reconnect` | lifecycle commands; login returns challenge state |
| `connections.list` / `connections.save` / `connections.start` / `connections.stop` | per-account transport configuration |
| `logs.query` | bounded structured log query with filters |
| `api.invoke` | explicit OneBot invocation for selected account; dangerous actions require `confirm` matching the action |
| `config.validate` / `config.export` | non-sensitive configuration only |

Notifications: `account.state`, `account.login-challenge`, `connection.state`, `log`, `metrics`, `onebot.event`. Large event payloads are capped; the UI may subscribe to a bounded event feed separately.

The Host serializes commands that mutate state. Concurrent read-only queries are allowed. Every long-running method is cancelable. Shutdown is idempotent and stops accepting management connections before disposing account supervisors.
