# 外部接口（HTTP / MCP）对接范围

状态：第 10 版，已实现，编译和单元测试通过，未在真实环境验收。

对接时请看[外部接口文档](../api/external-api.md)，其中有全部接口的参数和示例 JSON；本文说明范围和设计原因。

版本记录：

- 第 1 版：对接范围、分层和三批划分。
- 第 2、3 版：每个实例各有一套接口，由主实例发现和启动其他实例。**第 6 版取消了这种做法。**
- 第 4 版：为网页版补充接口、接口描述、日志汇总和数据变化事件，见第 12 节。
- 第 5 版：开放看画面和操作键鼠的底层能力，见第 13 节。
- 第 6 版：只有一个地址，用 `account` 参数区分账号，见[多账号、多开与多配置](account-first.md#3-进程与通信)。与第 5 版不兼容，改动见第 10 节。
- 第 7 版：操作分为内部、自家程序、公开三档，MCP 只提供公开的；删除旧调度器的接口，见 3.8 节。
- 第 8 版：令牌分为完全访问和受限两种。
- 第 9 版：只读、控制、管理三级改为五项权限，受限令牌的权限由用户勾选。
- 第 10 版（本版）：权限改为按功能划分的 7 类；不再区分自家程序和公开，对外的操作都有 MCP 工具，见 3.4 和 3.8 节。

监听、令牌和日志协议见 [外部访问服务设计](external-access.md)。

## 1. 结论

- **目标**：网页、QQ 机器人等程序通过本地接口操作 BetterGI。
- **只有一个地址**，由主程序提供。账号在本机、桌面分身还是网页版云原神玩，由主程序处理，调用方不需要知道。
- **用 `account` 参数说明操作哪个账号**，可以填名称、UID 或 ID；省略时为账号列表中的第一个。
- **开始运行就够了**：游戏没有打开时自动打开，不需要先启动、再等待就绪。
- **其余能力全部纳入范围**，少数除外，见第 6 节。
- **接口与 HTTP 无关**：先定义“操作”，HTTP、MCP、AI 助手和以后的其他接入方式都只是操作的入口。
- **默认不对外**：新增的操作只在内部使用，写明权限后才有地址和工具。

典型流程（QQ 机器人让还没有打开游戏的“小号”去刷材料）：

```text
1. GET  /quick-run/items?q=绮良良         搜索能跑什么
2. POST /quick-run/runs                   带 "account": "小号"，得到 runId
3. GET  /events                           等待运行结束的事件；需要登录时 account.changed 会说明
4. GET  /runs/{runId}                     取结果；需要时再取一张截图
```

## 2. 分层

```text
HTTP 路由     MCP 工具     以后的接入方式（例如中转服务）
      \          |          /
             操作入口                 找到账号，决定在哪里执行；AI 助手也从这里进入
           /          \
      主程序         后台进程          桌面分身和网页版云原神，经实例通信转发
           \          /
       操作注册表 + 各领域的操作类     参数检查、DTO 转换、错误码
                 |
  AccountRunScheduler、GameRuntimeService、QuickRunService 等现有服务
```

规则：

1. **一个能力只实现一次。** 操作类接收一个请求 DTO，返回一个响应 DTO，不出现 `HttpContext`、状态码或 MCP 类型。
2. **每个操作自带说明**：操作 ID、影响、说明文字、需要的权限，以及是否在游戏所在的进程执行。MCP 工具和以后的接入方式直接从注册表生成。
3. **HTTP 路由单独列表**，把方法和路径对应到操作 ID，不从操作 ID 推导。
4. **操作类不访问 ViewModel，不弹窗，不发 Toast。** 缺少参数或需要确认时返回错误码，由调用方询问用户。
5. **操作类不关心账号怎么找。** 需要账号的方法声明一个 `ExternalAccount` 参数，由 `ExternalOperationDispatcher` 找到后传入；接口描述和 MCP 工具自动多出 `account` 参数。
6. **直接操作游戏的方法标明 `RunsInGame`。** 它们只处理“当前进程中的游戏”：账号在本机玩时在主程序中执行，否则把操作 ID 和参数原样转给后台进程，返回内容和错误也原样带回，不需要为每个功能写跨进程代码。
7. **不直接返回内部模型。** 计划、运行记录等都转换成对外 DTO，内部字段可以继续改。

```csharp
/// <summary>运行环境的对外操作。</summary>
public sealed class RuntimeOperations(...) : IExternalOperations
{
    /// <summary>打开账号的游戏。</summary>
    [ExternalOperation("runtime.start", ExternalEffect.Control, "打开账号的游戏……", Permission = ExternalPermission.Game, StartsBackgroundWork = true)]
    public Task StartAsync(ExternalAccount account, CancellationToken ct);

    /// <summary>截取当前画面。</summary>
    [ExternalOperation("runtime.screenshot", ExternalEffect.Read, "截取当前游戏画面……", Permission = ExternalPermission.Game, RunsInGame = true)]
    public ExternalImage Capture(ScreenshotRequest request);
}
```

以后新增接入方式时，只需要做三件事：验证调用方身份、把消息转换成“操作 ID + JSON 参数”并交给操作入口、转发事件中心的事件。

## 3. 通用约定

### 3.1 地址

只监听本机回环地址，使用设置中的端口，默认 `30648`，地址固定为 `http://127.0.0.1:30648/api/v1`。只由主程序提供，后台进程不监听端口。

### 3.2 选择账号

| 操作 | 有没有 `account` | 游戏没有打开时 |
| --- | --- | --- |
| 与账号无关：计划、仓库、插件、下载等 | 没有，传入时返回 `invalid_argument` | 照常 |
| 读写账号的数据：设置、战斗队伍、实时触发、库存、预览 | 有 | 照常 |
| 开始任务：`runs.start`、`quickRun.start`、`scripts.run`、`soloRuns.start` | 有；`runs.start` 还可以用 `accounts` 填写多个 | 自动打开 |
| 直接操作游戏：截图、识别、键鼠、停止和暂停、演奏、运行按键宏、查询独立任务 | 有 | 返回 `runtime_not_running`，不自动打开 |
| 查询运行和日志：`runs.list`、`logs.list` | 有，用作筛选 | 照常 |

- 省略时使用账号列表中的第一个，**不使用窗口当前选中的账号**，否则脚本的结果会随用户的点击改变。AI 助手是例外：它与用户在同一个窗口中，省略时使用当前账号。
- 有多个同名的账号时返回 `invalid_argument`，要求改用 UID 或 ID，不猜。
- 直接操作游戏的接口不自动打开游戏：打开可能要登录和排队，一个“截图”请求不应该等这么久，也不应该产生这么大的影响。
- 对外接口发起的运行不弹窗，需要登录、需要换账号等情况的处理见[多账号、多开与多配置第 5 节](account-first.md#5-运行与调度)。

### 3.3 开关和令牌

- 开关和端口修改后立即启动、停止或重新监听，不需要重启。
- 所有接口都要求 `Authorization: Bearer <令牌>`。
- 日志 WebSocket 也需要令牌。浏览器的 WebSocket 不能设置请求头，因此它还接受 `?access_token=<令牌>`；其他接口不接受这种写法，日志中不得记录该参数。
- 令牌保存在单独的文件 `User/ExternalAccess/token.json`，不在 `config.json` 中；重新生成后旧令牌立即失效。

### 3.4 权限和令牌

权限按功能划分，用户看名称就知道给了程序什么能力。每个操作用 `ExternalPermission` 标明属于哪一类，只属于一类：

| 权限 | 设置页名称 | 包括 | 受限令牌默认 |
| --- | --- | --- | --- |
| `basic` | （总是允许，不显示） | 软件和账号的状态、物品数量、运行记录和结果 | 允许 |
| `tasks` | 运行任务 | 快速运行、脚本、独立任务、运行计划、自动演奏、停止和暂停 | 允许 |
| `game` | 操作游戏 | 打开和关闭游戏、截图和识别画面、键鼠、按键宏 | 允许 |
| `plans` | 编辑计划 | 计划的内容、触发器、任务类型 | 允许 |
| `settings` | 修改账号设置 | 各项设置、在哪里玩、实时触发开关、战斗队伍、路线完成记录 | 允许 |
| `software` | 管理软件 | 日志、插件、脚本仓库、通知、下载、存储、检查更新 | 允许 |
| `shutdown` | 退出 BetterGI | `system.shutdown` | 不允许 |

划分的依据：

- **同一功能的查看和修改放在一起**，只勾选一类也能完成一件事。例如“运行任务”包括搜索和列表，运行时会自动打开游戏。
- **运行任务**是让 BetterGI 自动去做，**操作游戏**是调用方自己看画面、自己操作。按键宏属于后者：它可以执行任意键鼠动作，放在别处就能绕过“操作游戏”。
- **基本信息**只有对方必然需要的内容。日志含有文件路径和报错，属于“管理软件”；截图属于“操作游戏”。

只查看还是会修改，由 `ExternalEffect` 说明（`read`、`control`、`manage`），用于 MCP 的只读和破坏性标记、AI 助手的确认方式，与权限无关。

令牌有两种，各有一个，可以分别重新生成：**完全访问令牌**拥有全部权限，给网页版使用；**受限令牌**给 QQ 机器人等程序使用，权限由用户在设置页勾选，修改后立即生效。

- 默认只关掉“退出 BetterGI”：机器人应该能做软件的其他任何事，但退出后只能到电脑前重新打开。
- 令牌只在 `ExternalHttpPipeline` 中校验一次，得到它拥有的权限。HTTP 在执行操作前检查，没有权限时返回 `forbidden` 并说明缺少哪一项；MCP 不列出也不能调用没有权限的工具，外部 AI 不会去尝试用不了的工具；事件流不推送没有权限查看的事件。
- 外部访问的设置不对外开放，受限令牌不能给自己增加权限。
- AI 助手的确认方式按自己的分类判断，不受令牌权限影响。
- 暂不支持为每个程序单独发令牌：现在的用途只有这两类，需要单独停用某个程序时再做。

### 3.5 数据格式

- JSON 使用 camelCase，枚举为 camelCase 字符串，时间为带时区的 ISO 8601。
- 独立任务和计划节点的 `parameters` 保持任务自身的字段名（snake_case）。
- 成功时直接返回数据，不加 `code/data` 外壳。截图返回图片本身。
- 列表用 `limit` 和 `before` 分页。

### 3.6 耗时操作

开始任务、打开和关闭游戏、同步仓库都立即返回 `202`，不等待完成。之后通过事件或查询接口得到结果。断开 HTTP 连接不会取消任务。

`soloRuns.start` 是例外：独立任务不能排队，要等游戏打开后才知道能否开始，所以等到真正开始后才返回。

### 3.7 错误

```json
{ "code": "busy", "message": "计划“每日采集”还没有跑完。", "details": { "account": "acc_main", "runId": "run_20261227-203000-ab12", "status": "running" } }
```

| `code` | HTTP | 含义 |
| --- | --- | --- |
| `invalid_argument` | 400 | 参数不正确 |
| `unauthorized` | 401 | 令牌缺失或错误 |
| `forbidden` | 403 | 受限令牌没有这项权限，或操作被禁止，例如通过接口新增 Shell 节点 |
| `not_found` | 404 | 账号、计划、运行等不存在 |
| `busy` | 409 | 已有任务在运行、同一计划还没跑完，或打开游戏时有冲突；`details` 说明是什么占用着 |
| `runtime_not_running` | 409 | 账号的游戏没有打开，或还不能截图和操作 |
| `needs_input` | 409 | 还缺用户的选择，例如没有选队伍；`details` 说明缺什么 |
| `needs_confirm` | 409 | 需要确认，例如材料还没刷新、退出时还有任务在运行；带 `confirmed: true` 重试 |
| `revision_conflict` | 409 | 数据已被别处修改，需要重新读取 |
| `operation_failed` | 409 | 当前状态下不能完成，`message` 是原因 |
| `internal_error` | 500 | 未预期的错误，详情只写日志 |

`message` 是可以直接展示给用户的中文；程序判断只用 `code`。

### 3.8 哪些操作对外

写明 `Permission` 的操作对外提供，同时有 HTTP 地址和 MCP 工具；没有写的只在软件内部使用，例如 AI 助手自己的源码和日志工具。现有 83 个对外操作。

- 第 7 版曾把对外的操作分为“自家程序”和“公开”，后者才有 MCP 工具。它与权限是两套划分，会出现令牌有权限、AI 却没有工具的情况，所以取消。
- 工具说明会占用外部 AI 的上下文，需要减少工具时，用受限令牌只勾选需要的权限。
- 计划、设置和战斗队伍直接使用软件保存的格式，可能随版本变化，在接口文档中说明。

各接入方式的定位：

- **HTTP 与 MCP** 是仅有的正式接口，提供同样的操作；能不能调用由令牌决定，见 3.4 节。
- **命令行和 `bettergi://`** 只用来启动任务，供计划任务和快捷方式使用。链接任何网页都能触发，不支持带参数。
- **命名管道** 只用于主程序与后台进程通信，不对外。

旧调度器会下线，它的 `scriptGroups.list`、`scriptGroups.run` 已删除，外部程序请使用任务计划。命令行 `--startGroups` 已经发布，保留到旧调度器下线。

## 4. 第一批：能用起来

覆盖“看状态、启动、停止、看结果”，做完即可对接网页和 QQ 机器人。

### 4.1 账号和游戏

| 操作 ID | HTTP | 权限 | 说明 |
| --- | --- | --- | --- |
| `accounts.list` | `GET /accounts` | 基本信息 | 每个账号在哪里玩、游戏的状态、正在做什么、排队数量 |
| `runtime.start` | `POST /runtime/start` | 操作游戏 | 打开账号的游戏，需要时启动桌面分身或网页版云原神 |
| `runtime.stop` | `POST /runtime/stop` | 操作游戏 | 停止操作在本机玩的账号，不关闭游戏 |
| `runtime.closeGame` | `POST /runtime/close-game` | 操作游戏 | 关闭账号的游戏，或取消正在打开 |
| `runtime.activateWindow` | `POST /runtime/activate-window` | 操作游戏 | 显示账号的游戏画面，例如让用户登录 |
| `runtime.screenshot` | `GET /runtime/screenshot` | 操作游戏 | 当前画面，JPEG；始终遮住 UID，避免发到群里泄露 |
| `activity.stop` | `POST /activity/stop` | 运行任务 | 停止账号正在运行的任务，与停止快捷键相同 |
| `activity.pause`、`activity.resume` | `POST /activity/pause`、`/resume` | 运行任务 | 与暂停快捷键相同 |

`GET /accounts` 是查看状态的唯一入口：

```json
[
  {
    "id": "acc_main", "name": "大号", "uid": "100000001", "serverTimeZone": "utcPlus8",
    "place": "local", "state": "busy",
    "activity": { "kind": "run", "id": "run_20261227-203000-ab12", "name": "每日采集", "paused": false,
                  "startedAt": "2026-12-27T20:30:01+08:00", "taskName": "自动伐木", "index": 1, "total": 12, "loginRequest": null },
    "queuedRuns": 1, "error": null, "reconnecting": false
  }
]
```

`state` 就是界面上的六种状态：`closed`、`opening`、`needsLogin`、`ready`、`busy`、`lost`。打开失败时回到 `closed`，原因写在 `error` 中，直到下次打开。

`activity.kind` 为 `run`、`soloRun` 或 `other`；`other` 表示从界面启动、没有运行 ID 的任务，例如旧调度器。

接口只能报告、不能代替用户的情况：登录网页版云原神，以及打开桌面分身时输入 Windows 密码。这时 `state` 为 `needsLogin`，调用 `runtime.activateWindow` 可以在电脑上显示登录画面。

### 4.2 软件

| 操作 ID | HTTP | 权限 | 说明 |
| --- | --- | --- | --- |
| `system.health` | `GET /health` | 基本信息 | 检查软件是否正常运行 |
| `system.version` | `GET /version` | 基本信息 | 版本 |
| `system.shutdown` | `POST /system/shutdown` | 退出 BetterGI | 退出软件，全部账号的游戏一起停止；还有任务在运行时返回 `needs_confirm` |
| `logs.list` | `GET /logs` | 管理软件 | 主程序和后台进程最近的日志，每个进程最多保留 1000 条 |
| 不是操作 | `WS /ws/v1/logs` | 管理软件 | 实时日志 |

### 4.3 实时触发

| 操作 ID | HTTP | 权限 | 说明 |
| --- | --- | --- | --- |
| `triggers.list` | `GET /triggers` | 修改账号设置 | 名称、是否开启 |
| `triggers.update` | `PATCH /triggers/{id}` | 修改账号设置 | `{ "enabled": true }` |

`id` 为 `auto_pick`、`auto_skip`、`quick_teleport`、`auto_fishing`、`auto_eat`、`map_mask`、`skill_cd`。

开关属于账号，修改后立即生效，不影响其他账号。

### 4.4 快速运行

最适合机器人：用户说材料、角色或脚本名就能运行，不需要先建计划。

| 操作 ID | HTTP | 权限 | 对应现有入口 |
| --- | --- | --- | --- |
| `quickRun.search` | `GET /quick-run/items?q=` | 运行任务 | `QuickRunIndex.Search`；每项带 `key`、名称、来源、能否运行 |
| `quickRun.start` | `POST /quick-run/runs` | 运行任务 | `QuickRunService.PrepareAsync` + `StartAsync` |

```json
{ "key": "...", "ignoresCooldown": false, "skipsCharacterRoutes": false, "confirmed": false }
```

返回 `runId`，之后与计划运行一样用 `/runs/{runId}` 查询和取消。没有选过队伍时返回 `needs_input`，第一版需要用户到软件里选一次队伍。

### 4.5 任务计划与运行

一条龙配置也是任务计划，用 `purpose` 区分。

| 操作 ID | HTTP | 权限 | 对应现有入口 |
| --- | --- | --- | --- |
| `plans.list` | `GET /plans` | 运行任务 | `PuloniaTaskStore.ListPlansWithFailuresAsync` |
| `plans.get` | `GET /plans/{planId}` | 编辑计划 | 含任务树和触发器 |
| `plans.listTriggers` | `GET /plan-triggers` | 编辑计划 | 全部触发器、下次时间和最近一次的结果 |
| `runs.start` | `POST /runs` | 运行任务 | `AccountRunScheduler`；可以一次为多个账号运行 |
| `runs.list` | `GET /runs?active=&limit=&before=` | 基本信息 | 全部账号的运行，可以用 `account` 筛选 |
| `runs.get` | `GET /runs/{runId}` | 基本信息 | 状态、进度、账户、各节点结果（含获得物和关键结果） |
| `runs.cancel` | `POST /runs/{runId}/cancel` | 运行任务 | `RequestCancelAsync`，不等待退出 |

```json
{ "planId": "...", "accounts": ["大号", "小号"], "mode": "parallel", "allowDuplicate": false }
```

- 返回每个账号的运行 ID：`{ "runs": [{ "accountId": "...", "runId": "..." }] }`，只为一个账号运行时也是同样的格式。
- 只有它可以一次指定多个账号，其他操作一次只针对一个账号。
- 同一个地方的运行依次排队，所以成功只表示已排队。
- 同一计划还没跑完时默认返回 `busy`，避免机器人重复发送消息造成重复运行；`allowDuplicate: true` 时继续排队。检查由运行调度在加入队列时完成，同时到达的重复请求也只会接受一个。
- 请求来源固定记为 `external`，在执行记录中可以区分。

### 4.6 独立任务

| 操作 ID | HTTP | 权限 | 对应现有入口 |
| --- | --- | --- | --- |
| `soloTasks.list` | `GET /solo-tasks` | 运行任务 | `SoloTaskRegistry.GetByScope(Standalone)` |
| `soloTasks.get` | `GET /solo-tasks/{taskId}` | 运行任务 | 参数的 JSON Schema 和当前设置下的参数 |
| `soloRuns.start` | `POST /solo-runs` | 运行任务 | `SoloTaskExecutionService.StartAsync` |
| `soloRuns.list` | `GET /solo-runs` | 基本信息 | 最近 20 次，包括从界面启动的 |
| `soloRuns.get` | `GET /solo-runs/{runId}` | 基本信息 | 状态、起止时间和结果 |
| `soloRuns.stop` | `POST /solo-runs/{runId}/stop` | 运行任务 | `SoloTaskExecutionService.StopAsync` |

```json
{ "taskId": "redeem_code", "parameters": { "codes": ["ABC123"] }, "runId": null }
```

- **没有写的参数使用账号的当前设置**，写了的覆盖。例如 `auto_domain` 不带参数时，与在页面上点“启动”一致。
- 独立任务不排队，已有任务时返回 `busy`。
- 调用方可以自己生成 `runId`（GUID），任务运行期间重复提交不会重复启动。
- 结果保留在操作这个游戏的进程的内存中，最近 20 次；关闭桌面分身、网页版云原神或重启软件后清空。

### 4.7 事件

`GET /events` 使用 SSE（Server-Sent Events），一条连接推送全部账号的事件。选择 SSE 而不是 WebSocket，是因为只需要单向推送，而且浏览器用 `fetch` 读取时可以带 `Authorization` 头。

| 事件 | 时机 |
| --- | --- |
| `account.changed` | 账号的游戏状态、正在做的任务或排队数量变化，内容与 `GET /accounts` 中的一项相同 |
| `run.changed` | 计划运行的状态或当前任务变化 |
| `soloRun.changed` | 独立任务状态变化，结束时带结果 |
| `data.changed` | 计划、账号、设置、仓库、下载、插件或演奏有变化；只说明哪一类，由调用方重新读取 |

```json
{ "type": "run.changed", "time": "2026-12-26T20:31:00+08:00", "account": "acc_sub",
  "data": { "runId": "run_20261226-203000-ab12", "status": "succeeded", "message": "..." } }
```

不补发断线期间的事件。重新连接后，调用方先查询 `/accounts` 和正在等待的 `/runs/{runId}`。

## 5. 第二、三批

下表是范围，操作 ID、参数和返回内容见[外部接口文档](../api/external-api.md)。

### 5.1 第二批：常用数据和脚本

| 能力 | HTTP | 权限 |
| --- | --- | --- |
| 预测一次计划运行 | `GET /plans/{planId}/preview` | 编辑计划 |
| 开关计划的触发器 | `PATCH /plans/{planId}/triggers/{triggerId}` | 编辑计划 |
| 账号的路线完成记录 | `GET /accounts/{account}/route-completions` | 修改账号设置 |
| 账号库存 | `GET /accounts/{account}/inventory` | 基本信息 |
| 脚本仓库列表、同步 | `GET /repositories`、`POST /repositories/{id}/sync` | 管理软件 |
| 浏览 JS、路线、键鼠脚本 | `GET /scripts?type=&path=` | 运行任务 |
| 直接运行一个脚本 | `POST /script-runs`，返回 `runId` | 运行任务 |

### 5.2 第三批：编辑和其他功能

| 能力 | HTTP | 权限 |
| --- | --- | --- |
| 新建、修改、删除计划 | `POST /plans`、`PUT` / `DELETE /plans/{planId}`，修改和删除须带修订号 | 编辑计划 |
| 清除路线完成记录 | `DELETE /accounts/{account}/route-completions` | 修改账号设置 |
| 改变账号在哪里玩 | `PUT /accounts/{account}/place`，下次打开游戏时生效 | 修改账号设置 |
| 读取、修改设置 | `GET` / `PATCH /settings/{section}`，只开放登记过的分类 | 修改账号设置 |
| 战斗队伍 | `/combat-teams` | 修改账号设置 |
| 按键宏 | `/key-macros`，列表、运行一次、编辑 | 操作游戏 |
| 自动演奏 | `/music`，曲库、播放、暂停、切歌 | 运行任务 |
| 插件 | `/plugins`，列表、启用、停用 | 管理软件 |
| 通知 | `/notifications`，渠道列表、发送测试 | 管理软件 |
| 下载、存储空间 | `/downloads`、`/storage` | 管理软件 |
| 检查更新（只查询） | `GET /system/update` | 管理软件 |

## 6. 不对外

| 内容 | 原因 |
| --- | --- |
| 新建、改名、删除账号 | 删除会丢失登录状态和进度，只在“管理账号”窗口操作 |
| 账号登录密码、各通知渠道的令牌和密钥 | 不能读取，也不能写入；设置接口只返回“是否已填写” |
| 访问令牌、端口和外部访问开关 | 避免调用方把自己锁在外面，或自行扩大权限 |
| 新增或修改 Shell 节点 | 等于允许在电脑上执行任意命令。已有计划中的 Shell 节点可以照常运行 |
| 安装、卸载插件，执行更新 | 会加载或替换程序代码，只在界面操作 |
| 对游戏以外的窗口输入、任意文件读写 | 不是 BetterGI 的业务能力。对游戏的键鼠输入从第 5 版起开放，见第 13 节 |
| 键鼠录制、攻略小窗 | 需求决定，不纳入范围。已录制的键鼠脚本仍可在第二批中浏览和运行 |
| 只有界面意义的操作（切换页面、主题、窗口位置） | 远程调用没有意义 |

## 7. MCP

- 只有一个端点 `/mcp`，针对账号的工具有可选的 `account` 参数。
- 每个对外的操作有一个工具，只列出令牌有权限使用的。
- 工具由操作注册表生成，名称为操作 ID 转成下划线形式，例如 `runs.start` → `runs_start`。现有的 `get_bgi_health`、`get_bgi_version` 改为 `system_health`、`system_version`。
- 影响为 `read` 的操作标记为只读，`manage` 标记为有破坏性。
- 截图以图片内容返回，后面附一句说明，写明图片位置怎样换算为坐标；事件流不提供工具，AI 用 `runs_get` 查询。

## 8. 对接方须知

- **QQ 机器人**：使用受限令牌。它默认除了退出软件都能做，所以机器人必须自己限制哪些 QQ 号、哪些群可以发指令，BetterGI 不认识 QQ 用户。
- **网页**：接口允许跨域。从公网网页访问本机地址时，浏览器可能要求用户授权访问本地网络。
- **手机等其他设备**：回环地址只能在本机访问。要远程操作，应由机器人转发，或以后增加“BetterGI 主动连接中转服务”的接入方式；不建议把端口直接映射到公网。

## 9. 实施

实施前处理的问题：

| 问题 | 处理 |
| --- | --- |
| 独立任务“按当前设置生成参数”写在 `TaskSettingsPageViewModel.CreateSoloTaskParam`，会弹窗和发 Toast；秘境次数、伐木次数等取自页面属性 | 移到服务层，页面与接口共用；缺少内容时返回原因，由页面弹窗 |
| 退出流程可能弹出配音草稿、下载确认框 | 接口调用时不弹窗：有需要确认的内容时返回 `needs_confirm`，带 `confirmed: true` 重试 |
| 独立任务结束后没有保留结果 | 操作层订阅 `RunCompleted`，保留最近 20 次 |
| 旧调度器的运行入口在 `ScriptControlViewModel` | 提取为 `ScriptGroupRunner`，页面、命令行和一条龙共用 |
| 按键宏只能由热键启动 | `KeyMacroHotkeyHost.RunOnce` 不经过快捷键执行一遍 |
| 修改设置会触发界面绑定 | 设置和触发器开关统一切到 UI 线程 |

代码位置（`BetterGenshinImpact/Service/ExternalAccess/`）：

| 目录 | 内容 |
| --- | --- |
| `Core` | 操作声明、注册表、按账号执行的入口、错误码、JSON 约定 |
| `Operations` | 各领域的操作类，新增接口时主要改这里 |
| `Http` | 路由表、请求检查、Web 服务的建立 |
| `Mcp` | 把操作公开为 MCP 工具 |
| `Events` | 事件中心和事件来源 |
| `Logging` | 日志采集、回放，以及后台进程的日志转发 |

新增一个接口的步骤：

1. 在 `Operations` 中的类里写一个带 `[ExternalOperation]` 的方法；新建的类实现 `IExternalOperations` 即可，不需要注册。针对账号的加一个 `ExternalAccount` 参数；直接操作游戏的标明 `RunsInGame`。
2. 需要对外时，按 3.4 节写明 `Permission`，并在 `ExternalHttpRoutes` 中加一条路由，MCP 工具自动提供。
3. 更新[外部接口文档](../api/external-api.md)。

单元测试位于 `Test/BetterGenshinImpact.UnitTest/ServiceTests/ExternalAccess/`，检查路由与操作一一对应、鉴权、错误码、按名称和 UID 找账号、事件流、MCP、修订冲突，以及 Shell 任务的限制。

打开游戏、运行任务、截图等依赖真实游戏的接口还没有验收。

## 10. 与第 5 版的差异

第 5 版没有发布过，不保留旧接口。直接连接子实例的程序需要改为连接主程序并填写 `account`。

| 第 5 版 | 第 6 版 |
| --- | --- |
| `/instances` 下的 6 个接口、`instance.changed`、`instance.deleted` | 删除；状态看 `GET /accounts`，打开和关闭用 `/runtime/start`、`/runtime/close-game` |
| 子实例的端口、`/i/<实例 ID>` 前缀、`baseUrl`，以及 `not_available`、`instance_mismatch`、`instance_running` | 删除 |
| `GET /status`、`runtime.changed`、`activity.changed` | 并入 `GET /accounts` 和 `account.changed` |
| `POST /runs` 返回 `{ "runId" }` | 返回 `{ "runs": [{ "accountId", "runId" }] }` |
| 事件和日志中的 `instance`、`instanceId` 说明来自哪个实例 | 改为 `account`；日志保留 `instance`，它是进程标识 |
| 计划触发器的 `instances`、计划的 `account_id` | 改为触发器的 `accounts` 和 `run_mode` |
| 设置方案 `/profiles` | 删除，每个账号有自己的设置 |
| 设置、战斗队伍、实时触发写入共用的配置，其他实例重启后生效 | 写入账号的配置，立即生效 |

其他仍然有效的取舍：

| 内容 | 做法 | 原因 |
| --- | --- | --- |
| 检查更新 | 只查询稳定版 | 查询其他渠道时会弹出提示 |
| 一条龙 | 作为任务计划运行；用独立任务接口启动时返回 `needs_input` | 独立任务的一条龙依赖页面上的配置 |
| 计划、战斗队伍 | 直接使用文件格式（下划线字段、数字枚举） | 避免维护第二套模型，并保证修改时不丢内容 |

## 11. 确认记录

| 编号 | 问题 | 结论 |
| --- | --- | --- |
| Q1 | 日志 WebSocket 是否需要令牌？ | 需要，见 3.3 节 |
| Q2 | 子实例端口如何确定？ | 第 6 版起不再有子实例的接口 |
| Q3 | 是否禁止通过接口编辑 Shell 节点、安装插件？ | 禁止，见第 6 节 |
| Q4 | 第一批的范围 | 按第 4 节 |
| Q5 | 主程序能否操作其他账号的游戏？ | 能，这是第 6 版的核心，见 3.2 节 |

## 12. 为网页版补充的内容

| 内容 | 做法 |
| --- | --- |
| 接口描述 `GET /openapi.json` | 由操作注册表和路由表生成，新增接口时不需要维护。它描述接口本身，因此与事件流一样不是操作，也没有 MCP 工具 |
| 任务类型与建立任务 | `taskTypes.list`、`taskTypes.get`、`plans.createTask`。生成任务与界面添加任务使用同一个服务，只返回内容、不保存。参数的可选内容和说明从界面层移到 `PuloniaTaskParameterGuide`，两边共用 |
| 设置说明 `settings.describe` | 类型和默认值取自配置类；名称、说明和所在的卡片取自软件设置页的 XAML（与快速查找使用同一份读取代码），新增设置时不需要另外登记。只在界面代码中写明的可选内容移到 `SettingChoices` |
| 脚本详情 `scripts.get` | README 和 JS 脚本的设置项；网页形式的设置页只标明存在 |
| 运行进度 | 取自启动时固定的任务快照，编辑计划不影响正在进行的运行 |
| 启动失败原因 | 由各运行环境返回原因，而不是只弹窗。弹窗不再阻塞启动流程，接口调用后可以马上再次启动 |
| 桌面分身和网页版云原神的日志 | 后台进程经实例通信分批转发到主程序，约 0.2 秒一批。日志属于哪个账号由连接决定，不采用消息中的内容。转发失败时不写日志，避免循环 |
| 变化事件 `data.changed` | 0.5 秒内的变化合并成一条。计划和仓库的文件可能被其他程序修改，因此每秒检查文件时间；其余使用现有的变化通知 |

设置说明的已知限制：18 个分类共 290 项设置，178 项有中文名。其余的没有出现在设置页上，多数是识别区域、坐标等开发用的参数；树脂使用方式（`resinUsage`）在界面上是一个专用控件，因此其中的各项也没有名称，网页需要专门处理。

## 13. 底层操作能力

第 5 版起，外部程序除了运行现成的任务，还可以把 BetterGI 当作“眼睛和手”，自己看画面、自己操作。共新增 9 个操作，并让截图可以只截一块区域。设计见 [BetterGI 作为操作器](game-operator.md)，参数和示例见[外部接口文档](../api/external-api.md#看画面和操作键鼠)。
