# 外部接口（HTTP / MCP）对接范围

状态：第 5 版，三批接口、为网页版补充的内容和底层操作能力均已实现，编译和单元测试通过，未在真实环境验收。

对接时请看[外部接口文档](../api/external-api.md)，其中有全部接口的参数和示例 JSON；本文说明范围和设计原因。

版本记录：

- 第 1 版：对接范围、分层和三批划分。
- 第 5 版（本版）：开放看画面和操作键鼠的底层能力，见第 13 节。
- 第 4 版：为网页版补充 7 个接口、接口描述、子实例日志汇总和数据变化事件，见第 12 节。
- 第 3 版：实施后与设计的差异，见第 10 节。
- 第 2 版按评审意见修改：
  - 主实例可以新建、启动、删除云原神实例，以及启动桌面分身；子实例的接口就绪后，只能直接调用子实例。
  - 新增实例发现机制（3.2 节）。
  - 键鼠录制、攻略小窗移出范围。
  - 日志 WebSocket 改为需要令牌；其余待确认项按原方案确定，见第 11 节。

监听、令牌和日志协议见 [外部访问服务设计](external-access.md)；实例分工见 [三种实例的能力边界](instance-capability-boundaries.md)。

## 1. 结论

- **目标**：网页、QQ 机器人等程序通过本地接口操作 BetterGI。
- **每个实例各有一套接口**，只操作自己。要操作哪个实例，就调用哪个实例的地址。
- **只有主实例提供**：实例的发现、新建、启动、删除，以及日志。
- **接口就绪是分界线**：子实例的接口就绪之前，由主实例负责把它启动起来；就绪之后，一切操作直接调用子实例，主实例不代为转发。
- **其余能力全部纳入范围**，分三批实现；少数除外，见第 6 节。
- **接口与 HTTP 无关**：先定义“操作”，HTTP、MCP 和以后的其他接入方式都只是操作的入口。

典型流程（QQ 机器人让还没启动的“小号”去刷材料）：

```text
1. GET  主实例/instances                  找到“小号”，状态为 stopped
2. POST 主实例/instances/{id}/start       启动它
3. GET  主实例/instances/{id}             等到状态变为 ready，得到 baseUrl
   ── 从这里开始只调用小号自己的接口 ──
4. GET  {baseUrl}/quick-run/items?q=绮良良  搜索能跑什么
5. POST {baseUrl}/quick-run/runs          开始运行，得到 runId
6. GET  {baseUrl}/events                  等待运行结束的事件
7. GET  {baseUrl}/runs/{runId}            取结果；需要时再取一张截图
8. POST {baseUrl}/system/shutdown         用完后关闭小号
```

## 2. 分层

```text
HTTP 路由     MCP 工具     以后的接入方式（中转服务、命名管道等）
      \          |          /
       操作注册表 + 事件中心          与传输方式无关
                 |
             各领域的操作类           参数检查、DTO 转换、错误码
                 |
  GameRuntimeService、IPuloniaTaskService、QuickRunService 等现有服务
```

规则：

1. **一个能力只实现一次。** 操作类接收一个请求 DTO，返回一个响应 DTO，不出现 `HttpContext`、状态码或 MCP 类型。
2. **每个操作自带说明**：操作 ID、权限级别、说明文字、在哪类实例提供。MCP 工具和以后的接入方式直接从注册表生成。
3. **HTTP 路由单独列表**，把方法和路径对应到操作 ID，不从操作 ID 推导。
4. **操作类不访问 ViewModel，不弹窗，不发 Toast。** 缺少参数或需要确认时返回错误码，由调用方询问用户。
5. **不直接返回内部模型。** 计划、运行记录等都转换成对外 DTO，内部字段可以继续改。

```csharp
/// <summary>任务计划运行的对外操作。</summary>
public sealed class RunOperations(IPuloniaTaskService tasks)
{
    /// <summary>运行一个已保存的任务计划。</summary>
    [ExternalOperation("runs.start", ExternalAccessLevel.Control, "运行一个已保存的任务计划")]
    public Task<RunDto> StartAsync(StartRunRequest request, CancellationToken ct);
}
```

以后新增接入方式时，只需要做三件事：验证调用方身份、把消息转换成“操作 ID + JSON 参数”并交给注册表、转发事件中心的事件。

