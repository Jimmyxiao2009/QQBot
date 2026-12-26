# OneBot 11 官方规范审查（QQBot 衍生项目）

> 审查日期：2026-12-26
> 规范基线：`botuniverse/onebot-11` `master`，提交 `d4456ee706f9ada9c2dfde56a2bcfc69752600e4`（2022-08-12）。
> 审查范围：官方规范仓库中的通信、消息、API、事件四部分；不包含第三方实现的私有扩展。
> 本次限制：只读研究官方规范；未编译、未运行、未公开发布、未登录真实 QQ。文中“建议决策”均为本项目建议，不是 OneBot 规范原文。

## 0. 结论摘要

1. 官方公开 API 共 **38 个**，另有 **1 个隐藏 API** `.handle_quick_operation`。所有 API 都可通过 `_async`、`_rate_limited` 后缀改变执行方式。
2. API 成功、异步、失败必须通过 JSON 中的 `status` / `retcode` / `data` 表达；**HTTP 200 不代表业务成功**。HTTP 非 200 主要表示鉴权、请求格式、路由等前置错误。
3. 正向 WebSocket 的 `echo` 可承载任意 JSON 值，必须原样返回；它类似 JSON-RPC `id`，但规范没有要求它必须存在或唯一。
4. 消息格式有字符串和数组两种。字符串中的纯文本和 CQ 码参数需要分别转义；数组消息段中的值不需要 CQ 转义。
5. `message_id` 在发送 API、消息事件、`get_msg`、`delete_msg` 中规定为 `number (int32)`，但撤回通知中却写为 `number (int64)`。这是规范中的实际类型不一致，实现和客户端都应按 64 位整数安全处理。
6. 事件共 4 大类：消息、通知、请求、元事件。HTTP POST 的响应可以执行“快速操作”；正向/反向 WebSocket 的事件推送本身不处理快速操作，需要调用隐藏 API。
7. 四种通信方式职责不同：HTTP 和正向 WS 由 OneBot 做服务端；HTTP POST 和反向 WS 由 OneBot 做客户端。不能把 HTTP POST 的事件响应和普通 API 响应混用。
8. 规范留下了若干未定义边界：失败 `retcode` 的具体取值、HTTP 多来源参数优先级、组合后缀、未知 CQ 码、反向 Universal URL 选择等。第 9 节给出明确建议决策。

## 1. 规范来源与判定规则

官方来源：

