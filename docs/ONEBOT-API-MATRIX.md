# OneBot 11 API source matrix

Status: **source implemented; CI and real QQ Not Verified**. Baseline: vendored `botuniverse/onebot-11` at `d4456ee706f9ada9c2dfde56a2bcfc69752600e4`. See [the specification audit](ONEBOT-SPEC-AUDIT.md).

This file was created only after checking that it did not exist. Machine-readable parameter metadata lives in [`ApiCatalog.g.cs`](../src/QQBot.OneBot/Api/ApiCatalog.g.cs); runtime checks live in [`OneBotApiValidator.cs`](../src/QQBot.OneBot/Api/OneBotApiValidator.cs).

## Semantics

- All 38 public actions are routed by `OneBotApiDispatcher` only after strict parameter validation.
- JSON string values are coerced only for rules declared as Int64, Int32, or Boolean: canonical decimal integers and `true`/`false`/`1`/`0` are accepted, then range-checked and normalized to JSON scalars. Leading zeros, explicit plus signs, negative zero, whitespace, fractions, exponents, overflow, and noncanonical booleans are rejected. String/message/object/array rules are never generalized.
- `QQBot.OneBot` does not reference `QQBot.Core`. Host capability adapters implement `IOneBotOperations` and return their own JSON data payloads.
- With no Host implementation (or an unsupported Host method), every action fails with `status: "failed"`, `data: null`, and a nonzero implementation retcode. The architecture contract reserves `1400` for unsupported capabilities.
- OneBot 11 does not define a universal failure-code table. `1400` here follows this project's architecture contract even though the WS specification maps `1400` to a bad request; `1401` is avoided because WS uses it for authentication failure. Resource-policy rejection uses project extension code `1501`.
- Project extension code `1502` (`SendOutcomeUnknown`) tells the Host that a send may have reached QQ but no receipt was obtained; clients must not blindly retry and risk duplicate delivery.
- No action below is backed by real QQ yet. “Validated” means syntax, required fields, types, documented defaults, and selected safety ranges are implemented in source; it does **not** mean the QQ operation works.
- `_async` is partially supported: the dispatcher validates the base action first, then submits work to an injected `IOneBotBackgroundQueue` and returns `status: "async"`, `retcode: 1`, `data: null`, preserving `echo`. Without a queue it fails explicitly and never executes synchronously. `_rate_limited` remains explicitly unsupported. `set_restart`, if accepted by Host, returns `status: "async"`, `retcode: 1`, `data: null`.
- Quick-operation DTOs and event-response serialization are implemented; the hidden `.handle_quick_operation` action and actual execution are not implemented and fail explicitly.
- IDs use positive signed 64-bit integers end-to-end, including persisted message IDs. OneBot 11 documents ordinary `message_id` as int32; accepting and emitting the positive Int64 subset is a backward-compatible extension required by the project's persistent-ID contract. Recall notices already use Int64 in the standard. Duration upper bounds (30 days), string lengths, request depth/size, and resource limits are implementation policy, not claims about OneBot-mandated limits.
- Resource `file` inputs are never fetched here. Only a received-style file name, `base64://`, or HTTPS URL on port 443 passes syntax/policy checks. HTTP, filesystem paths, userinfo, fragments, local hosts, and private/loopback/link-local/metadata IP literals fail. Host must still resolve DNS, validate every redirect hop, and enforce actual downloaded byte/time limits.

## Public API inventory