现有的 `IBgiExternalCapabilityService` 由操作类取代。

## 3. 通用约定

### 3.1 地址

- 只监听本机回环地址。
- **主实例**使用设置中的端口，默认 `30648`，地址固定为 `http://127.0.0.1:30648/api/v1`。它是调用方唯一需要配置的地址。
- **子实例**的端口自动分配：从“主实例端口 + 1”开始，使用第一个可用端口，最多尝试 20 个。
- 子实例的地址带有自己的实例 ID：`http://127.0.0.1:<端口>/i/<实例 ID>/api/v1`。端口会被不同实例先后使用，路径中的 ID 与当前实例不符时返回 `instance_mismatch`，避免拿着旧地址操作了另一个实例。
- 调用方应把发现结果中的 `baseUrl` 当作整体使用，不要自己拼端口。

实例 ID 只含 ASCII 字符，同一个实例重启后不变：主实例 `primary`，桌面分身 `child_session`，云原神实例 `webview-<实例名小写后的哈希前 8 位>`。

### 3.2 实例发现

调用方只问主实例：`GET /instances` 列出**全部已知实例，包括没有启动的**。

```json
[
  { "id": "primary", "key": "primary", "name": "主实例", "type": "primary",
    "state": "ready", "baseUrl": "http://127.0.0.1:30648/api/v1", "message": null },
  { "id": "webview-7f3a9c21", "key": "webview:小号", "name": "小号", "type": "webView",
    "state": "stopped", "baseUrl": null, "message": null }
]
```

列表来源：主实例自身；桌面分身固定一项；云原神实例取自 `WebViewInstanceStore.List()`。

| `state` | 含义 | 调用方该做什么 |
| --- | --- | --- |
| `stopped` | 没有运行 | 需要时调用主实例的 `start` |
| `starting` | 已启动，接口还没就绪 | 等待 |
| `ready` | 接口可用，只有此时 `baseUrl` 有值 | 直接调用 `baseUrl` |
| `unavailable` | 在运行，但没有可用接口，`message` 说明原因 | 提示用户，或调用主实例的 `stop` 清理 |

```mermaid
stateDiagram-v2
    [*] --> stopped
    stopped --> starting: 接口或界面启动
    starting --> ready: 子实例上报地址
    starting --> unavailable: 上报失败原因，或超过 120 秒
    starting --> stopped: 进程退出
    ready --> stopped: 实例退出
    ready --> unavailable: 与主实例断开，但进程仍在
    unavailable --> ready: 重新连接并上报地址
    unavailable --> stopped: 实例退出或被清理
```

状态如何得到：

1. **子实例主动上报。** 子实例开始监听之后，才经 IPC 向主实例发送 `externalAccess.changed`，内容是端口，或监听失败的原因。因此 `ready` 表示接口已经能调用，而不只是进程已启动。
2. **与怎么启动无关。** 从软件界面启动的子实例同样会上报，也能被发现。
3. **断线即失效。** 与子实例的 IPC 连接断开时，主实例立即清除它的地址；子实例重新连上后再报一次。
4. **主实例重启后自动恢复。** 子实例现在就会每秒尝试重连主实例，重连后列表重新建立，不需要把地址保存到文件。
5. 主实例没有运行时无法发现；已经拿到的 `baseUrl` 仍然可用。

得知变化有两种方式：订阅主实例 `/events` 的 `instance.changed`，或每 1～2 秒查询一次 `GET /instances/{id}`。

调用子实例时如果连接失败，或返回 `instance_mismatch`，就回到主实例重新查询。

`externalAccess.changed` 只是登记信息，方向为子实例 → 主实例，不带控制权，符合现有的 IPC 方向规则。

### 3.3 开关和令牌

- 各实例共用同一组开关和同一个令牌。WebSocket 日志开关只对主实例有效。
- 开关和端口修改后立即启动、停止或重新监听，不需要重启；其他正在运行的实例仍在重启后生效。
- 所有接口都要求 `Authorization: Bearer <令牌>`。
- 日志 WebSocket 也需要令牌，这是对现状的改变。浏览器的 WebSocket 不能设置请求头，因此它还接受 `?access_token=<令牌>`；其他接口不接受这种写法，日志中不得记录该参数。
- **令牌从 `config.json` 移到单独的文件** `User/ExternalAccess/token.json`，各实例按文件修改时间重新读取。原因：各实例只在启动时读取 `config.json`，在主实例重新生成令牌后，子实例仍会接受旧令牌。旧字段直接删除，升级后需要重新复制一次令牌。

