# BetterGI 外部访问服务设计

本文说明外部访问服务的监听、令牌、鉴权和日志协议。接口范围和分层见[外部接口对接范围](external-api.md)，全部接口的参数和示例见[外部接口文档](../api/external-api.md)。

## 目标与边界

外部访问服务为本机程序和 BetterGI 内部 WebView2 页面提供统一的 HTTP、WebSocket 与 MCP 入口。

每个实例各有一套服务，只监听 loopback 地址，HTTP、WebSocket 和 MCP 共用一个端口。主实例使用设置中的端口，默认 `30648`；子实例从下一个端口开始使用第一个可用的端口。实时日志只由主实例提供。三项功能默认关闭；全部关闭时不创建监听器。端口被占用或宿主启动失败只会更新设置页状态并写入日志，不影响 WPF 主程序继续运行。

## 分层

1. 操作类和 `ExternalOperationRegistry` 定义与传输无关的能力，统一错误码。
2. HTTP 与 MCP 适配层把各自的请求转换为“操作 ID + JSON 参数”，不重复实现业务逻辑。
3. `ExternalLogHub`、`ExternalLogSink` 和 `ExternalLogWebSocketHandler` 负责日志采集、回放与实时传输。
4. `ExternalWebServer` 建立独立的 `WebApplication`，负责 loopback 监听、端口选择、路由与中间件；`ExternalAccessHost` 管理它的生命周期，并向主实例上报地址。

## 配置与生命周期

配置位于 `AllConfig.ExternalAccessConfig`，并继续由现有配置服务保存到 `User/config.json`：

| 配置项 | 默认值 | 生效时机 |
|---|---:|---|
| `HttpApiEnabled` | `false` | 重启 BetterGI 后 |
| `WebSocketEnabled` | `false` | 重启 BetterGI 后 |
| `McpEnabled` | `false` | 重启 BetterGI 后 |
| `Port` | `30648` | 重启 BetterGI 后 |

访问令牌单独保存在 `User/ExternalAccess/token.json`，各实例共用。任一功能启用且没有令牌时，服务会生成 256-bit 随机值，转换为无填充的 Base64Url 字符串并立即保存。各实例按文件修改时间重新读取，因此重新生成后，所有实例的旧令牌立即失效。设置页只显示脱敏值，提供复制和重新生成操作。BetterGI 不向 WebView2 页面自动注入令牌，调用页面必须自行提供。

服务在其他后台服务全部启动后才开始监听，接口可用时软件已经能响应操作。

## MCP

MCP 使用 `ModelContextProtocol.AspNetCore` 的无状态 Streamable HTTP 传输，主实例挂载在 `/mcp`，子实例为 `/i/<实例 ID>/mcp`，不提供旧式 SSE 端点。工具由操作注册表生成。未启用 MCP 时不映射该路由。

## 网页版

启用 HTTP API 时，主实例在根地址提供程序目录下 `webui` 文件夹中的网页；子实例不提供，网页通过主实例的实例列表取得各子实例的地址。

- 网页文件不含数据，因此不要求令牌，Host 校验照常进行。`/api`、`/mcp`、`/ws` 不受影响。
- 找不到对应文件、也没有扩展名的地址返回 `index.html`，由网页自己处理；缺少的脚本、图片返回 `404`。没有网页文件时显示说明。
- 响应带 `Cache-Control: no-cache`，更新软件后不会继续使用旧网页。
- 设置页的“打开网页版”用默认浏览器打开 `http://127.0.0.1:<端口>/#token=<令牌>`。`#` 之后的内容不会发送给服务，网页应在读取后立即从地址栏清除。

## 鉴权、CORS 与本机边界

- HTTP API（包括接口描述 `/api/v1/openapi.json`）与 MCP 要求 `Authorization: Bearer <token>`，缺失或错误时返回 `401`。
- 令牌通过固定时间比较校验，服务日志不得记录令牌。
- CORS 允许任意 Origin、Header 和 Method，不允许 Cookie 或 credentials；预检 `OPTIONS` 不要求鉴权。
- WebSocket 日志同样需要令牌。浏览器不能为 WebSocket 设置请求头，因此只有这个地址另外接受 `?access_token=<token>`。日志可能包含路径、脚本名、异常堆栈等信息。
- Kestrel 只监听 loopback；额外的 Host 校验只接受 `localhost` 或 loopback IP，降低 DNS rebinding 风险。

## WebSocket 日志协议

连接地址为：

```text
ws://127.0.0.1:30648/ws/v1/logs?minimumLevel=Information
```

`minimumLevel` 可省略，默认值为 `Information`，并接受 Serilog 日志级别名称。值无效时握手请求返回 `400`。

`instanceId` 可省略；填写后只接收这个实例的日志。

主实例同时提供正在运行的子实例的日志，由子实例经实例通信转发，正文和异常各保留前 3000 字。

连接建立后先按时间顺序回放满足条件的最近日志（每个实例各保留 200 条），再持续推送实时日志。每个客户端拥有容量 512 的独立有界队列；队列满时丢弃最旧消息，不阻塞日志与业务线程，并在下一次发送前推送累计丢弃通知。

日志消息字段如下：

| 字段 | 含义 |
|---|---|
| `sequence` | 进程内递增序号 |
| `timestampUtc` | UTC 时间戳 |
| `level` | 日志级别 |
| `source` | 日志来源 |
| `message` | 已渲染消息 |
| `exception` | 异常文本；没有异常时为空 |
| `instanceId` | 实例 ID，与实例接口一致 |
| `instance` | BetterGI 进程标识，与日志文件一致 |

丢弃通知为独立 JSON 消息，包含 `type: "dropped"` 与 `count`。服务支持多个并发客户端，并在客户端断开或应用退出时取消订阅并释放连接资源。
