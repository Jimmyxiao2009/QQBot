# QQBot implementation contract v1

Status: source baseline. Compilation and tests are GitHub Actions-only. A source feature is not “verified” until its test status is recorded in `docs/ACCEPTANCE.md`.

## Boundaries

- `QQBot.Core`: platform-independent models, account state machine, events, storage and crypto abstractions. Never references Avalonia or UWP.
- `QQBot.Protocol`: QQWP classic-protocol port and `IQQProtocol` implementation. No UI, no OneBot concepts, no process-global state.
- `QQBot.Native`: unmodified upstream C algorithms, CMake wrapper, .NET loader/ABI declarations.
- `QQBot.OneBot`: conversion, CQ codec, API dispatcher and event projection.
- `QQBot.Transport`: HTTP API, forward/reverse WebSocket and HTTP POST; owns connections but never the QQ account lifetime.
- `QQBot.Host`: composition root, account supervisor, management IPC, persistence and scheduling.
- `QQBot.Desktop`: Avalonia management UI over the management IPC; no direct database writes.
- `QQBot.Cli`: dependency-light headless entry point sharing Host.
- `QQBot.Sdk`: optional client wrapper; no required Avalonia dependency.

## Identity and delivery semantics

- `AccountId` is a configured string (recommended `qq-<uin>`), never derived from display name.
- `ChatId` is a canonical string: `private:<uin>` or `group:<groupUin>`; parse methods reject unknown schemes.
- `ProtocolMessageKey` = account + peer kind + peer ID + protocol sequence + random + timestamp. OneBot IDs are persisted positive Int64 values, never random per process.
- Incoming history/synchronization carries `DeliveryKind = Historical`; live push and matched send echo carry `Realtime`. Only the latter may emit a OneBot message event.
- Every event is projected from the same stable event key. Transport retries must not change event identity.
- Capabilities are explicit. Unsupported operations throw `ProtocolCapabilityException`; dispatchers map it to OneBot retcode 1400 with `wording`, not success.

## Protocol-facing abstractions

`IQQProtocol` exposes account state, lifecycle start/stop, login challenge observation, contacts/groups, query and mutation operations, media lookup, send, recall, and a bounded `Channel<BotEvent>` of realtime events. `IQqTransport` exposes connect/send/request-cancel and a bounded receive channel. Implementations must honor cancellation and never swallow operation cancellation as success.

The dispatcher accepts `OneBotRequest` with `Action`, `JsonElement Params`, `Echo`, and a cancellation token. A successful result is JSON data; a failure carries standardized status/retcode/message and no fake data.

## Concurrency and resource rules

- Bounded channels and explicit `FullMode.Wait`/`DropOldest` policies are required at event, network and log boundaries.
- One supervisor loop per account; idempotent start/stop; all retry tasks linked to the account cancellation token.
- WebSocket disconnect cannot dispose the account. One failed target cannot cancel sibling targets.
- SQLite uses WAL, busy timeout, short transactions and schema migrations; sensitive message bodies are opt-in and bounded.
- Credentials use `ISecureCredentialStore`; JSON config contains no credentials. Local management IPC is loopback/Unix socket with OS permissions and token authentication.