### 3.4 权限级别

| 级别 | 含义 | 例子 |
| --- | --- | --- |
| `read` | 只读 | 状态、列表、截图 |
| `control` | 启动、停止、开关 | 运行计划、停止任务 |
| `manage` | 修改或删除保存的数据 | 编辑计划、修改设置 |

第一版只有一个令牌，拥有全部权限；级别先用于 MCP 的只读和破坏性标记。以后需要给机器人发“只能控制、不能修改”的令牌时，不用再改操作。

### 3.5 数据格式

- JSON 使用 camelCase，枚举为 camelCase 字符串，时间为带时区的 ISO 8601。
- 独立任务和计划节点的 `parameters` 保持任务自身的字段名（snake_case）。
- 成功时直接返回数据，不加 `code/data` 外壳。截图返回图片本身。
- 列表用 `limit` 和 `before` 分页。

### 3.6 耗时操作

启动实例、启动任务、启动游戏、同步仓库都立即返回 `202`，不等待完成。之后通过事件或查询接口得到结果。断开 HTTP 连接不会取消任务。

### 3.7 错误

```json
{ "code": "busy", "message": "当前实例正在运行“自动秘境”", "details": { "taskId": "auto_domain" } }
```

| `code` | HTTP | 含义 |
| --- | --- | --- |
| `invalid_argument` | 400 | 参数不正确 |
| `unauthorized` | 401 | 令牌缺失或错误 |
| `forbidden` | 403 | 操作被禁止，例如通过接口新增 Shell 节点 |
| `not_found` | 404 | 计划、运行等不存在 |
| `not_available` | 404 | 当前实例不提供该操作，例如在子实例上查询日志 |
| `instance_mismatch` | 404 | 地址中的实例 ID 与当前实例不符，需要重新发现 |
| `instance_running` | 409 | 实例正在运行；接口就绪时 `details.baseUrl` 给出它的地址 |
| `busy` | 409 | 已有任务在运行，或同一计划还没跑完 |
| `runtime_not_running` | 409 | 截图器没有启动 |
| `needs_input` | 409 | 还缺用户的选择，例如没有选队伍；`details` 说明缺什么 |
| `needs_confirm` | 409 | 需要确认，例如材料还没刷新、删除实例；带 `confirmed: true` 重试 |
| `revision_conflict` | 409 | 数据已被别处修改，需要重新读取 |
| `operation_failed` | 409 | 当前状态下不能完成，`message` 是原因 |
| `internal_error` | 500 | 未预期的错误，详情只写日志 |

`message` 是可以直接展示给用户的中文；程序判断只用 `code`。

## 4. 第一批：能用起来

覆盖“看状态、启动、停止、看结果”，做完即可对接网页和 QQ 机器人。

### 4.1 只有主实例提供

| 操作 ID | HTTP | 级别 | 说明 |
| --- | --- | --- | --- |
| `instances.list` | `GET /instances` | read | 全部实例，见 3.2 节 |
| `instances.get` | `GET /instances/{id}` | read | 单个实例，用于等待就绪 |
| `instances.create` | `POST /instances` | manage | 新建云原神实例，`{ "name": "小号" }`；不会自动启动 |
| `instances.start` | `POST /instances/{id}/start` | control | 启动云原神实例或桌面分身，立即返回 `starting` |
| `instances.stop` | `POST /instances/{id}/stop` | control | **只用于没有就绪接口的实例**，清理启动失败或失去联系的实例 |
| `instances.delete` | `DELETE /instances/{id}` | manage | 删除云原神实例 |
| `logs.list` | `GET /logs?minimumLevel=&limit=&instanceId=` | read | 主实例和正在运行的子实例最近的日志，每个实例最多保留 200 条 |
| （已有） | `WS /ws/v1/logs` | read | 实时日志，改为需要令牌 |

两类子实例的对应关系：