| Action | Validated parameters and defaults | Source state | Host / real-QQ state |
| --- | --- | --- | --- |
| `send_private_msg` | `user_id`, `message`, `auto_escape=false` | Validated; CQ/array decoded in order | Host send Not Verified |
| `send_group_msg` | `group_id`, `message`, `auto_escape=false` | Validated; CQ/array decoded in order | Host send Not Verified |
| `send_msg` | `message_type` optional; exactly one destination ID; `message`; `auto_escape=false` | Validated; inference/conflicts rejected | Host send Not Verified |
| `delete_msg` | positive Int64 `message_id` (int32-compatible extension) | Validated | Persistent ID mapping + recall Not Verified |
| `get_msg` | positive Int64 `message_id` (int32-compatible extension) | Validated | Message lookup Not Verified |
| `get_forward_msg` | non-empty string `id` | Validated | Forward expansion Not Verified |
| `send_like` | `user_id`; `times=1`, range 1..10 | Validated | Host social operation Not Verified |
| `set_group_kick` | `group_id`, `user_id`, `reject_add_request=false` | Validated | Authorization + kick Not Verified |
| `set_group_ban` | `group_id`, `user_id`, `duration=1800`, range 0..2592000 | Validated | Authorization + mute Not Verified |
| `set_group_anonymous_ban` | `group_id`, `anonymous` or `anonymous_flag`/`flag`, `duration=1800`, range 1..2592000 | Validated; anonymous takes precedence | Opaque flag correlation Not Verified |
| `set_group_whole_ban` | `group_id`, `enable=true` | Validated | Authorization + whole mute Not Verified |
| `set_group_admin` | `group_id`, `user_id`, `enable=true` | Validated | Authorization + admin change Not Verified |
| `set_group_anonymous` | `group_id`, `enable=true` | Validated | Anonymous mode Not Verified |
| `set_group_card` | `group_id`, `user_id`, `card=""` | Validated; empty means remove | Group card mutation Not Verified |
| `set_group_name` | `group_id`, non-empty `group_name` | Validated | Authorization + rename Not Verified |
| `set_group_leave` | `group_id`, `is_dismiss=false` | Validated | Leave/dismiss authorization Not Verified |
| `set_group_special_title` | `group_id`, `user_id`, `special_title=""`, `duration=-1` or positive | Validated | Title mutation Not Verified |
| `set_friend_add_request` | non-empty `flag`, `approve=true`, `remark=""` | Validated | Opaque flag correlation Not Verified |
| `set_group_add_request` | non-empty `flag`, `sub_type`/`type` in `add`/`invite`, `approve=true`, `reason=""` | Validated; alias normalized | Request/event type match Not Verified |
| `get_login_info` | no parameters | Validated | Actual login identity Not Verified |
| `get_stranger_info` | `user_id`, `no_cache=false` | Validated | Profile lookup Not Verified |
| `get_friend_list` | no parameters | Validated | Friend directory Not Verified |
| `get_group_info` | `group_id`, `no_cache=false` | Validated | Group directory Not Verified |
| `get_group_list` | no parameters | Validated | Group directory Not Verified |
| `get_group_member_info` | `group_id`, `user_id`, `no_cache=false` | Validated | Member fields Not Verified |
| `get_group_member_list` | `group_id` | Validated | Member fields Not Verified |
| `get_group_honor_info` | `group_id`; `type` in `talkative`/`performer`/`legend`/`strong_newbie`/`emotion`/`all` | Validated | Honor data Not Verified |
| `get_cookies` | `domain=""`, DNS-domain syntax when present | Validated; sensitive result not fabricated | Credential access control Not Verified |
| `get_csrf_token` | no parameters | Validated; sensitive result not fabricated | Credential access control Not Verified |
| `get_credentials` | `domain=""`, DNS-domain syntax when present | Validated; sensitive result not fabricated | Credential access control Not Verified |
| `get_record` | resource `file`; `out_format` in mp3/amr/wma/m4a/spx/ogg/wav/flac | Validated; no download/transcode | Resource service + ffmpeg Not Verified |
| `get_image` | resource `file` | Validated; no download | Resource service Not Verified |
| `can_send_image` | no parameters | Validated; no fabricated `yes` | Capability query Not Verified |
| `can_send_record` | no parameters | Validated; no fabricated `yes` | Capability query Not Verified |
| `get_status` | no parameters | Validated; no fabricated online/good | Host/account status Not Verified |
| `get_version_info` | no parameters | Validated; no fabricated app metadata | Host build metadata Not Verified |
| `set_restart` | `delay=0` milliseconds, non-negative int32 | Validated; accepted result is async | Supervisor restart Not Verified |
| `clean_cache` | no parameters | Validated; no fabricated success | Cache ownership/policy Not Verified |

## Remaining Host adaptation

1. Implement `IOneBotOperations` from Core/Protocol capabilities; map `ProtocolCapabilityException` to `OneBotOperationException.Unsupported` so unsupported actions retain retcode 1400 instead of becoming internal errors. Keep the OneBot project Core-independent.
2. Map stable `AccountId`, persisted message IDs, request flags, and event keys; never invent successful IDs or results.
3. Enforce account authorization, realtime-vs-historical delivery rules, and destructive-operation approval at the Host boundary.
4. Inject a bounded `IOneBotBackgroundQueue` to enable `_async`; implement separate rate-limiting before advertising `_rate_limited`.
5. Validate resources again inside the Host resource service (DNS resolution, redirects, IP scope, byte/time limits, MIME and ffmpeg policy).
6. Add HTTP/WebSocket/HTTP POST transports and implement quick-operation execution outside event serialization.
7. Run the xunit suite in GitHub Actions, then perform authorized real-QQ verification before changing any state to Verified.
