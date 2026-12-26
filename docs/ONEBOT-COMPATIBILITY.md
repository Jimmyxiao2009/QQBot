# OneBot 11 compatibility

Status: alpha source implementation complete; CI verification pending. This matrix is completed from the official API catalog and actual dispatcher behavior; unsupported capabilities must fail explicitly with retcode 1400 rather than return fabricated data.

## Common API baseline

| API group | Source target | Verification |
| --- | --- | --- |
| Send/delete/get/forward message | Adapter + protocol capability | Not Verified |
| Login/stranger/friend information | Adapter + contact cache | Not Verified |
| Group/member/honor information | Adapter + group directory | Not Verified |
| Group administration | Explicit protocol operations; destructive actions require real authorization | Not Verified |
| Friend/group requests | Only real correlated flags are accepted | Not Verified |
| Image/record/capability | Resource service and protocol support | Not Verified |
| Status/version | Host runtime and build metadata | Not Verified |

The generated per-API source matrix is `docs/ONEBOT-API-MATRIX.md`. It distinguishes implemented source, partial source, upstream unsupported and not verified.

## Transport behavior

- HTTP GET/POST and query/form parameters, standardized errors and echo.
- Forward WebSocket API and event streams, multiple isolated clients.
- Reverse WebSocket universal or API/event split targets with bounded reconnection.
- HTTP POST event reporting with HMAC, timeout and quick-operation handling.
- Access Token on every enabled externally reachable transport; loopback defaults.
- Per-account heartbeat meta events every five seconds, using the real login `self_id` and current online state; standard `_async` uses a bounded single-worker queue. `_rate_limited` remains explicitly unsupported.

All items above are **Not Verified** until integration tests execute.

## Ecosystem checklist

NoneBot2 OneBot v11 Adapter, AstrBot and Koishi require a real running endpoint and an authorized account for full validation. Protocol-only fixture tests can validate framing and API shapes but cannot prove real QQ delivery. Each framework must record connection, login info, contacts/groups, private/group events, send/image/reply, echo, management, reconnect, requests and heartbeat as separate results.