| 动作 | 云原神实例 | 桌面分身 |
| --- | --- | --- |
| 新建 | `create`，建立实例目录 | 不需要，启动时自动建立会话 |
| 启动 | `start`，使用 `WebViewInstanceLauncher` | `start`，使用 `ChildSessionService.StartAsync`，登录后自动启动其中的 BetterGI |
| 就绪后关闭 | 调用它自己的 `POST /system/shutdown` | 同左，会一并注销分身会话 |
| 没有就绪接口时清理 | `stop` | `stop`，注销分身会话 |
| 删除 | `delete`，同时删除登录状态，不能恢复 | 没有单独的删除，关闭时会话即被注销 |

规则：

- **`start` 可以重复调用。** 已就绪时直接返回当前信息和 `baseUrl`；正在启动时返回 `starting`，不会启动第二个。
- **`stop` 对 `ready` 的实例返回 `instance_running`** 和它的 `baseUrl`，要求直接调用该实例。
- **`delete` 只能删除 `stopped` 的云原神实例**，并且必须带 `?confirmed=true`，否则返回 `needs_confirm`。
- 桌面分身会话还在、但其中的 BetterGI 已退出时，状态为 `unavailable`。此时 `start` 只在会话中重新启动 BetterGI。
- 主实例不提供唤起子实例窗口、向子实例下发或停止任务的接口。

需要人工处理的情况，接口只能报告，不能代替：

- 新建的云原神实例第一次启动后，用户要在窗口里登录。这时实例已经是 `ready`，它的 `/status` 中 `runtime.state` 为 `starting`。
- 部分电脑（例如使用 PIN 登录）启动桌面分身时要求输入 Windows 密码。没有事先在软件里保存密码时，60 秒后启动失败，状态为 `unavailable`，`message` 给出原因。
- 没有安装 WebView2 运行时，`start` 直接返回 `needs_input`，不弹窗。
- 云原神实例与主实例的 IPC 也断开时，`stop` 无法通知它退出，返回错误，由用户手动关闭；接口不强制结束进程。

### 4.2 状态与运行环境

| 操作 ID | HTTP | 级别 | 对应现有入口 |
| --- | --- | --- | --- |
| `system.health` | `GET /health` | read | 已有 |
| `system.version` | `GET /version` | read | 已有 |
| `system.status` | `GET /status` | read | 汇总，见下方示例 |
| `system.shutdown` | `POST /system/shutdown` | control | 退出本实例；主实例在有子实例运行时拒绝退出。桌面分身使用现有的 `childSession.close`，由主实例注销会话 |
| `runtime.start` | `POST /runtime/start` | control | `GameRuntimeService.StartAsync`，按设置决定是否同时启动游戏 |
| `runtime.stop` | `POST /runtime/stop` | control | `GameRuntimeService.StopAsync`，不关闭游戏 |
| `runtime.closeGame` | `POST /runtime/close-game` | control | `GameRuntimeService.CloseGame` |
| `runtime.screenshot` | `GET /runtime/screenshot?maxWidth=` | read | 当前画面，JPEG；始终遮住 UID，避免发到群里泄露 |
| `activity.stop` | `POST /activity/stop` | control | `TaskStopService.StopAll`，与停止热键相同 |
| `activity.pause` | `POST /activity/pause` | control | `RunnerContext.IsSuspend`，与暂停热键相同 |
| `activity.resume` | `POST /activity/resume` | control | 同上 |

`GET /status` 示例：

```json
{
  "instance": { "id": "webview-7f3a9c21", "key": "webview:小号", "name": "小号", "type": "webView" },
  "runtime": { "state": "running", "lastError": null },
  "activity": { "kind": "run", "id": "run_20261226-203000-ab12", "name": "每日采集", "paused": false },
  "queuedRuns": 1
}
```

`runtime.state` 为 `stopped`、`starting` 或 `running`；`starting` 包括启动游戏、等待登录和排队。启动失败时回到 `stopped`，原因写在 `runtime.lastError` 中，直到下次启动。

`activity.kind` 为 `run`、`soloRun` 或 `other`；`other` 表示从界面启动、没有运行 ID 的任务，例如旧调度器。空闲时 `activity` 为 `null`。

### 4.3 实时触发

