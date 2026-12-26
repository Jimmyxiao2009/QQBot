# Security policy

## Supported status

QQBot is alpha. Only the latest source revision should be considered for review; no stable release is claimed.

## Report a vulnerability

Do not open a public issue containing credentials, tokens, QR codes, session data, private messages or exploitable network details. Use the repository's private vulnerability reporting facility when available. Until then, contact the maintainer privately and include only a minimal, redacted reproduction.

## Security boundaries

- QQ credentials are stored through platform user-scoped protection. Ordinary JSON configuration and exported configuration must never contain them.
- Management IPC is loopback or a permission-protected Unix socket and always authenticated.
- OneBot listeners default to loopback. Non-loopback exposure requires an explicit Access Token. Loopback without a token is only for trusted local clients; sensitive deployments should always set a token because legacy clients may omit browser Origin/Fetch Metadata headers.
- Remote resource fetching rejects private, loopback, link-local and metadata destinations by default, validates redirects, limits bytes/time and never forwards QQ cookies to arbitrary URLs.
- Logs redact authorization headers, tokens, cookies, tickets, private keys and sensitive network fields. Default logging does not record raw protocol packets.
- SQLite is opened with WAL and busy timeout; corruption is reported rather than silently deleting user data.

## Unsafe configurations

Disabling TLS certificate validation is not a supported workaround. Exposing an unauthenticated listener, sharing account secrets between instances, or committing runtime data directories is unsafe. Build and release credentials are not present in this repository; unsigned artifacts are identified as such.

## Protocol limitations

The classic QQ protocol may require human verification. QQBot must stop with an actionable state rather than repeatedly attempting login or implementing verification bypasses.
