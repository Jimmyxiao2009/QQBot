# Architecture

## Runtime shape

`QQBot.Cli` and `QQBot.Desktop` are thin hosts. Both compose `QQBot.Host`, which owns account supervisors, persistence, transport endpoints and the management IPC. Desktop is a management client, not the owner of QQ sessions. Headless publishes no Avalonia dependency.

Each account has an isolated directory, credential namespace, protocol instance, cancellation lifetime, event stream, connection configuration and metrics. A transport failure is contained inside that account's endpoint and never disposes the protocol instance.

## Protocol port

QQWP's classic wtlogin/SSO implementation is retained where behavior is understood. Binary wire formats, native signer/crypto behavior and protocol field layout are preserved and covered by vectors. UWP-specific storage, dispatcher, sockets and protection APIs are replaced with modern cross-platform abstractions.

Incoming messages have a delivery kind. Historical synchronization updates caches and persistent message-ID mappings but does not create realtime OneBot events. Live pushes and correlated send echoes share a protocol identity so duplicate reception does not duplicate events.

## OneBot adapter

The adapter owns CQ codec, ordered segments, request validation, event shapes and standardized failures. It does not invent QQ capabilities. Missing operations return a clear failure. Extensions, if added, are namespaced and excluded from the standard catalog.

## Persistence

SQLite stores account metadata, stable message IDs, event deduplication, bounded optional message indexes and metrics. Schema migrations are versioned. WAL and busy timeout protect concurrent readers. Credentials use platform user-scoped secure storage with an explicit protected-file fallback on headless Linux.

## Backpressure

Network, event and log channels are bounded. Slow OneBot clients are disconnected or dropped according to an explicit policy; they cannot grow memory without limit or block QQ receive processing indefinitely. Retry uses cancellation, exponential backoff and jitter. Message sends are not blindly retried when idempotency cannot be guaranteed.

## Management

The authenticated local IPC exchanges bounded JSON frames. Commands that mutate state are serialized; long operations are cancelable. Sensitive values are write-only. The UI batches high-frequency notifications and virtualizes long lists.