| 操作 ID | HTTP | 级别 | 说明 |
| --- | --- | --- | --- |
| `triggers.list` | `GET /triggers` | read | 名称、是否开启 |
| `triggers.update` | `PATCH /triggers/{id}` | control | `{ "enabled": true }` |

`id` 为 `auto_pick`、`auto_skip`、`quick_teleport`、`auto_fishing`、`auto_eat`、`map_mask`、`skill_cd`。

开关保存在共享的 `config.json` 中：对其他正在运行的实例不会立即生效，多个实例同时修改时后写入的生效。这是现有规则，接口不另做同步。

### 4.4 快速运行

最适合机器人：用户说材料、角色或脚本名就能运行，不需要先建计划。

| 操作 ID | HTTP | 级别 | 对应现有入口 |
| --- | --- | --- | --- |
| `quickRun.search` | `GET /quick-run/items?q=` | read | `QuickRunIndex.Search`；每项带 `key`、名称、来源、能否运行 |
| `quickRun.start` | `POST /quick-run/runs` | control | `QuickRunService.PrepareAsync` + `StartAsync` |

```json
{ "key": "...", "ignoresCooldown": false, "skipsCharacterRoutes": false, "confirmed": false }
```

返回 `runId`，之后与计划运行一样用 `/runs/{runId}` 查询和取消。没有选过队伍时返回 `needs_input`，第一版需要用户到软件里选一次队伍。

### 4.5 任务计划与运行

一条龙配置也是任务计划，用 `purpose` 区分。

| 操作 ID | HTTP | 级别 | 对应现有入口 |
| --- | --- | --- | --- |
| `plans.list` | `GET /plans` | read | `PuloniaTaskStore.ListPlansWithFailuresAsync` |
| `plans.get` | `GET /plans/{planId}` | read | 含任务树和触发器 |
| `plans.listTriggers` | `GET /plan-triggers` | read | 全部触发器、下次时间和最近一次的结果 |
| `runs.start` | `POST /runs` | control | `IPuloniaTaskService.EnqueueAsync` |
| `runs.list` | `GET /runs?active=&limit=&before=` | read | `ListRunsAsync`，只含本实例的运行 |
| `runs.get` | `GET /runs/{runId}` | read | 状态、进度、账户、各节点结果（含获得物和关键结果） |
| `runs.cancel` | `POST /runs/{runId}/cancel` | control | `RequestCancelAsync`，不等待退出 |

```json
{ "planId": "...", "targetTaskId": null, "startTaskAddress": null, "allowDuplicate": false }
```

- 同一实例的运行依次排队，所以 `runs.start` 成功只表示已排队。
- 同一计划还没跑完时默认返回 `busy`，避免机器人重复发送消息造成重复运行；`allowDuplicate: true` 时继续排队。现有的忙碌策略（`BusyPolicy`）只对触发器生效，这项检查由操作层完成。
- 请求来源固定记为 `external`，在执行记录中可以区分。

### 4.6 独立任务

| 操作 ID | HTTP | 级别 | 对应现有入口 |
| --- | --- | --- | --- |
| `soloTasks.list` | `GET /solo-tasks` | read | `SoloTaskRegistry.GetByScope(Standalone)` |
| `soloTasks.get` | `GET /solo-tasks/{taskId}` | read | 参数的 JSON Schema 和当前设置下的参数 |
| `soloRuns.start` | `POST /solo-runs` | control | `SoloTaskExecutionService.StartAsync` |
| `soloRuns.list` | `GET /solo-runs` | read | 最近 20 次，包括从界面和主实例启动的 |
| `soloRuns.get` | `GET /solo-runs/{runId}` | read | 状态、起止时间和结果 |
| `soloRuns.stop` | `POST /solo-runs/{runId}/stop` | control | `SoloTaskExecutionService.StopAsync` |

```json
{ "taskId": "redeem_code", "parameters": { "codes": ["ABC123"] }, "runId": null }
```

- **没有写的参数使用软件中的当前设置**，写了的覆盖。例如 `auto_domain` 不带参数时，与在页面上点“启动”一致。
- 独立任务不排队，已有任务时返回 `busy`。
- 调用方可以自己生成 `runId`（GUID），任务运行期间重复提交不会重复启动。
- 本实例在内存中保留最近 20 次结果，重启后清空。

### 4.7 事件

