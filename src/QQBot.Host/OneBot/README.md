# Account-scoped OneBot adapter

All types in this directory require an explicit `AccountId` and an `IQQProtocol`
whose `AccountId` matches. There is no current-account fallback.

## Registration

- `QQBotOneBotApiHandler`: `Transport.IOneBotApiHandler`, backed by the real
  `OneBotApiDispatcher`. One instance per account.
- `OneBotEventProjector`: `Transport.IOneBotEventSource` and
  `Events.IAccountEventPublisher`. `AccountSupervisor` must call `TryPublish` as
  the sole protocol-event consumer. Do not also read `IQQProtocol.Events` here.
  The projector deliberately exposes no second event-reader pump, preventing
  competing consumers and unbounded Host-event work.
- `QQBotOneBotQuickOperationHandler`: `Transport.IOneBotQuickOperationHandler`.
- `BoundedOneBotBackgroundQueue`: bounded single-worker implementation of
  `QQBot.OneBot.IOneBotBackgroundQueue`. Inject it into the API handler's optional
  `backgroundQueue` constructor argument to enable `_async` actions. Acceptance
  returns OneBot `async`, not action success; a full/stopping queue returns `1500`.

The projector has bounded ingress/outbox channels, bounded in-process event-key
deduplication, persistent message IDs for messages, and per-event error isolation.
`TryPublish` never waits for SQLite, account lookup, or projection. Metrics:
`DroppedIngress`, `DroppedOutbox`, `ProjectionErrors`, `RetriedEvents`,
`RetryDrops`, `RetryEnqueueDrops`. Storage/IO/HTTP/timeout and OneBot `1500`
failures are retried at most twice through the bounded ingress; the third
failure increments `RetryDrops`. Deterministic format/resource/capability/
uncertain-send errors are not retried. Supply the optional `Action<Exception>`
to log projection failures.

## Supported API matrix

| API | Behavior |
| --- | --- |
| `send_private_msg`, `send_group_msg`, `send_msg` | Ordered text/face/at/reply/image/record/video/forward/json/xml conversion. Media resources use `SafeResourceLoader`, then `IQQProtocol.UploadMediaAsync`. Replies resolve account-scoped persistent IDs. |
| `delete_msg`, `get_msg`, `get_forward_msg` | Account-scoped `MessageIdStore` lookup and real protocol calls. No message ID is invented for a keyless receipt/message. |
| `get_login_info`, `get_stranger_info`, `get_friend_list` | Real account/profile/friend protocol results; unknown profile fields are omitted. |
| `get_group_info`, `get_group_list`, `get_group_member_info`, `get_group_member_list` | Real group/member protocol results; account/chat consistency checked. |
| `set_group_kick`, `set_group_ban`, `set_group_whole_ban`, `set_group_admin`, `set_group_card`, `set_group_leave` | Real corresponding protocol operations. Dissolving a group is not exposed. |
| `set_friend_add_request` | Resolves the flag to a real pending account-scoped `FriendRequest`. |
| `get_image` | Loads only through `SafeResourceLoader` and returns a bounded data URL. |
| `get_status`, `get_version_info` | Actual account state and adapter implementation version. `online` is always boolean. |
| `can_send_image`, `can_send_record` | Conservatively `false`; `IQQProtocol` exposes no verified capability query. |

Explicit `1400` unsupported: `send_like`, `set_group_anonymous_ban`,
`set_group_anonymous`, `set_group_name`, `set_group_special_title`,
`set_group_add_request`, `get_group_honor_info`, `get_cookies`,
`get_csrf_token`, `get_credentials`, `get_record`, `set_restart`, `clean_cache`.
Sending `node` and `poke` segments is also explicitly unsupported.

`ProtocolCapabilityException` maps to `1400`; resource policy violations to
`1501`; ordinary protocol/storage failures to `1500`; uncertain send outcomes to
`1502` with `send outcome unknown; do not retry automatically`. Unexpected exceptions are
mapped by the dispatcher to `2000`. No unsupported operation returns success.

## Event matrix

- Realtime `MessageBotEvent`: full sender/time/self-id/chat/CQ/array projection
  with a stable persistent message ID. Historical messages never enter outbox.
- Friend-request notices: projected only when `Data.request_id` resolves to a
  real pending `FriendRequest`; the flag is that real request ID.
- Other notices, login challenges, and state changes: ignored. In particular,
  state changes are not fabricated heartbeat events. The connection host owns
  heartbeat scheduling.
- Quick operations: message reply/delete/kick/ban require a matching persisted
  account-scoped message; request approval requires a real pending friend-request
  flag. Group requests are unsupported because Core has no group-request DTO.

## Verification boundary

`tests/QQBot.Integration.Tests/OneBot` uses a deterministic fake `IQQProtocol`
and temporary SQLite. It verifies adapter mapping, isolation, backpressure, and
error propagation only. It does **not** connect to QQ or prove live protocol
compatibility. Local builds/tests are intentionally not run on this device.
