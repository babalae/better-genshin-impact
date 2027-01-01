# BetterGI 外部访问服务设计

本文说明外部访问服务的监听、令牌、鉴权和日志协议。接口范围和分层见[外部接口对接范围](external-api.md)，全部接口的参数和示例见[外部接口文档](../api/external-api.md)。

## 目标与边界

外部访问服务为本机程序和 BetterGI 内部 WebView2 页面提供统一的 HTTP、WebSocket 与 MCP 入口。

服务只由主程序提供，只监听 loopback 地址，HTTP、WebSocket 和 MCP 共用一个端口，默认 `30648`；其他账号的游戏也从这里操作，用 `account` 区分。三项功能默认关闭；全部关闭时不创建监听器。端口被占用或宿主启动失败只会更新设置页状态并写入日志，不影响 WPF 主程序继续运行。

## 分层

1. 操作类和 `ExternalOperationRegistry` 定义与传输无关的能力，统一错误码。
2. HTTP 与 MCP 适配层把各自的请求转换为“操作 ID + JSON 参数”，不重复实现业务逻辑。
3. `ExternalLogWebSocketHandler` 把日志发给客户端。日志的采集、汇总和回放由公共的 `LogHub`、`LogHubSink`（`Service/Logging`）负责，启动页的日志也用它们。
4. `ExternalWebServer` 建立独立的 `WebApplication`，负责 loopback 监听、路由与中间件；`ExternalAccessHost` 管理它的生命周期。

## 配置与生命周期

配置位于 `AllConfig.ExternalAccessConfig`，并继续由现有配置服务保存到 `User/config.json`：

| 配置项 | 默认值 | 生效时机 |
|---|---:|---|
| `HttpApiEnabled` | `false` | 立即 |
| `WebSocketEnabled` | `false` | 立即 |
| `McpEnabled` | `false` | 立即 |
| `Port` | `30648` | 立即 |
| `LimitedTokenCanRunTasks`、`LimitedTokenCanOperateGame`、`LimitedTokenCanEditPlans`、`LimitedTokenCanChangeSettings`、`LimitedTokenCanManageSoftware` | `true` | 下一个请求 |
| `LimitedTokenCanShutdown` | `false` | 下一个请求 |

打开第一个开关时开始监听，关闭最后一个开关时停止监听并断开全部连接。三项功能共用一个端口，因此切换其中一项或修改端口时会重新监听，已有连接会短暂断开，由调用方重新连接。未完成的请求最多等待 2 秒。启动失败（例如端口被占用）时开关保持打开，再次修改开关或端口会重试。

访问令牌单独保存在 `User/ExternalAccess/token.json`。令牌分为完全访问和受限两种，权限见[权限和令牌](external-api.md#34-权限和令牌)。任一功能启用且缺少某种令牌时，服务会生成 256-bit 随机值，转换为无填充的 Base64Url 字符串并立即保存。两种令牌分别重新生成，重新生成后旧令牌立即失效。设置页只显示脱敏值，提供复制和重新生成操作。BetterGI 不向 WebView2 页面自动注入令牌，调用页面必须自行提供。

服务在其他后台服务全部启动后才开始监听，接口可用时软件已经能响应操作。

## MCP

MCP 使用 `ModelContextProtocol.AspNetCore` 的无状态 Streamable HTTP 传输，挂载在 `/mcp`，不提供旧式 SSE 端点。工具由操作注册表生成，只列出令牌有权限使用的，见[权限和令牌](external-api.md#34-权限和令牌)。未启用 MCP 时不映射该路由。

## 鉴权、CORS 与本机边界

- HTTP API（包括接口描述 `/api/v1/openapi.json`）与 MCP 要求 `Authorization: Bearer <token>`，缺失或错误时返回 `401`，受限令牌没有权限时返回 `403`。
- 令牌通过固定时间比较校验，服务日志不得记录令牌。
- CORS 允许任意 Origin、Header 和 Method，不允许 Cookie 或 credentials；预检 `OPTIONS` 不要求鉴权。在线的网页版因此可以直接访问本机接口，BetterGI 自身不提供网页。
- WebSocket 日志同样需要令牌，受限令牌还需要“管理软件”权限，否则返回 `403`。浏览器不能为 WebSocket 设置请求头，因此只有这个地址另外接受 `?access_token=<token>`。日志可能包含路径、脚本名、异常堆栈等信息。
- Kestrel 只监听 loopback；额外的 Host 校验只接受 `localhost` 或 loopback IP，降低 DNS rebinding 风险。

## WebSocket 日志协议

连接地址为：

```text
ws://127.0.0.1:30648/ws/v1/logs?minimumLevel=Information
```

`minimumLevel` 可省略，默认值为 `Information`，并接受 Serilog 日志级别名称。值无效时握手请求返回 `400`。

`account` 可省略；填写账号的名称、UID 或 ID 后只接收这个账号的后台进程的日志；在本机玩时，日志属于主程序。

桌面分身和网页版云原神的日志由后台进程经命名管道转发，正文和异常各保留前 3000 字。

连接建立后先按时间顺序回放满足条件的最近日志（每个进程各保留 1000 条），再持续推送实时日志。每个客户端拥有容量 512 的独立有界队列；队列满时丢弃最旧消息，不阻塞日志与业务线程，并在下一次发送前推送累计丢弃通知。

日志消息字段如下：

| 字段 | 含义 |
|---|---|
| `sequence` | 进程内递增序号 |
| `timestampUtc` | UTC 时间戳 |
| `level` | 日志级别 |
| `source` | 日志来源 |
| `message` | 已渲染消息 |
| `exception` | 异常文本；没有异常时为空 |
| `account` | 在哪个账号的桌面分身或网页版云原神中产生，内容为账号 ID；主程序自己的日志为空 |
| `instance` | BetterGI 进程标识，与日志文件一致 |

丢弃通知为独立 JSON 消息，包含 `type: "dropped"` 与 `count`。服务支持多个并发客户端，并在客户端断开或应用退出时取消订阅并释放连接资源。