`GET /events` 使用 SSE（Server-Sent Events），每个实例只推送自己的事件，主实例另外推送实例状态变化。选择 SSE 而不是 WebSocket，是因为只需要单向推送，而且浏览器用 `fetch` 读取时可以带 `Authorization` 头。

| 事件 | 时机 |
| --- | --- |
| `instance.changed` | 只在主实例：实例新建，或 `state`、`baseUrl` 变化 |
| `instance.deleted` | 只在主实例：实例被删除 |
| `runtime.changed` | 截图器启动、停止或启动失败 |
| `activity.changed` | 开始、结束、暂停、继续 |
| `run.changed` | 计划运行的状态或当前节点变化 |
| `soloRun.changed` | 独立任务状态变化，结束时带结果 |
| `data.changed` | 计划、设置、仓库、下载、插件或演奏有变化；只说明哪一类，由调用方重新读取 |

```json
{ "type": "run.changed", "time": "2026-12-26T20:31:00+08:00", "instance": "webview-7f3a9c21",
  "data": { "runId": "run_20261226-203000-ab12", "status": "succeeded", "message": "..." } }
```

第一版不补发断线期间的事件。重新连接后，调用方先查询 `/status` 和 `/runs/{runId}`；主实例的调用方再查询 `/instances`。

## 5. 第二、三批

下表是范围，操作 ID、参数和返回内容见[外部接口文档](../api/external-api.md)。

### 5.1 第二批：常用数据和脚本

| 能力 | HTTP | 级别 |
| --- | --- | --- |
| 预测一次计划运行 | `GET /plans/{planId}/preview` | read |
| 开关计划的触发器 | `PATCH /plans/{planId}/triggers/{triggerId}` | control |
| 账户列表（不含登录资料） | `GET /accounts` | read |
| 账户的路线完成记录 | `GET /accounts/{accountId}/route-completions` | read |
| 账户库存 | `GET /accounts/{accountId}/inventory` | read |
| 脚本仓库列表、同步 | `GET /repositories`、`POST /repositories/{id}/sync` | read / control |
| 浏览 JS、路线、键鼠脚本 | `GET /scripts?type=&path=` | read |
| 直接运行一个脚本 | `POST /script-runs`，返回 `runId` | control |
| 旧调度器配置组列表、运行 | `GET /script-groups`、`POST /script-groups/{name}/run` | read / control |

### 5.2 第三批：编辑和其他功能

| 能力 | HTTP | 级别 |
| --- | --- | --- |
| 新建、修改、删除计划 | `POST /plans`、`PUT` / `DELETE /plans/{planId}`，修改和删除须带修订号 | manage |
| 清除路线完成记录 | `DELETE /accounts/{accountId}/route-completions` | manage |
| 读取、修改设置 | `GET` / `PATCH /settings/{section}`，只开放登记过的分类 | manage |
| 战斗队伍、设置方案 | `/combat-teams`、`/profiles` | manage |
| 按键宏 | `/key-macros`，列表、运行一次、编辑 | control / manage |
| 自动演奏 | `/music`，曲库、播放、暂停、切歌 | control |
| 插件 | `/plugins`，列表、启用、停用 | manage |
| 通知 | `/notifications`，渠道列表、发送测试 | control |
| 下载、存储空间 | `/downloads`、`/storage` | read / manage |
| 检查更新（只查询） | `GET /system/update` | read |
| 退出主实例 | `POST /system/shutdown`，仍受退出保护限制：有子实例在运行时拒绝 | control |

## 6. 不对外

| 内容 | 原因 |
| --- | --- |
| 通过主实例操作接口已就绪的子实例（关闭、下发任务、远程停止、唤起窗口） | 需求决定。调用方直接调用子实例自己的接口 |
| 账户登录密码、各通知渠道的令牌和密钥 | 不能读取，也不能写入；设置接口只返回“是否已填写” |
| 访问令牌、端口和外部访问开关 | 避免调用方把自己锁在外面，或自行扩大权限 |
| 新增或修改 Shell 节点 | 等于允许在电脑上执行任意命令。已有计划中的 Shell 节点可以照常运行 |
| 安装、卸载插件，执行更新 | 会加载或替换程序代码，只在界面操作 |
| 对游戏以外的窗口输入、任意文件读写 | 不是 BetterGI 的业务能力。对游戏的键鼠输入从第 5 版起开放，见第 13 节 |
| 键鼠录制、攻略小窗 | 需求决定，不纳入范围。已录制的键鼠脚本仍可在第二批中浏览和运行 |
| 只有界面意义的操作（切换页面、主题、窗口位置） | 远程调用没有意义 |