- [规范仓库首页](https://github.com/botuniverse/onebot-11)
- [通信概述](https://github.com/botuniverse/onebot-11/blob/d4456ee706f9ada9c2dfde56a2bcfc69752600e4/communication/README.md)
- [API 概述](https://github.com/botuniverse/onebot-11/blob/d4456ee706f9ada9c2dfde56a2bcfc69752600e4/api/README.md)
- [公开 API](https://github.com/botuniverse/onebot-11/blob/d4456ee706f9ada9c2dfde56a2bcfc69752600e4/api/public.md)
- [隐藏 API](https://github.com/botuniverse/onebot-11/blob/d4456ee706f9ada9c2dfde56a2bcfc69752600e4/api/hidden.md)
- [消息概述](https://github.com/botuniverse/onebot-11/blob/d4456ee706f9ada9c2dfde56a2bcfc69752600e4/message/README.md)
- [事件概述](https://github.com/botuniverse/onebot-11/blob/d4456ee706f9ada9c2dfde56a2bcfc69752600e4/event/README.md)

判定规则：

- 标记为“规范”的内容来自上述官方文档。
- 官方文档明确标注“配置项名称仅供参考”的，配置键名不是跨实现强制标准；默认值仍是官方样例默认值。
- 规范未规定的事项不冒充规范要求，统一放入“歧义与建议决策”。
- 真实 QQ 是否接受某个经典协议请求、是否返回某字段，不能由 OneBot 规范证明，必须真机验证。

## 2. API 调用与响应模型

### 2.1 请求模型

API 调用需要 `action` 和该 action 的参数。`message` 类型参数在 API 中允许三种形式：

| 调用场景 | 允许的 `message` 形式 |
| --- | --- |
| API 参数 | 字符串、消息段数组、单个消息段对象 |
| 事件中的 `message` 字段 | 字符串或消息段数组，由 `event.message_format` 决定 |
| HTTP POST 快速操作中的 `message` 字段 | 字符串、消息段数组、单个消息段对象 |

来源：[API 概述](https://github.com/botuniverse/onebot-11/blob/d4456ee706f9ada9c2dfde56a2bcfc69752600e4/api/README.md)、[事件概述](https://github.com/botuniverse/onebot-11/blob/d4456ee706f9ada9c2dfde56a2bcfc69752600e4/event/README.md)。

### 2.2 响应信封

HTTP 200 和 WebSocket API 响应使用相同基本结构：

```json
{
  "status": "ok",
  "retcode": 0,
  "data": {}
}
```

| 字段 | 规范要求 |
| --- | --- |
| `status` | `ok` / `async` / `failed` |
| `retcode` | `ok` 时为 `0`；`async` 时为 `1`；`failed` 时既不是 `0` 也不是 `1` |
| `data` | API 返回数据；无返回数据的操作、异步调用、失败时为 `null` |
| `echo` | 仅 WebSocket 调用结果需要携带；若请求提供，则原样返回，可为任意 JSON 类型 |

注意：

- `status: "async"` 只表示已提交异步处理，不表示最终成功；最终结果无法通过该响应获知。
- 规范没有规定统一的失败错误码表，也没有规定统一的 `message` / `wording` 错误字段。失败原因应记录在 OneBot 实现日志中。
- 异步 API 的 `data` 永远为 `null`，即使对应同步 API 有数据。

### 2.3 HTTP 状态码

| HTTP 状态码 | 含义 |
| --- | --- |
| `200` | 请求已进入 API 处理；业务成功或失败都要看 JSON 信封 |
| `400` | POST 请求正文格式不正确 |
| `401` | 未提供 access token |
| `403` | access token 不匹配 |
| `404` | API 不存在 |
| `406` | POST 请求的 `Content-Type` 不支持 |

来源：[HTTP 通信](https://github.com/botuniverse/onebot-11/blob/d4456ee706f9ada9c2dfde56a2bcfc69752600e4/communication/http.md)。

### 2.4 WebSocket `retcode` 与 `echo`

正向 WebSocket 的 API 响应把 HTTP 前置错误移入 `retcode`：

| WebSocket `retcode` | 对应 HTTP 状态码 |
| --- | --- |
| `1400` | `400` |
| `1401` | `401` |
| `1403` | `403` |
| `1404` | `404` |

实际上正向 WS 在连接建立阶段鉴权失败会直接断开，因此正常 API 响应中通常不会出现 `1401` / `1403`。HTTP 的 `406` 没有对应的 WS 映射；WS 消息本身固定为 JSON，通常不涉及 POST `Content-Type`。

`echo` 示例：

```json
{
  "action": "get_login_info",
  "echo": {"request": 1, "tag": "abc"}
}
```

响应必须原样回传该对象，不能改成字符串，也不能只回传其中某个字段。规范没有规定未传 `echo` 时是否必须省略该键；建议见第 9 节。

### 2.5 `_async` 与 `_rate_limited`

| 后缀 | 行为 | 响应 |
| --- | --- | --- |
| `_async` | 异步调用，例如 `send_private_msg_async` | `status: "async"`、`retcode: 1`、`data: null` |
| `_rate_limited` | 按配置速度排队执行，例如 `send_msg_rate_limited` | `status: "async"`、`retcode: 1`、`data: null` |

补充：

- 所有 API 都支持这两个后缀。
- `get_` 开头的接口异步调用没有实际意义，因为客户端无法得知最终结果。
- `set_restart` 本身就是异步执行，返回 `status: "async"`。
- 限速间隔配置样例为 `api.rate_limit_interval`，默认 `500` 毫秒。
- 规范没有定义两个后缀同时附加时的顺序或语义，见第 9 节建议。

## 3. 逐 API 规范表

记号说明：

- `-`：必填，无默认值。
- `空`：默认空字符串。
- `无参数` / `data: null`：规范明确无参数或无响应数据。
- 未标注默认值的可选参数，规范未给出默认值。
- 下表中的 `message` 一律指第 2.1 节的三种 API 输入形式。

### 3.1 消息 API（6 个）

| API | 参数（类型；默认值） | `data` |
| --- | --- | --- |
| `send_private_msg` | `user_id: number`；`message: message`；`auto_escape: boolean = false` | `{message_id: number(int32)}` |
| `send_group_msg` | `group_id: number`；`message: message`；`auto_escape: boolean = false` | `{message_id: number(int32)}` |
| `send_msg` | `message_type: string`，可不传并由 `*_id` 推断；`user_id: number`，private 时需要；`group_id: number`，group 时需要；`message: message`；`auto_escape: boolean = false` | `{message_id: number(int32)}` |
| `delete_msg` | `message_id: number(int32)` | `null` |
| `get_msg` | `message_id: number(int32)` | `{time, message_type, message_id, real_id, sender, message}`，见下 |
| `get_forward_msg` | `id: string`，合并转发 ID | `{message: message[]}`；数组元素全部为 `node` 消息段 |

`get_msg.data`：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `time` | `number (int32)` | 发送时间 |
| `message_type` | `string` | 同消息事件 |
| `message_id` | `number (int32)` | 消息 ID |
| `real_id` | `number (int32)` | 消息真实 ID |
| `sender` | `object` | 同消息事件的 `sender` |
| `message` | `message` | 消息内容 |

### 3.2 社交与群管理 API（11 个）

| API | 参数（类型；默认值） | `data` |
| --- | --- | --- |
| `send_like` | `user_id: number`；`times: number = 1`，每个好友每天最多 10 次 | `null` |
| `set_group_kick` | `group_id: number`；`user_id: number`；`reject_add_request: boolean = false` | `null` |
| `set_group_ban` | `group_id: number`；`user_id: number`；`duration: number = 1800` 秒，`0` 表示取消禁言 | `null` |
| `set_group_anonymous_ban` | `group_id: number`；`anonymous: object` 或 `anonymous_flag` / `flag: string`，二选一；`duration: number = 1800` 秒，无法取消匿名用户禁言 | `null` |
| `set_group_whole_ban` | `group_id: number`；`enable: boolean = true` | `null` |
| `set_group_admin` | `group_id: number`；`user_id: number`；`enable: boolean = true`，`false` 为取消 | `null` |
| `set_group_anonymous` | `group_id: number`；`enable: boolean = true`，是否允许匿名聊天 | `null` |
| `set_group_card` | `group_id: number`；`user_id: number`；`card: string = 空`，不填或空字符串删除群名片 | `null` |
| `set_group_name` | `group_id: number(int64)`；`group_name: string` | `null` |
| `set_group_leave` | `group_id: number`；`is_dismiss: boolean = false`，登录号为群主时才可能解散 | `null` |
| `set_group_special_title` | `group_id: number`；`user_id: number`；`special_title: string = 空`；`duration: number = -1` 秒，`-1` 表示永久，但规范注明此项似乎没有效果 | `null` |

`set_group_anonymous_ban` 的兼容规则：

- `anonymous` 与 `anonymous_flag` / `flag` 任选其一。
- 若同时传入 `anonymous` 和 flag，则使用 `anonymous`。
- `anonymous` 应来自群消息事件的 `anonymous` 字段；flag 应来自同一字段或上报数据。

### 3.3 请求处理 API（2 个）

| API | 参数（类型；默认值） | `data` |
| --- | --- | --- |
| `set_friend_add_request` | `flag: string`；`approve: boolean = true`；`remark: string = 空`，仅同意时有效 | `null` |
| `set_group_add_request` | `flag: string`；`sub_type` 或 `type: string`，必须是 `add` / `invite`，且与上报 `sub_type` 一致；`approve: boolean = true`；`reason: string = 空`，仅拒绝时有效 | `null` |

### 3.4 信息查询 API（8 个）

| API | 参数（类型；默认值） | `data` |
| --- | --- | --- |
| `get_login_info` | 无参数 | `LoginInfo` |
| `get_stranger_info` | `user_id: number`；`no_cache: boolean = false` | `StrangerInfo` |
| `get_friend_list` | 无参数 | `FriendInfo[]` |
| `get_group_info` | `group_id: number`；`no_cache: boolean = false` | `GroupInfo` |
| `get_group_list` | 无参数 | `GroupInfo[]` |
| `get_group_member_info` | `group_id: number`；`user_id: number`；`no_cache: boolean = false` | `GroupMemberInfo` |
| `get_group_member_list` | `group_id: number(int64)` | `GroupMemberInfo[]` |
| `get_group_honor_info` | `group_id: number(int64)`；`type: string`，`talkative` / `performer` / `legend` / `strong_newbie` / `emotion` / `all` | `GroupHonorInfo` |

复杂响应对象：

| 对象 | 字段 |
| --- | --- |
| `LoginInfo` | `user_id: number(int64)`、`nickname: string` |
| `StrangerInfo` | `user_id: number(int64)`、`nickname: string`、`sex: male/female/unknown`、`age: number(int32)` |
| `FriendInfo` | `user_id: number(int64)`、`nickname: string`、`remark: string` |
| `GroupInfo` | `group_id: number(int64)`、`group_name: string`、`member_count: number(int32)`、`max_member_count: number(int32)` |
| `GroupMemberInfo` | `group_id: number(int64)`、`user_id: number(int64)`、`nickname: string`、`card: string`、`sex: male/female/unknown`、`age: number(int32)`、`area: string`、`join_time: number(int32)`、`last_sent_time: number(int32)`、`level: string`、`role: owner/admin/member`、`unfriendly: boolean`、`title: string`、`title_expire_time: number(int32)`、`card_changeable: boolean` |
| `GroupHonorInfo` | `group_id: number(int64)`；按 `type` 返回 `current_talkative`、`talkative_list`、`performer_list`、`legend_list`、`strong_newbie_list`、`emotion_list` 中适用的字段 |

`GroupHonorInfo` 子对象：

| 对象 | 字段 |
| --- | --- |
| `current_talkative` | `user_id: number(int64)`、`nickname: string`、`avatar: string`、`day_count: number(int32)` |
| 各 `*_list` 元素 | `user_id: number(int64)`、`nickname: string`、`avatar: string`、`description: string` |

`get_group_member_list` 与 `get_group_member_info` 返回结构相同，但规范明确提醒：同一成员在列表接口和单成员接口中的某些字段可能不同，例如 `area`、`title`；以单成员信息为准。

### 3.5 凭证、媒体、状态与维护 API（11 个）

| API | 参数（类型；默认值） | `data` |
| --- | --- | --- |
| `get_cookies` | `domain: string = 空` | `{cookies: string}` |
| `get_csrf_token` | 无参数 | `{token: number(int32)}` |
| `get_credentials` | `domain: string = 空` | `{cookies: string, csrf_token: number(int32)}` |
| `get_record` | `file: string`，收到的语音文件名；`out_format: string`，支持 `mp3` / `amr` / `wma` / `m4a` / `spx` / `ogg` / `wav` / `flac` | `{file: string}`，转换后的本地文件路径 |
| `get_image` | `file: string`，收到的图片文件名 | `{file: string}`，下载后的本地文件路径 |
| `can_send_image` | 无参数 | `{yes: boolean}` |
| `can_send_record` | 无参数 | `{yes: boolean}` |
| `get_status` | 无参数 | `{online: boolean\|null, good: boolean, ...实现扩展}` |
| `get_version_info` | 无参数 | `{app_name: string, app_version: string, protocol_version: string, ...实现扩展}` |
| `set_restart` | `delay: number = 0` 毫秒；规范建议默认无法重启时尝试约 `2000` | `null`，且 `status` 为 `async` |
| `clean_cache` | 无参数 | `null` |

注意：

- `get_status.online` 为 `null` 表示无法查询在线状态，不能简单等同于 `false`。
- `get_status` 建议只依赖 `online` 和 `good`；其它字段都是实现扩展。
- `get_version_info.protocol_version` 应标识 OneBot 标准版本，例如 `v11`。
- `get_record` 通常需要 OneBot 实现安装 ffmpeg。
- `get_cookies`、`get_csrf_token`、`get_credentials` 返回敏感凭证，必须纳入访问控制和日志脱敏。

### 3.6 隐藏 API（1 个）

| API | 参数 | `data` | 用途 |
| --- | --- | --- | --- |
| `.handle_quick_operation` | `context: object`，可精简的事件对象；`operation: object`，快速操作对象 | `null` | 在 WebSocket 场景下模拟 HTTP POST 快速操作 |

隐藏 API 不建议普通用户直接使用，只供 OneBot 实现内部或 SDK/框架使用。所有隐藏 API 都以点号开头。

## 4. 消息格式、消息段与 CQ 转义

### 4.1 两种消息格式

| 格式 | 示例 | 特点 |
| --- | --- | --- |
| 字符串 | `[CQ:face,id=178]看看我刚拍的照片[CQ:image,file=123.jpg]` | 与 CQ 码兼容；纯文本和多媒体混在同一字符串 |
| 数组 | `[{"type":"text","data":{"text":"你好"}},{"type":"image","data":{"file":"123.jpg"}}]` | 表达能力强，可嵌套、规定参数类型；不需要 CQ 转义 |

数组消息段基本结构：

```json
{
  "type": "image",
  "data": {
    "file": "123.jpg"
  }
}
```

- `type` 为字符串，对应 CQ 码功能名。
- `data` 为对象，可为 `null`。
- 除合并转发相关特殊消息段外，几乎所有消息段参数值都是字符串，以支持与 CQ 码相互转换。即使 `qq`、`id` 看起来是数字，也应序列化为字符串。
- `text` 消息段的 `data.text` 是真实纯文本，不再转义；转回 CQ 字符串时才重新转义。

### 4.2 CQ 码语法

CQ 码形式：

```text
[CQ:功能名,参数名=参数值,参数名=参数值]
```

解析规则：

1. 功能名取 `[CQ:` 后到第一个 `,` 或 `]` 前的部分。
2. 第一个 `,` 后到 `]` 前为参数区。
3. 参数区按 `,` 分割。
4. 每个参数按第一个 `=` 分割；之后的内容仍属于参数值，因此值中可以包含 `=`。
5. 参数值可以包含空格、换行和除 `[],&` 外的特殊符号，但原始 `,` 会分隔参数，必须转义。
6. CQ 码中不应有多余空格，例如不要写 `[CQ:face, id=178]`。

### 4.3 转义规则

纯文本：

| 原始字符 | 转义后 |
| --- | --- |
| `&` | `&amp;` |
| `[` | `&#91;` |
| `]` | `&#93;` |

CQ 码参数值：

| 原始字符 | 转义后 |
| --- | --- |
| `&` | `&amp;` |
| `[` | `&#91;` |
| `]` | `&#93;` |
| `,` | `&#44;` |

示例：

```text
原文：- [x] 使用 `&data` 获取地址
转义：- &#91;x&#93; 使用 `&amp;data` 获取地址
```

```text
[CQ:share,title=震惊&#44;小伙睡觉前居然...,url=http://baidu.com/?a=1&amp;b=2]
```

实现建议：

- 先转义 `&`，再转义其它字符，避免把生成的实体再次转义。
- 只做一轮实体解码，禁止双重解码。例如 `&amp;#91;` 解码一次后应为 `&#91;`，不应继续变成 `[`。
- 不要使用会解码任意 HTML 实体的通用 HTML 解析器；OneBot 只定义上述实体。
- `auto_escape: true` 时建议把整个字符串当作字面纯文本，不解析 CQ 码，也不解码 CQ 实体。

### 4.4 消息段清单

官方文档有 23 个消息段条目，但 `contact`、`music`、`node` 各有两种形态；按 `type` 去重后共 **20 种**。

| `type` | 收 | 发 | 主要 `data` 字段与默认值 | 说明 |
| --- | --- | --- | --- | --- |
| `text` | ✓ | ✓ | `text: string` | 纯文本；不是 CQ 码 |
| `face` | ✓ | ✓ | `id: string` | QQ 表情 ID |
| `image` | ✓ | ✓ | `file: string`；`type: flash` 可选；接收可有 `url`；发送网络 URL 时 `cache = 1`、`proxy = 1`、`timeout` 默认不超时 | `file` 可为收到的文件名、`file://` 绝对路径、HTTP URL、`base64://...` |
| `record` | ✓ | ✓ | `file: string`；`magic = 0`；接收可有 `url`；`cache = 1`、`proxy = 1`、`timeout` 默认不超时 | `magic=1` 表示变声 |
| `video` | ✓ | ✓ | `file: string`；接收可有 `url`；`cache = 1`、`proxy = 1`、`timeout` 默认不超时 | 短视频 |
| `at` | ✓ | ✓ | `qq: string` | QQ 号或 `all` |
| `rps` | ✓ | ✓ | 无 | 猜拳魔法表情 |
| `dice` | ✓ | ✓ | 无 | 掷骰子魔法表情 |
| `shake` | — | ✓ | 无 | 窗口抖动，仅发送 |
| `poke` | ✓ | ✓ | `type: string`、`id: string`；接收可有 `name` | 戳一戳 |
| `anonymous` | — | ✓ | `ignore` 可选，`0/1` | 匿名发消息；无法匿名时是否继续发送 |
| `share` | ✓ | ✓ | `url: string`、`title: string`、`content` 可选、`image` 可选 | 链接分享 |
| `contact` | ✓ | ✓ | `type: qq/group`、`id: string` | 推荐好友或推荐群 |
| `location` | ✓ | ✓ | `lat: string`、`lon: string`、`title` 可选、`content` 可选 | 位置 |
| `music` | — | ✓ | `type: qq/163/xm` + `id`；或 `type=custom` + `url` + `audio` + `title`，`content` / `image` 可选 | 音乐分享、自定义音乐分享 |
| `reply` | ✓ | ✓ | `id: string` | 回复引用的消息 ID |
| `forward` | ✓ | — | `id: string` | 合并转发 ID；需调用 `get_forward_msg` |
| `node` | 特殊 | ✓ | `id: string`；或 `user_id: string`、`nickname: string`、`content: message` | 转发消息节点或自定义节点 |
| `xml` | ✓ | ✓ | `data: string` | XML 内容 |
| `json` | ✓ | ✓ | `data: string` | JSON 内容 |

补充：

- 所有可能值为 `0` / `1` 的参数，也可以使用 `no` / `yes`、`false` / `true`。
- `node` 自定义节点接收时不会直接出现在消息事件的 `message` 中，需要 `get_forward_msg` 获取。
- `get_forward_msg` 返回的数组元素全部为 `node` 消息段。
- `forward.id`、`node.id`、`reply.id` 在消息段中都是字符串；不要因为外观是数字就改成 JSON number。
- 媒体 `file` 字段应被视为不透明标识；不要假设它一定是可访问的本地路径或固定扩展名。

## 5. 消息 ID、flag 与时间单位

### 5.1 消息 ID

| 场景 | 字段 | 规范类型 | 备注 |
| --- | --- | --- | --- |
| 发送 API 响应 | `message_id` | `number (int32)` | 发送结果 |
| 消息事件 | `message_id` | `number (int32)` | 收到消息 |
| `get_msg` 参数/响应 | `message_id` | `number (int32)` | 查询消息 |
| `delete_msg` 参数 | `message_id` | `number (int32)` | 撤回消息 |
| `reply` 消息段 | `id` | `string` | CQ 码兼容 |
| 群/好友撤回通知 | `message_id` | `number (int64)` | 与消息事件类型不一致 |
| `get_msg` 响应 | `real_id` | `number (int32)` | 消息真实 ID，语义由实现定义 |
| 合并转发 | `id` | `string` | 与普通 `message_id` 不是同一字段 |

规范没有定义：

- `message_id` 的唯一性范围（全局、会话、进程还是实现生命周期）。
- `message_id` 是否持久化、重启后是否仍可查询。
- `message_id` 与 QQ 原生 `msgSeq` / `msgUid` 的映射关系。
- `message_id` 是否允许为负数或 0。

建议决策：

- 内部使用 64 位整数存储逻辑消息 ID，对外在发送 API、消息事件、`get_msg`、`delete_msg` 中严格输出有符号 int32 范围的正整数。
- 在同一 OneBot 进程内不复用 ID；建立 `message_id -> 会话 + QQ 原生消息标识` 的映射。
- 事件、`get_msg`、`delete_msg`、`reply` 必须使用同一个逻辑 ID 空间。
- 撤回通知按 int64 反序列化，再映射回内部 ID；不得先截断为 int32。
- 明确文档说明 ID 生命周期。若要求重启后仍可 `get_msg` / `delete_msg`，必须持久化映射；否则明确仅当前进程有效。

### 5.2 flag 与匿名标识

| 字段 | 类型 | 用途 |
| --- | --- | --- |
| 好友/群请求事件 `flag` | `string` | 调用 `set_friend_add_request` / `set_group_add_request` |
| 群消息 `anonymous.id` | `number (int64)` | 匿名用户 ID |
| 群消息 `anonymous.name` | `string` | 匿名用户名称 |
| 群消息 `anonymous.flag` | `string` | 调用 `set_group_anonymous_ban` |

这些值都应视为不透明、可能过期的令牌，不能解析其内部结构，也不能跨事件复用。

### 5.3 时间与时长单位

| 字段/配置 | 单位 |
| --- | --- |
| 事件 `time` | 秒时间戳 |
| `get_msg.time` | 秒时间戳 |
| `join_time` / `last_sent_time` / `title_expire_time` | 秒时间戳 |
| `duration`（禁言、专属头衔） | 秒 |
| `set_restart.delay` | 毫秒 |
| 心跳 `interval` | 毫秒 |
| `api.rate_limit_interval` | 毫秒 |
| 反向 WS 重连间隔 | 毫秒 |
| HTTP POST 超时 | 秒 |

## 6. 事件、通知、请求与元事件

### 6.1 通用字段

所有事件都有：

| 字段 | 类型 | 说明 |
| --- | --- | --- |
| `time` | `number (int64)` | 事件发生时间戳，秒 |
| `self_id` | `number (int64)` | 收到事件的机器人 QQ 号 |
| `post_type` | `string` | `message` / `notice` / `request` / `meta_event` |

事件通过 HTTP POST、正向 WS、反向 WS 推送时均为 JSON。`event.message_format` 默认 `string`，可设为 `array`。

### 6.2 消息事件

#### 私聊消息

| 字段 | 类型/值 |
| --- | --- |
| `message_type` | `private` |
| `sub_type` | `friend` / `group` / `other`；`group` 表示群临时会话 |
| `message_id` | `number (int32)` |
| `user_id` | `number (int64)` |
| `message` | `message`，字符串或数组 |
| `raw_message` | `string` |
| `font` | `number (int32)` |
| `sender` | `object` |

私聊 `sender`：`user_id: int64`、`nickname: string`、`sex: male/female/unknown`、`age: int32`。

#### 群消息

| 字段 | 类型/值 |
| --- | --- |
| `message_type` | `group` |
| `sub_type` | `normal` / `anonymous` / `notice` |
| `message_id` | `number (int32)` |
| `group_id` | `number (int64)` |
| `user_id` | `number (int64)` |
| `anonymous` | `object` 或 `null` |
| `message` / `raw_message` / `font` / `sender` | 同私聊 |

群消息 `anonymous`：`id: int64`、`name: string`、`flag: string`。

群消息 `sender`：`user_id`、`nickname`、`card`、`sex`、`age`、`area`、`level`、`role`、`title`。其中 `role` 为 `owner` / `admin` / `member`。

重要限制：

- `sender` 各字段是“尽最大努力提供”，不保证存在，也不保证完全正确；缓存可能过期。
- 匿名消息的 `sender` 不具有参考价值，应使用 `anonymous`。
- `raw_message` 始终是字符串；即使 `message` 配置为数组，`raw_message` 也不会变成数组。

### 6.3 通知事件

| `notice_type` | `sub_type` | 关键字段 |
| --- | --- | --- |
| `group_upload` | — | `group_id`、`user_id`、`file:{id,name,size,busid}` |
| `group_admin` | `set` / `unset` | `group_id`、`user_id` |
| `group_decrease` | `leave` / `kick` / `kick_me` | `group_id`、`operator_id`、`user_id` |
| `group_increase` | `approve` / `invite` | `group_id`、`operator_id`、`user_id` |
| `group_ban` | `ban` / `lift_ban` | `group_id`、`operator_id`、`user_id`、`duration:int64` |
| `friend_add` | — | `user_id` |
| `group_recall` | — | `group_id`、`user_id`、`operator_id`、`message_id:int64` |
| `friend_recall` | — | `user_id`、`message_id:int64` |
| `notify` | `poke` | `group_id`、`user_id`、`target_id` |
| `notify` | `lucky_king` | `group_id`、`user_id`、`target_id` |
| `notify` | `honor` | `group_id`、`honor_type: talkative/performer/emotion`、`user_id` |

`group_decrease` 中，主动退群时 `operator_id` 与 `user_id` 相同。`file.size` 和 `file.busid` 为 `number (int64)`；规范注明 `busid` 的作用目前不清楚。

### 6.4 请求事件

| `request_type` | `sub_type` | 关键字段 |
| --- | --- | --- |
| `friend` | — | `user_id`、`comment`、`flag` |
| `group` | `add` / `invite` | `group_id`、`user_id`、`comment`、`flag` |

`flag` 是后续处理请求时必须原样传回的不透明字符串。

### 6.5 元事件

| `meta_event_type` | `sub_type` | 关键字段 | 推送限制 |
| --- | --- | --- | --- |
| `lifecycle` | `enable` / `disable` / `connect` | 无额外字段 | `enable` / `disable` 仅 HTTP POST；`connect` 仅正向和反向 WS |
| `heartbeat` | — | `status: object`、`interval: number(int64)` 毫秒 | 按配置周期推送 |

心跳 `status` 的结构与 `get_status` 返回内容相同。心跳默认关闭，官方样例默认间隔 `15000` 毫秒。

### 6.6 快速操作

快速操作只用于 HTTP POST 的事件响应。响应体每个字段都是可选的；只有字段存在时才执行操作。

| 事件 | 快速操作字段 | 默认行为 |
| --- | --- | --- |
| 私聊消息 | `reply: message`、`auto_escape: boolean` | 不回复；`auto_escape` 默认不转义 |
| 群消息 | `reply`、`auto_escape`、`at_sender`、`delete`、`kick`、`ban`、`ban_duration` | 不回复；`at_sender=true`；不撤回、不踢、不禁言；`ban_duration=1800` 秒 |
| 好友请求 | `approve: boolean`、`remark: string` | 不处理；无备注 |
| 群请求/邀请 | `approve: boolean`、`reason: string` | 不处理；无理由 |

群消息快速操作限制：

- `at_sender` 对匿名发送者无效。
- `kick` 不拒绝此人后续加群请求，且对匿名发送者无效。
- `ban` 对匿名用户也有效。
- WebSocket 场景需要调用 `.handle_quick_operation`，不能把事件当作 HTTP 响应返回。

## 7. 四种通信方式的行为

所有通信方式传输的数据都使用 UTF-8 编码；WebSocket 消息和事件 JSON 也都使用 UTF-8。

### 7.1 HTTP：OneBot 为服务端

- 监听路径：`/:action` 或 `/:action/`，例如 `/send_private_msg`。
- 方法：GET、POST。
- 参数来源：query、`application/x-www-form-urlencoded`、`application/json`。
- query/form 参数值必须 URL 编码。
- 使用 query/form 时可由字符串解析出 number、boolean 等类型；JSON 中使用字符串作为参数值时也应按目标类型解析。
- POST 使用表单或 JSON 时，`Content-Type` 必须分别为 `application/x-www-form-urlencoded` 或 `application/json`。
- 响应状态码见第 2.3 节；只有 HTTP 200 才保证响应体是 OneBot JSON 信封。

### 7.2 HTTP POST：OneBot 为客户端推送事件

请求：

```http
POST / HTTP/1.1
Host: 127.0.0.1:8080
Content-Type: application/json
X-Self-ID: 10001000
X-Signature: sha1=f9ddd4863ace61e64f462d41ca311e3d2c1176e2
```

- 正文是事件 JSON。
- `X-Self-ID` 与正文 `self_id` 一致。
- 配置 `secret` 后，`X-Signature` 为 `sha1=` 加 HMAC-SHA1 十六进制摘要；密钥是 `secret`，消息是**原始 HTTP 正文字节**。
- 校验签名时必须使用原始 body，不能先 JSON 解析再重新序列化。

响应：

- 不需要快速操作时返回 HTTP `204` 或空正文。
- 需要快速操作时返回 JSON；规范当前不判断响应 `Content-Type`，但建议 `application/json`。
- 后端必须在处理完毕后返回响应，否则 OneBot 会一直等待直到超时。
- 官方样例 `http_post.timeout=0` 表示不设置超时；部署时建议设置有限值，避免事件处理永久阻塞。

### 7.3 正向 WebSocket：OneBot 为服务端

| 路径 | 能力 |
| --- | --- |
| `/api`、`/api/` | 客户端调用 API |
| `/event`、`/event/` | OneBot 推送事件 |
| `/` | 同一连接同时提供 API 与事件 |

行为：

- 所有消息均为 JSON。
- `/api` 请求结构为 `{action, params?, echo?}`；`params` 无参数时可省略。
- 响应结构同 HTTP 200 响应，并携带请求中的 `echo`。
- `/event` 推送格式与 HTTP POST 事件正文一致，但没有 `X-Signature` 等价物，也不处理客户端返回数据。
- 同时启用 HTTP POST 和 `/event` 时，OneBot 先进行 HTTP POST 上报并处理其快速操作，然后再向所有已连接 `/event` 客户端推送事件。

### 7.4 反向 WebSocket：OneBot 为客户端

OneBot 主动连接用户提供的 URL，连接角色由请求头 `X-Client-Role` 表示：

| 角色 | 能力 |
| --- | --- |
| `API` | OneBot 向该连接发送 API 调用 |
| `Event` | OneBot 向该连接推送事件 |
| `Universal` | 同一连接同时提供 API 和事件 |

连接请求示例：

```http
GET /ws/api HTTP/1.1
Host: 127.0.0.1:8080
Connection: Upgrade
Upgrade: websocket
X-Self-ID: 10001000
X-Client-Role: API
```

- `X-Self-ID` 是当前建立连接的机器人 QQ 号。
- API 与 Event 客户端可以指向同一个 URL，但这是两条独立连接，接收端必须能正确区分；Universal 是一条连接。
- 断线后按 `ws_reverse.reconnect_interval` 不断重连，官方样例默认 `3000` 毫秒。
- 连接建立后的 JSON 消息用法与正向 WebSocket 相同。

### 7.5 鉴权

| 通信方式 | 鉴权方式 |
| --- | --- |
| HTTP | `Authorization: Bearer <access_token>`；特殊情况下可用 query 参数 `access_token` |
| 正向 WebSocket | `Authorization: Bearer <access_token>`；规范也允许 query 参数 `access_token` |
| 反向 WebSocket | OneBot 连接时携带 `Authorization: Bearer <access_token>` |
| HTTP POST | 不使用 access token；使用 `secret` 对原始正文做 HMAC-SHA1 签名 |

安全建议：

- 优先使用 `Authorization` 头，避免 query token 进入访问日志。
- HTTP POST 签名只证明正文来自持有 secret 的 OneBot，不替代接收端自身的访问控制。
- WebSocket 没有 HTTP POST 的 HMAC 签名机制；远程连接应使用 `wss://` 并验证 access token。

### 7.6 官方样例配置默认值

> 以下键名是官方样例名称；不同 OneBot 实现可以自行定义名称，但应在样例配置中给出映射。

| 配置项 | 默认值 | 说明 |
| --- | --- | --- |
| `http.enable` | `true` | 启用 HTTP |
| `http.host` | `0.0.0.0` | HTTP 监听地址 |
| `http.port` | `5700` | HTTP 端口 |
| `http_post.enable` | `true` | 启用 HTTP POST |
| `http_post.url` | 空 | 事件上报 URL |
| `http_post.timeout` | `0` | 秒；0 表示不设置超时 |
| `http_post.secret` | 空 | 上报签名密钥 |
| `ws.enable` | `false` | 启用正向 WebSocket |
| `ws.host` | `0.0.0.0` | 正向 WS 监听地址 |
| `ws.port` | `6700` | 正向 WS 端口 |
| `ws_reverse.enable` | `true` | 启用反向 WebSocket |
| `ws_reverse.url` | 空 | API、Event、Universal 共用 URL |
| `ws_reverse.api_url` | 空 | 为空时使用 `ws_reverse.url` |
| `ws_reverse.event_url` | 空 | 为空时使用 `ws_reverse.url` |
| `ws_reverse.use_universal_client` | `false` | 是否使用 Universal |
| `ws_reverse.reconnect_interval` | `3000` | 毫秒 |
| `auth.access_token` | 空 | access token |
| `event.message_format` | `string` | 事件消息格式 |
| `heartbeat.enable` | `false` | 启用心跳 |
| `heartbeat.interval` | `15000` | 毫秒 |
| `api.rate_limit_interval` | `500` | 毫秒 |

## 8. 规范中的明确默认值速查

| 类别 | 默认值 |
| --- | --- |
| 发送消息 `auto_escape` | `false` |
| `send_like.times` | `1` |
| `set_group_kick.reject_add_request` | `false` |
| `set_group_ban.duration` | `1800` 秒 |
| `set_group_anonymous_ban.duration` | `1800` 秒 |
| `set_group_whole_ban.enable` | `true` |
| `set_group_admin.enable` | `true` |
| `set_group_anonymous.enable` | `true` |
| `set_group_card.card` | 空字符串 |
| `set_group_leave.is_dismiss` | `false` |
| `set_group_special_title.special_title` | 空字符串 |
| `set_group_special_title.duration` | `-1` |
| `set_friend_add_request.approve` | `true` |
| `set_friend_add_request.remark` | 空字符串 |
| `set_group_add_request.approve` | `true` |
| `set_group_add_request.reason` | 空字符串 |
| `get_stranger_info.no_cache` | `false` |
| `get_group_info.no_cache` | `false` |
| `get_group_member_info.no_cache` | `false` |
| `get_cookies.domain` / `get_credentials.domain` | 空字符串 |
| `set_restart.delay` | `0` 毫秒 |
| 图片/语音/视频网络发送 `cache` | `1` |
| 图片/语音/视频网络发送 `proxy` | `1` |
| 图片/语音/视频网络发送 `timeout` | 不超时 |
| 语音 `magic` | `0` |
| 群消息快速操作 `at_sender` | `true` |
| 群消息快速操作 `ban_duration` | `1800` 秒 |
| 事件消息格式 | `string` |

## 9. 明确歧义与建议决策

以下均为规范未完全定义或存在内部不一致的事项。建议作为 QQBot 的项目决策写入实现文档和测试。

| 议题 | 规范现状/风险 | 建议决策（非规范原文） |
| --- | --- | --- |
| `message_id` 生命周期与唯一性 | 只规定类型，未规定唯一范围、持久化、与 QQ 原生 ID 的关系 | 内部 int64、对外 int32 正整数；进程内不复用；建立持久化映射可选，但必须明确生命周期 |
| 撤回通知 `message_id:int64` 与消息事件 `int32` 不一致 | 客户端若统一用 int32 可能溢出或截断 | 全链路按 int64 接收；普通消息 ID 仍输出 int32 子集；撤回通知保留 int64 |
| 失败 `retcode` | 只规定非 0/1，没有统一错误码 | 使用实现自有错误码，避开 `0`、`1`、`1400/1401/1403/1404`；`data:null`；可增加 `message` 扩展但客户端不得依赖 |
| `echo` 缺省与显式 `null` | 规定有则原样返回，但未规定无 `echo` 时是否省略 | 未提供时省略 `echo`；显式提供 `null` 时返回 `"echo": null`；完整保留任意 JSON 值 |
| `_async` 与 `_rate_limited` 组合 | 未定义 `_async_rate_limited` 或 `_rate_limited_async` | 单个后缀必须支持；组合后缀作为扩展同时接受两种顺序，语义为排队后异步执行，`status=async` |
| HTTP 多来源参数优先级 | 允许 query/form/JSON，但未定义冲突优先级和重复键 | 定义 `JSON body > urlencoded form > query`；同一来源重复键返回 400；冲突值按优先级覆盖并记录调试日志 |
| 字符串到 number/boolean 的解析 | 要求实现解析，但未定义词法规则和溢出行为 | JSON 原生类型保持严格；query/form/JSON 字符串接受十进制整数、`true/false`、`1/0`；溢出或非法值返回 400 / WS 1400 |
| `send_msg` 的 ID 推断 | 规定可由 `*_id` 推断，但 both/neither 情况未定义 | 必须恰好提供一个有效 ID；`message_type` 与 ID 冲突或两者都提供时返回 400 / 1400 |
| 未知 CQ 码 | 未规定发送时应报错还是当纯文本 | 接收侧保留 `raw_message`，未知片段按 text 保留；发送侧返回 failed，避免静默改变语义 |
| `auto_escape=true` 的实体处理 | 只说明不解析 CQ 码 | 整串按字面文本处理，不做 CQ 实体解码；数组消息不受 `auto_escape` 影响 |
| 未知消息段 `type` | 未规定行为 | 反序列化保留原对象，业务层明确报 unsupported；不得静默丢弃 |
| 反向 Universal URL | 规定 Universal 单连接，但未明确 `api_url` / `event_url` / `url` 的选择 | Universal 模式只使用 `ws_reverse.url`；忽略分离的 API/Event URL，并在配置文档中写明 |
| HTTP POST 默认超时 0 | 0 表示不超时，可能永久阻塞事件分发 | 兼容规范默认值，但部署模板强烈建议设置有限秒数；实现可提供安全上限 |
| HTTP 不支持的方法 | 只规定 GET/POST，未规定 PUT/DELETE 等 | 返回 405 作为实现扩展，并在文档说明；不要静默执行业务操作 |
| WS malformed JSON | 只给出 1400 对应 HTTP 400 | 无法解析为 API 请求对象时返回 `status=failed`、`retcode=1400`、`data=null`；无 `echo` 时不伪造 |
| 配置键名 | 官方明确键名仅供参考 | 发布 QQBot 实际配置键与官方样例键的映射表；不要声称键名跨实现强制一致 |
| `get_status` 扩展字段 | 允许实现自行添加 | 客户端只依赖 `online` / `good`；QQBot 扩展字段使用独立命名空间或文档标注 |
| 事件 `sender` 字段缺失 | 规范明确尽最大努力提供 | 反序列化字段可选；匿名消息以 `anonymous` 为准；不得因缺字段拒绝整个事件 |

## 10. 常见兼容陷阱清单

1. **把 HTTP 200 当成功**：必须检查 `status` 和 `retcode`。
2. **把 `retcode=1` 当普通失败**：它表示异步已提交。
3. **忽略异步 `data=null`**：不要尝试从异步发送响应读取 `message_id`。
4. **把 `echo` 当字符串**：它可以是对象、数组、数字、布尔或 `null`。
5. **把事件 `message` 当永远是字符串**：配置可为数组；`raw_message` 才是固定字符串。
6. **把消息段数字 ID 当 JSON number**：`face.id`、`at.qq`、`reply.id` 等通常是字符串。
7. **混淆转义场景**：纯文本不转义 `,`；CQ 参数值必须转义 `,`；数组消息不转义。
8. **双重解码实体**：`&amp;#91;` 只能解码一次。
9. **用 HTML 解析器处理 CQ 码**：会引入规范未定义的实体和大小写规则。
10. **忽略 `auto_escape` 默认 false**：用户文本中的 `[CQ:...]` 默认会被解析。
11. **混淆秒和毫秒**：事件时间、禁言时长是秒；心跳、重启延迟、限速、WS 重连是毫秒。
12. **把 `online:null` 当 `false`**：它表示无法查询。
13. **假设 `sender` 字段完整**：字段可能缺失或过期；匿名消息 sender 不可靠。
14. **混淆 HTTP POST 快速操作与 WS 事件**：WS 推送不处理响应快速操作。
15. **同时启用 HTTP POST 和 `/event` 时重复处理**：规范顺序是 POST 先处理，再广播给 `/event`；业务层必须去重。
16. **把正向 WS `/api` 和 `/event` 当同一路径**：`/` 才是合并路径。
17. **把反向 WS API/Event 当一条连接**：只有 Universal 是一条连接。
18. **签名校验使用重序列化 JSON**：必须对原始 body 字节做 HMAC-SHA1。
19. **忽略 access token query 回退**：部分老客户端可能使用 `?access_token=...`。
20. **假设撤回通知 ID 是 int32**：规范写的是 int64。
21. **混淆 `forward.id`、`node.id`、`reply.id` 与普通 `message_id`**：它们都是字符串字段，生命周期也不同。
22. **假设 `get_group_member_list` 与单成员接口完全一致**：规范明确某些字段可能不同。
23. **忽略 `set_restart` 会中断当前 API 请求**：它必须异步执行。
24. **忽略媒体格式依赖**：`get_record` 通常依赖 ffmpeg。
25. **把凭证 API 当普通只读接口**：cookies、CSRF token、credentials 都是敏感数据。
26. **在 JavaScript 客户端直接解析 int64 JSON number**：超过 `2^53-1` 会丢精度；服务端应使用 64 位整数并输出精确十进制。

## 11. 验证矩阵：离线可验证与真实 QQ 必验

### 11.1 不需要真实 QQ 即可验证

| 项目 | 验证方式 |
| --- | --- |
| API 路由、GET/POST、query/form/JSON | 本地 HTTP 集成测试 |
| HTTP 状态码与 JSON 信封 | 合成成功、失败、异步、未知 action |
| WS `/api`、`/event`、`/` 与 `echo` | 本地 WS 客户端 |
| 反向 WS API/Event/Universal 角色与重连 | 本地 WS 服务端 |
| access token 与 HMAC-SHA1 | 固定密钥和原始 body 向量 |
| CQ 解析、转义、往返转换 | 纯函数单元测试和属性测试 |
| 消息段 schema 与默认值 | JSON 反序列化测试 |
| 事件序列化与快速操作 | 合成事件 + HTTP POST 响应 |
| int64 序列化与精度 | 大整数测试向量 |
| 心跳间隔、秒/毫秒单位 | 合成元事件与配置测试 |

### 11.2 必须真实 QQ 验证的能力

| 能力 | 必验内容 |
| --- | --- |
| 登录与身份 | 扫码/票据登录、`self_id`、`get_login_info`、掉线与重连 |
| 私聊/群消息发送 | 文字、CQ、数组、`auto_escape`、临时会话、频率限制 |
| 消息 ID | 发送返回 ID、事件 ID、`get_msg`、`delete_msg`、`reply` 的同一性 |
| 撤回 | 自己撤回、他人撤回、群/私聊撤回通知、ID 映射 |
| 好友与陌生人 | 好友列表、备注、陌生人资料、缓存更新 |
| 群与成员 | 群列表、容量、角色、名片、成员字段完整度 |
| 群管理 | 踢人、禁言、解除禁言、全员禁言、管理员、匿名、退群/解散、专属头衔 |
| 好友/群申请 | flag 生命周期、同意/拒绝、备注/理由、邀请入群 |
| 图片/语音/视频 | 接收文件名与 URL、上传/下载、Base64、`get_image`、`get_record`、格式转换 |
| 合并转发 | `forward` 接收、`node` 发送、`get_forward_msg` 展开、长消息限制 |
| 通知事件 | 文件上传、管理员变动、成员增减、禁言、撤回、戳一戳、运气王、荣誉 |
| 群荣誉 | 各 `type` 返回值、龙王和历史列表字段 |
| 运行状态 | `online`、`good`、心跳、生命周期事件、进程重启 |
| 凭证接口 | cookies、CSRF token、credentials 的实际可用域与过期行为 |
| 风控与限速 | `_rate_limited` 实际排队、腾讯频率限制、封号风险 |
| 经典协议兼容性 | 不同 QQ 版本、账号类型、网络环境下字段和命令是否变化 |

本次审查没有执行上表任何真实 QQ 验证。OneBot 规范只能证明“接口应长什么样、如何通信”，不能证明 QQBot 背后的经典 QQ 协议能够实现全部 API。

## 12. 最终建议

1. 先实现严格的消息模型、CQ 转义、API 信封、四种通信和事件序列化；这些都可以用合成数据做高覆盖率测试。
2. 将 38 个公开 API 做成能力表，明确“已实现 / 仅 mock / 真实 QQ 待验证 / 不支持”，不要把规范支持误写为协议已支持。
3. 对 `message_id`、失败 `retcode`、HTTP 参数优先级、组合后缀、未知 CQ 码等尽早固定项目决策，并加入一致性测试。
4. 真实 QQ 验证优先覆盖：登录、文字收发、消息 ID、撤回、群成员、群管理、图片；其余 API 在经典协议上可能受版本、权限、风控或字段缺失限制。
5. 任何凭证、cookies、CSRF token、access token、HTTP POST secret 都不得写入日志或公开文档。
