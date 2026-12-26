# QQBot.Sdk

独立、轻量的 **OneBot 11 .NET 客户端 SDK**。目标框架为仓库统一的 `net10.0`，仅使用 BCL，不引用 `QQBot.Core`、Avalonia 或 Host。

实现依据：

- [OneBot 11 HTTP](https://11.onebot.dev/communication/http.html)
- [OneBot 11 正向 WebSocket](https://11.onebot.dev/communication/ws.html)
- [OneBot 11 反向 WebSocket](https://11.onebot.dev/communication/ws-reverse.html)
- [OneBot 11 鉴权](https://11.onebot.dev/communication/authorization.html)
- [OneBot 11 事件](https://11.onebot.dev/event/)

## HTTP API

```csharp
using System.Text.Json;
using QQBot.Sdk;
using QQBot.Sdk.Models;

using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
using var bot = new OneBotApiClient(http, new Uri("http://127.0.0.1:5700/"), "access-token");

OneBotApiResponse response = await bot.GetAsync(
    "get_friend_list",
    new Dictionary<string, object?> { ["user_id"] = 10001L },
    echo: JsonSerializer.SerializeToElement("request-1"));

if (response.IsSucceeded)
{
    var friends = response.GetData<Friend[]>();
}
```

`PostAsync` 把参数**直接**作为 JSON 请求体发送到 `POST /{action}`，不会额外包装 `action` 或 `params`。`GetAsync` 把顶层参数编码为 query。两者都发送 `Authorization: Bearer <access-token>`（token 非空时），并遵守传入 `HttpClient.Timeout` 和调用方取消令牌。

`CallAsync(action, HttpMethod.Get/Post, ...)` 只是显式选择方法的便捷入口；不支持其它 HTTP 方法。

### 返回状态和异常

| `status` | `retcode` | 客户端行为 |
| --- | --- | --- |
| `ok` | `0` | 返回响应，`IsSucceeded == true` |
| `async` | `1` | 返回响应，`IsAcceptedAsync == true`，**不代表最终成功** |
| `failed` | 非 0/1 | 抛出 `OneBotApiException`，保留 `RetCode`、`Wording` 和原始 `Response` |

HTTP 非 2xx 同样抛出 `OneBotApiException`，并按规范把 400/401/403/404 对应为 1400/1401/1403/1404。没有标准对应码时 `RetCode` 为 `null`，不会编造成功响应。格式错误或 `status`/`retcode` 矛盾抛出 `OneBotProtocolException`。

OneBot 11 的 HTTP 规范**没有定义 `wording` 字段**；SDK 仅在实现提供该兼容扩展时保留它，缺失时异常信息使用返回码和 HTTP 原因短语。

### HTTP echo

`echo` 是可选参数。OneBot 11 明确要求 WebSocket 原样返回 echo，但未把 HTTP echo 列为必需能力；HTTP 服务器是否回显由实现决定。SDK 对 GET 将其作为 query、对 POST 将其作为顶层 JSON 属性发送，不会因为未回显而伪造 echo。

## WebSocket

```csharp
using System.Text.Json;
using QQBot.Sdk;
using QQBot.Sdk.Models;

await using var ws = new OneBotWebSocketClient(new OneBotWebSocketOptions
{
    Uri = new Uri("ws://127.0.0.1:6700/api"),
    Mode = OneBotWebSocketMode.Forward,
    Role = OneBotWebSocketRole.Universal,
    AccessToken = "access-token"
});

ws.EventReceived += (_, e) =>
{
    OneBotEvent ev = e.Event;
    Console.WriteLine($"{ev.PostType} self={ev.SelfId}: {ev.Raw}");
};

await ws.StartAsync();
OneBotApiResponse result = await ws.CallAsync(
    "send_private_msg",
    new { user_id = 10001L, message = "hello" },
    echo: JsonSerializer.SerializeToElement("ws-1"));
```

- 正向连接使用 `ws://`/`wss://` 的 `/api`、`/event` 或 `/` 地址。`Role` 是 SDK 本地能力限制；远端实际服务由 OneBot 实现按路径决定。
- 反向连接设置 `Mode = Reverse`，SDK 主动连接用户服务地址，并发送规范要求的 `X-Self-ID`、`X-Client-Role` 和可选 Bearer token。
- `Api` 角色只允许调用 API；`Event` 只允许接收事件；`Universal` 在一条连接上同时使用二者。非 Universal 反向通信需要创建两个客户端实例。
- 每次调用生成或使用调用方提供的 echo，并通过字典关联响应。并发调用可乱序完成；重复的活动 echo 会被拒绝。发送由 `SemaphoreSlim` 串行化。
- `ConnectTimeout` 控制建连，`ApiTimeout` 控制发出调用后的等待；两者及调用方取消均可取消等待。
- 断线后按指数退避重连，并加入 ±20% jitter，延迟不超过 `MaxReconnectDelay`。连接稳定达到 `StableConnectionResetDelay` 后重置退避。初次连接失败直接抛出；后续失败通过可选 `ErrorObserver` 观察。
- `StopAsync`/`DisposeAsync` 停止重连、关闭连接、使所有挂起调用失败并等待接收循环退出。不要在事件回调中同步调用 `StopAsync` 后立刻阻塞等待，以免死锁。

## 事件解析

```csharp
OneBotEvent ev = OneBotEventParser.Parse(json);
// ev.Time, ev.SelfId, ev.PostType, ev.Raw
```

解析器只校验 OneBot 11 事件共有的 `time`（int64）、`self_id`（int64）和 `post_type`（`message`/`notice`/`request`/`meta_event`）。事件专属字段保留在独立持有的 `Raw` JSON 中，由调用方按需读取。`TryParse` 提供不抛异常的校验入口。

## 测试

`tests/QQBot.Sdk.Tests` 使用本地 Kestrel（动态回环端口）覆盖 HTTP GET/POST、token、echo、失败/异步响应、HTTP 错误映射、超时/取消、WS API+event、并发关联、反向 WS 头、重连和基础事件校验。

```sh
dotnet test tests/QQBot.Sdk.Tests/QQBot.Sdk.Tests.csproj
```

该命令未在本次实现环境中执行；本任务明确禁止本机编译，运行结果需由 CI 或后续获授权的环境验证。