## 7. MCP

- 每个实例都有自己的 MCP 端点，工具只操作该实例；实例管理和日志工具只在主实例出现。主实例为 `/mcp`，子实例为 `/i/<实例 ID>/mcp`。
- 限制：多数 MCP 客户端使用预先填写的固定地址，不会按发现结果自动连接子实例，而且子实例端口可能变化。第一版不处理；确有需要时，再考虑为子实例固定端口。
- 工具由操作注册表生成，名称为操作 ID 转成下划线形式，例如 `runs.start` → `runs_start`。现有的 `get_bgi_health`、`get_bgi_version` 改为 `system_health`、`system_version`。
- `read` 操作标记为只读，`manage` 操作标记为有破坏性。
- 截图以图片内容返回，后面附一句说明，写明图片位置怎样换算为坐标；事件流不提供工具，AI 用 `runs_get` 查询。

## 8. 对接方须知

- **QQ 机器人**：令牌等于这台电脑上 BetterGI 的控制权。机器人必须自己限制哪些 QQ 号、哪些群可以发指令，BetterGI 不认识 QQ 用户。
- **网页**：接口允许跨域。从公网网页访问本机地址时，浏览器可能要求用户授权访问本地网络。
- **新建和删除实例**：删除云原神实例会丢失登录状态。机器人应只允许管理员执行，并在发送 `confirmed=true` 之前再问一次。
- **手机等其他设备**：回环地址只能在本机访问。要远程操作，应由机器人转发，或以后增加“BetterGI 主动连接中转服务”的接入方式；不建议把端口直接映射到公网。

## 9. 实施

实施前处理的问题：

| 问题 | 处理 |
| --- | --- |
| 独立任务“按当前设置生成参数”写在 `TaskSettingsPageViewModel.CreateSoloTaskParam`，会弹窗和发 Toast；秘境次数、伐木次数等取自页面属性 | 移到服务层，页面与接口共用；缺少内容时返回原因，由页面弹窗 |
| 新建、启动、删除实例的流程写在 `CloudWebInstanceWindowViewModel`，带确认框和运行时安装提示 | 接口由 `ExternalInstanceManager` 处理启动、跟踪状态和清理；界面代码保持不变，两者共用 `WebViewInstanceStore` 和 `WebViewInstanceLauncher` |
| `WebViewInstanceLauncher.Launch` 不返回进程信息，无法得知启动后立即退出 | 返回进程 ID，由实例管理服务跟踪退出 |
| 退出流程可能弹出配音草稿、下载确认框 | 接口调用时不弹窗：有需要确认的内容时返回 `needs_confirm`，带 `confirmed: true` 重试 |
| 独立任务结束后没有保留结果 | 操作层订阅 `RunCompleted`，保留最近 20 次 |
| 旧调度器的运行入口在 `ScriptControlViewModel` | 提取为 `ScriptGroupRunner`，页面、命令行、一条龙和接口共用 |
| 按键宏只能由热键启动 | `KeyMacroHotkeyHost.RunOnce` 不经过快捷键执行一遍 |
| 修改设置会触发界面绑定，桌面分身必须在 UI 线程启动 | 设置、触发器开关和桌面分身操作统一切到 UI 线程 |

代码位置（`BetterGenshinImpact/Service/ExternalAccess/`）：

| 目录 | 内容 |
| --- | --- |
| `Core` | 操作声明、注册表、错误码、JSON 约定 |
| `Operations` | 各领域的操作类，新增接口时主要改这里 |
| `Http` | 路由表、请求检查、Web 服务的建立 |
| `Mcp` | 把操作公开为 MCP 工具 |
| `Events` | 事件中心和事件来源 |
| `Instances` | 实例身份、发现和管理 |
| `Logging` | 日志采集和回放 |

新增一个接口的步骤：

1. 在 `Operations` 中的类里写一个带 `[ExternalOperation]` 的方法；新建的类实现 `IExternalOperations` 即可，不需要注册。
2. 在 `ExternalHttpRoutes` 中加一条路由。MCP 工具自动生成。
3. 更新[外部接口文档](../api/external-api.md)。

单元测试位于 `Test/BetterGenshinImpact.UnitTest/ServiceTests/ExternalAccess/`，检查路由与操作一一对应、鉴权、错误码、实例地址和状态推导、端口被占用时换下一个、事件流、MCP、修订冲突，以及 Shell 任务的限制。

启动子实例、运行任务、截图等依赖真实游戏的接口还没有验收。

## 10. 与第 2 版的差异

| 内容 | 实际做法 | 原因 |
| --- | --- | --- |
| 错误码 | 增加 `operation_failed` | 现有服务的“当前不能执行”没有对应的错误码 |
| 事件 | 增加 `instance.deleted` | 已删除的实例没有状态可以推送 |
| 检查更新 | 只查询稳定版 | 查询其他渠道时会弹出提示 |
| 一条龙 | 作为任务计划运行；用独立任务接口启动时返回 `needs_input` | 独立任务的一条龙依赖页面上的配置 |
| 计划、战斗队伍、设置方案 | 直接使用文件格式（下划线字段、数字枚举） | 避免维护第二套模型，并保证修改时不丢内容 |

## 11. 确认记录

| 编号 | 问题 | 结论 |
| --- | --- | --- |
| Q1 | 日志 WebSocket 是否需要令牌？ | 需要，见 3.3 节 |
| Q2 | 子实例端口如何确定？ | 自动分配，通过主实例发现，见 3.1、3.2 节 |
| Q3 | 是否禁止通过接口编辑 Shell 节点、安装插件？ | 禁止，见第 6 节 |
| Q4 | 第一批的范围 | 按第 4 节；因新增启动实例，补充了实例管理和子实例的退出 |
| Q5 | 主实例能否操作子实例？ | 可以新建、启动、删除；子实例接口就绪后不能再经主实例操作 |

## 12. 为网页版补充的内容

| 内容 | 做法 |
| --- | --- |
| 接口描述 `GET /openapi.json` | 由操作注册表和路由表生成，新增接口时不需要维护。它描述接口本身，因此与事件流一样不是操作，也没有 MCP 工具 |
| 任务类型与建立任务 | `taskTypes.list`、`taskTypes.get`、`plans.createTask`。生成任务与界面添加任务使用同一个服务，只返回内容、不保存。参数的可选内容和说明从界面层移到 `PuloniaTaskParameterGuide`，两边共用 |
| 设置说明 `settings.describe` | 类型和默认值取自配置类；名称、说明和所在的卡片取自软件设置页的 XAML（与快速查找使用同一份读取代码），新增设置时不需要另外登记。只在界面代码中写明的可选内容移到 `SettingChoices` |
| 脚本详情 `scripts.get` | README 和 JS 脚本的设置项；网页形式的设置页只标明存在 |
| 运行进度 | 取自启动时固定的任务快照，编辑计划不影响正在进行的运行 |
| 启动失败原因 | 由各运行环境返回原因，而不是只弹窗。弹窗不再阻塞启动流程，接口调用后可以马上再次启动 |
| 子实例日志 | 子实例经实例通信分批转发到主实例，约 0.2 秒一批。日志属于哪个实例由连接决定，不采用消息中的内容。转发失败时不写日志，避免循环 |
| 变化事件 `data.changed` | 0.5 秒内的变化合并成一条。计划和仓库可能由其他实例修改，因此每秒检查文件时间；其余使用现有的变化通知 |

设置说明的已知限制：18 个分类共 290 项设置，178 项有中文名。其余的没有出现在设置页上，多数是识别区域、坐标等开发用的参数；树脂使用方式（`resinUsage`）在界面上是一个专用控件，因此其中的各项也没有名称，网页需要专门处理。

## 13. 底层操作能力

第 5 版起，外部程序除了运行现成的任务，还可以把 BetterGI 当作“眼睛和手”，自己看画面、自己操作。共新增 9 个操作，并让截图可以只截一块区域。设计见 [BetterGI 作为操作器](game-operator.md)，参数和示例见[外部接口文档](../api/external-api.md#看画面和操作键鼠)。
