# BetterGI 外部接口文档

BetterGI 在本机提供 HTTP API、事件流、实时日志和 MCP，供网页、QQ 机器人等程序操作软件。接口范围和设计原因见[设计文档](../design/external-api.md)。

## 快速开始

### 1. 启用接口

在软件“设置”页的外部访问服务中启用 HTTP API（需要 MCP 或实时日志时一并启用），立即生效，然后按用途复制[令牌](#令牌与权限)：网页版用完全访问令牌，机器人等程序用受限令牌。

- 默认地址：`http://127.0.0.1:30648/api/v1`，下文的路径都相对这个地址。
- 接口只监听本机，其他设备不能直接访问。
- 令牌不要公开。BetterGI 不认识 QQ 用户，机器人必须自己限制哪些用户和群可以发指令。

### 2. 发送请求

除跨域预检外，所有请求都要带令牌：

```bash
curl -H "Authorization: Bearer <令牌>" http://127.0.0.1:30648/api/v1/accounts
```

```bash
curl -X POST http://127.0.0.1:30648/api/v1/runs \
  -H "Authorization: Bearer <令牌>" \
  -H "Content-Type: application/json" \
  -d '{ "planId": "pln_q8x7nenty5j5ze13" }'
```

Windows 自带的 PowerShell：

```powershell
$headers = @{ Authorization = "Bearer <令牌>" }
Invoke-RestMethod http://127.0.0.1:30648/api/v1/plans -Headers $headers
```

### 3. 选择账号

BetterGI 只有这一个地址。软件中有多个账号时，用 `account` 参数说明操作哪一个：

```bash
curl -X POST http://127.0.0.1:30648/api/v1/runs \
  -H "Authorization: Bearer <令牌>" \
  -H "Content-Type: application/json" \
  -d '{ "planId": "pln_q8x7nenty5j5ze13", "account": "小号" }'
```

- `account` 填账号的名称、UID 或 ID。有多个同名的账号时返回 `invalid_argument`，请改用 UID 或 ID。
- 省略时使用账号列表中的第一个，与软件窗口正在显示哪个账号无关。只有一个账号时不需要填写。
- 在 `GET`、`DELETE` 请求中写在查询字符串，在其他请求中写在请求体，在 `/accounts/{account}/…` 中写在路径。
- 与账号无关的操作（例如读取计划）没有这个参数，传入时返回 `invalid_argument`。

不需要关心账号在本机、桌面分身还是云原神玩，也不需要先打开游戏：

```text
1. POST /runs                开始运行，游戏没有打开时自动打开，得到 runId
2. GET  /runs/{runId}        查询结果，或用 /events 等待事件
3. GET  /accounts            查看各账号现在的状态，例如是否需要登录
```

直接操作游戏的接口（截图、键鼠、演奏、停止任务等）不会自动打开游戏，没有打开时返回 `runtime_not_running`。需要时先调用 `POST /runtime/start`。

## 通用约定

### 请求

- 参数可以来自路径、查询字符串和 JSON 请求体，三者会合并，同名时以路径为准。各接口的参数表列出了推荐的位置。
- 请求体必须是 JSON 对象。出现不认识的参数时返回 `invalid_argument`，便于发现拼写错误。
- 路径和查询字符串中的中文需要按 URL 编码，下文为便于阅读没有编码。
- 示例中的 ID、名称和数值只用来说明格式，实际取值请先查询对应的列表接口。

### 响应

- 字段名为 camelCase，枚举为 camelCase 字符串，时间为带时区的 ISO 8601。
- 成功时直接返回数据，没有 `code`、`data` 外壳。
- `200` 表示完成并返回数据，`204` 表示完成但没有数据。
- `202` 表示已经开始但没有完成。断开连接不会取消它，用查询接口或事件取得结果。
- 任务参数、计划和战斗队伍的内容与软件保存的文件一致，使用下划线字段名。

### 错误

失败时返回统一格式：

```json
{ "code": "busy", "message": "计划“每日采集”还没有跑完。", "details": { "account": "acc_main", "runId": "run_20261227-203000-ab12", "status": "running" } }
```

`message` 可以直接展示给用户；程序只应根据 `code` 判断。`details` 的内容因错误而异，没有时为 `null`。

| `code` | HTTP | 含义 | 建议处理 |
| --- | --- | --- | --- |
| `invalid_argument` | 400 | 参数不正确 | 修改请求 |
| `unauthorized` | 401 | 令牌缺失或错误 | 重新复制令牌；重新生成后旧令牌立即失效 |
| `forbidden` | 403 | 受限令牌没有这项权限，或操作被禁止，例如新增 Shell 任务 | 在设置中打开权限，或在软件中操作 |
| `not_found` | 404 | 账号、计划、运行等不存在，或地址写错 | 重新查询列表 |
| `busy` | 409 | 已有任务在运行、同一计划还没跑完，或打开游戏时有冲突，见下表 | 等待，或先停止 |
| `runtime_not_running` | 409 | 游戏没有打开，或还不能截图和操作 | 先调用 `POST /runtime/start` |
| `needs_input` | 409 | 还缺用户的选择 | 按 `message` 提示用户 |
| `needs_confirm` | 409 | 需要确认 | 询问用户后带 `confirmed=true` 重试 |
| `revision_conflict` | 409 | 数据已被别处修改 | 重新读取后再修改 |
| `operation_failed` | 409 | 当前状态下不能完成 | 把 `message` 告诉用户 |
| `internal_error` | 500 | 未预期的错误 | 查看软件日志 |

`busy` 的 `details` 说明是什么占用着：

| `details` | 含义 | 怎样让出来 |
| --- | --- | --- |
| `account`、`runId`、`status` | 账号还没有跑完同一个计划，可能还在排队 | `POST /runs/{runId}/cancel` |
| `runId`、`taskId` | 独立任务不能排队，正在运行的是另一个独立任务 | `POST /activity/stop` |
| `kind`、`id`、`name`、`paused` | 已有任务在运行，不能演奏或操作键鼠 | `POST /activity/stop`；操作键鼠前暂停也可以 |
| `account`、`place` | 账号正开在别处，或要用的地方正开着别的账号 | 对 `account` 调用 `POST /runtime/close-game` |

### 令牌与权限

每个接口需要一项权限。完全访问令牌拥有全部权限；受限令牌的权限在软件“设置 → 本机外部访问服务”中勾选，修改后立即生效：

| 权限 | `x-permission` | 包括 | 受限令牌默认 |
| --- | --- | --- | --- |
| 查看 | `read` | 查询状态和列表、截图、识别画面、事件流、实时日志 | 总是允许 |
| 运行任务 | `control` | 开始、停止和暂停任务，打开和关闭游戏，开关功能 | 允许 |
| 修改计划和设置 | `manage` | 修改或删除保存的数据，包括战斗队伍、按键宏、插件和存储 | 允许 |
| 操作键鼠 | `input` | 直接在游戏中点击和按键 | 允许 |
| 退出 BetterGI | `shutdown` | 退出软件 | 不允许 |

- 没有权限时返回 `forbidden`，`message` 说明缺少哪一项。
- 两种令牌各有一个，可以分别重新生成，互不影响。
- 连接 MCP 时，工具列表中没有令牌不能使用的工具。

### 公开与不公开

- **公开**的接口供任何外部程序使用，发布后保持兼容，有对应的 MCP 工具。
- **不公开**的接口供网页版和软件内的 AI 助手使用，例如编辑计划、修改设置。其他程序也能调用，但参数和返回内容直接使用软件的内部结构，会随版本变化，也没有 MCP 工具。机器人等程序不要依赖它们。

[接口描述](#接口描述)中的 `x-exposure` 为 `public` 或 `firstParty`，对应这两类。

## 事件流

`GET /events` 使用 SSE（Server-Sent Events）持续推送全部账号的事件，只需要一条连接。浏览器的 `EventSource` 不能设置请求头，请改用 `fetch` 读取。

```bash
curl -N -H "Authorization: Bearer <令牌>" http://127.0.0.1:30648/api/v1/events
```

```text
: connected

event: run.changed
data: {"type":"run.changed","time":"2026-12-27T20:30:01+08:00","account":"acc_main","data":{...}}

: ping
```

以 `:` 开头的行是注释，每 15 秒一次，用于保持连接。每条事件的 `data` 是下面的 JSON：

```json
{
  "type": "data.changed",
  "time": "2026-12-27T20:30:01.52+08:00",
  "account": null,
  "data": { "kind": "plans" }
}
```

`account` 是相关的账号 ID，与账号无关时为 `null`。

| 事件 | 时机 | `data` |
| --- | --- | --- |
| `account.changed` | 账号的游戏状态、正在做的任务或排队数量变化；暂停、继续和计划执行到下一个任务也会通知 | [Account](#account) |
| `run.changed` | 计划运行的状态或当前任务变化 | [Run](#run)，不含各任务的结果 |
| `soloRun.changed` | 独立任务状态变化，结束时带结果 | [SoloRun](#solorun) |
| `data.changed` | 数据变化，约 0.5 秒内的多次变化合并成一条 | [DataChanged](#datachanged)，只说明哪一类数据变了，需要重新查询 |

断线期间的事件不会补发。重新连接后，先查询 `GET /accounts` 和正在等待的运行。

## 接口描述

`GET /openapi.json` 返回 OpenAPI 3.1 描述，由程序中的接口声明直接生成，始终与当前版本一致，可以导入接口调试工具或用来生成代码。需要令牌，没有对应的 MCP 工具。`x-permission` 是需要的[权限](#令牌与权限)，`x-exposure` 说明是否公开。有类型为 `string` 的 `account` 参数的操作针对一个账号，类型还可以是 `null` 的是筛选条件。

## 实时日志

需要在设置中启用 WebSocket：

```text
ws://127.0.0.1:30648/ws/v1/logs?minimumLevel=Information
```

包括主程序，以及在桌面分身、云原神中操作游戏的后台进程的日志，用 `account` 区分：后台进程的日志带它的账号 ID，主程序的为 `null`。在本机玩的账号由主程序操作，它的日志也是 `null`。

- 令牌放在 `Authorization` 请求头中；浏览器不能设置请求头，可以改用 `&access_token=<令牌>`。只有这个地址接受这种写法。
- `minimumLevel` 可以是 `Verbose`、`Debug`、`Information`、`Warning`、`Error`、`Fatal`，默认 `Information`。
- `account` 填账号的名称、UID 或 ID 时，只接收它在桌面分身或云原神中产生的日志。
- 连接后先发送最近的日志（主程序和每个后台进程各最多 1000 条），再持续推送新日志，每条是一个 [ExternalLogEvent](#externallogevent)。
- 接收过慢时会丢弃最旧的日志，并发送 `{ "type": "dropped", "count": 12 }`。

## MCP

地址为 `http://127.0.0.1:30648/mcp`，使用 Streamable HTTP，令牌与 HTTP 接口相同：

```json
{
  "mcpServers": {
    "bettergi": {
      "type": "http",
      "url": "http://127.0.0.1:30648/mcp",
      "headers": { "Authorization": "Bearer <令牌>" }
    }
  }
}
```

每个公开的 HTTP 接口有一个对应的工具，参数相同，工具名见各接口的说明；不公开的接口没有工具。针对账号的工具有可选的 `account` 参数。失败时工具结果的 `isError` 为 `true`，内容是上面的错误 JSON。事件流没有对应的工具，用 `runs_get` 等工具查询。

## 接口一览

“公开”的含义见[公开与不公开](#公开与不公开)。

**账号**

| 接口 | 说明 | 权限 | 公开 |
| --- | --- | --- | --- |
| [`GET /accounts`](#get-accounts) | 列出全部账号：在哪里玩、游戏是否打开、正在做什么 | 查看 | 是 |
| [`PUT /accounts/{account}/place`](#put-accountsaccountplace) | 改变账号在哪里玩，下次打开游戏时生效 | 修改计划和设置 | 否 |
| [`GET /accounts/{account}/route-completions`](#get-accountsaccountroute-completions) | 列出账号各条路线最近一次完成的时间 | 查看 | 否 |
| [`DELETE /accounts/{account}/route-completions`](#delete-accountsaccountroute-completions) | 清除指定路线的完成记录 | 修改计划和设置 | 否 |
| [`GET /accounts/{account}/inventory`](#get-accountsaccountinventory) | 取得账号各种物品最近一次记录的数量 | 查看 | 是 |

**游戏**

| 接口 | 说明 | 权限 | 公开 |
| --- | --- | --- | --- |
| [`POST /runtime/start`](#post-runtimestart) | 打开账号的游戏 | 运行任务 | 是 |
| [`POST /runtime/stop`](#post-runtimestop) | 停止操作在本机玩的账号，不关闭游戏 | 运行任务 | 否 |
| [`POST /runtime/close-game`](#post-runtimeclose-game) | 关闭账号的游戏，或取消正在打开 | 运行任务 | 是 |
| [`POST /runtime/activate-window`](#post-runtimeactivate-window) | 显示账号的游戏画面，例如让用户登录 | 运行任务 | 是 |
| [`GET /runtime/screenshot`](#get-runtimescreenshot) | 截取当前游戏画面，可以只截取一块区域 | 查看 | 是 |
| [`POST /activity/stop`](#post-activitystop) | 停止账号正在运行的任务 | 运行任务 | 是 |
| [`POST /activity/pause`](#post-activitypause) | 暂停正在运行的任务 | 运行任务 | 是 |
| [`POST /activity/resume`](#post-activityresume) | 继续已暂停的任务 | 运行任务 | 是 |

**软件与日志**

| 接口 | 说明 | 权限 | 公开 |
| --- | --- | --- | --- |
| [`GET /health`](#get-health) | 检查 BetterGI 是否正常运行 | 查看 | 是 |
| [`GET /version`](#get-version) | 取得 BetterGI 版本和接口版本 | 查看 | 是 |
| [`GET /system/update`](#get-systemupdate) | 检查 BetterGI 是否有新的稳定版本 | 查看 | 否 |
| [`POST /system/shutdown`](#post-systemshutdown) | 退出 BetterGI | 退出 BetterGI | 是 |
| [`GET /logs`](#get-logs) | 查询最近的日志 | 查看 | 是 |

**看画面和操作键鼠**

| 接口 | 说明 | 权限 | 公开 |
| --- | --- | --- | --- |
| [`GET /screen/state`](#get-screenstate) | 查看游戏窗口和当前界面 | 查看 | 是 |
| [`GET /screen/texts`](#get-screentexts) | 识别画面中的文字及其位置 | 查看 | 是 |
| [`GET /screen/images`](#get-screenimages) | 在画面中查找模板图片 | 查看 | 是 |
| [`GET /screen/templates`](#get-screentemplates) | 列出可以用来找图的模板 | 查看 | 是 |
| [`PUT /screen/templates/{name}`](#put-screentemplatesname) | 保存一张模板图片 | 运行任务 | 是 |
| [`GET /screen/color`](#get-screencolor) | 取得一个位置的颜色 | 查看 | 是 |
| [`GET /screen/color-blocks`](#get-screencolor-blocks) | 查找颜色相近的部分 | 查看 | 是 |
| [`POST /input`](#post-input) | 依次执行一组键盘和鼠标动作 | 操作键鼠 | 是 |

**实时触发**

| 接口 | 说明 | 权限 | 公开 |
| --- | --- | --- | --- |
| [`GET /triggers`](#get-triggers) | 列出自动拾取、自动剧情等实时触发功能及其开关 | 查看 | 是 |
| [`PATCH /triggers/{id}`](#patch-triggersid) | 开启或关闭一个实时触发功能 | 运行任务 | 是 |

**快速运行**

| 接口 | 说明 | 权限 | 公开 |
| --- | --- | --- | --- |
| [`GET /quick-run/items`](#get-quick-runitems) | 按名称搜索可以快速运行的内容 | 查看 | 是 |
| [`POST /quick-run/runs`](#post-quick-runruns) | 为账号运行一项内容 | 运行任务 | 是 |

**任务计划与运行**

| 接口 | 说明 | 权限 | 公开 |
| --- | --- | --- | --- |
| [`GET /plans`](#get-plans) | 列出已保存的任务计划 | 查看 | 是 |
| [`GET /plans/{planId}`](#get-plansplanid) | 取得一个任务计划的完整内容 | 查看 | 否 |
| [`GET /plans/{planId}/preview`](#get-plansplanidpreview) | 预测为账号运行一次计划时哪些任务会执行、哪些会跳过 | 查看 | 否 |
| [`PATCH /plans/{planId}/triggers/{triggerId}`](#patch-plansplanidtriggerstriggerid) | 启用或停用计划的一个定时或快捷键触发器 | 运行任务 | 否 |
| [`GET /plan-triggers`](#get-plan-triggers) | 列出全部计划的定时和快捷键触发器：为谁运行，下次什么时候运行，上次是否按时运行 | 查看 | 否 |
| [`POST /plans`](#post-plans) | 新建任务计划 | 修改计划和设置 | 否 |
| [`PUT /plans/{planId}`](#put-plansplanid) | 用完整内容替换一个任务计划 | 修改计划和设置 | 否 |
| [`DELETE /plans/{planId}`](#delete-plansplanid) | 删除一个任务计划 | 修改计划和设置 | 否 |
| [`GET /task-types`](#get-task-types) | 列出可以放进计划的任务类型，包括各独立任务、路线、JS 脚本和键鼠脚本 | 查看 | 否 |
| [`GET /task-types/{taskType}`](#get-task-typestasktype) | 取得一种任务的参数和共享设置说明，包括中文名、默认值和可选内容 | 查看 | 否 |
| [`POST /plan-tasks`](#post-plan-tasks) | 按任务类型或脚本生成一个计划任务并返回，不会保存；放进计划内容的 children 后用 plans.create 或 plans.update 保存 | 运行任务 | 否 |
| [`POST /runs`](#post-runs) | 为一个或多个账号运行一个已保存的任务计划 | 运行任务 | 是 |
| [`GET /runs`](#get-runs) | 列出全部账号的计划运行 | 查看 | 是 |
| [`GET /runs/{runId}`](#get-runsrunid) | 取得一次计划运行的状态和各任务的结果 | 查看 | 是 |
| [`POST /runs/{runId}/cancel`](#post-runsrunidcancel) | 取消一次计划运行 | 运行任务 | 是 |

**独立任务**

| 接口 | 说明 | 权限 | 公开 |
| --- | --- | --- | --- |
| [`GET /solo-tasks`](#get-solo-tasks) | 列出自动秘境、自动伐木等可以单独运行的任务 | 查看 | 是 |
| [`GET /solo-tasks/{taskId}`](#get-solo-taskstaskid) | 取得一个独立任务的参数说明 | 查看 | 是 |
| [`POST /solo-runs`](#post-solo-runs) | 启动一个独立任务 | 运行任务 | 是 |
| [`GET /solo-runs`](#get-solo-runs) | 列出账号正在运行和最近结束的独立任务，包括从软件界面启动的，最近开始的在前 | 查看 | 是 |
| [`GET /solo-runs/{runId}`](#get-solo-runsrunid) | 查询一次独立任务运行的状态和结果 | 查看 | 是 |
| [`POST /solo-runs/{runId}/stop`](#post-solo-runsrunidstop) | 停止一次独立任务运行 | 运行任务 | 是 |

**脚本与仓库**

| 接口 | 说明 | 权限 | 公开 |
| --- | --- | --- | --- |
| [`GET /repositories`](#get-repositories) | 列出脚本仓库 | 查看 | 否 |
| [`POST /repositories/{id}/sync`](#post-repositoriesidsync) | 从网络同步一个脚本仓库 | 运行任务 | 否 |
| [`GET /scripts`](#get-scripts) | 浏览或搜索路线、JS 脚本和键鼠脚本 | 查看 | 是 |
| [`GET /scripts/detail`](#get-scriptsdetail) | 取得一个脚本的说明；JS 脚本还包括 README 和可以填写的设置项 | 查看 | 是 |
| [`POST /script-runs`](#post-script-runs) | 为账号直接运行一个脚本或一个路线目录 | 运行任务 | 是 |

**设置与战斗队伍**

| 接口 | 说明 | 权限 | 公开 |
| --- | --- | --- | --- |
| [`GET /settings`](#get-settings) | 列出可以读取和修改的设置分类 | 查看 | 否 |
| [`GET /settings/{section}`](#get-settingssection) | 读取账号在一个分类中的全部设置 | 查看 | 否 |
| [`GET /settings/{section}/schema`](#get-settingssectionschema) | 取得一个分类的全部设置说明：类型、默认值、可选内容、名称和说明 | 查看 | 否 |
| [`PATCH /settings/{section}`](#patch-settingssection) | 修改账号在一个分类中的若干设置 | 修改计划和设置 | 否 |
| [`GET /combat-teams`](#get-combat-teams) | 取得账号的全部战斗队伍和默认队伍 | 查看 | 否 |
| [`PUT /combat-teams`](#put-combat-teams) | 用完整内容替换账号的全部战斗队伍 | 修改计划和设置 | 否 |

**按键宏**

| 接口 | 说明 | 权限 | 公开 |
| --- | --- | --- | --- |
| [`GET /key-macros`](#get-key-macros) | 列出按键宏 | 查看 | 是 |
| [`GET /key-macros/{name}`](#get-key-macrosname) | 取得一个按键宏 | 查看 | 否 |
| [`POST /key-macros`](#post-key-macros) | 新建按键宏 | 修改计划和设置 | 否 |
| [`PATCH /key-macros/{name}`](#patch-key-macrosname) | 修改按键宏的名称、脚本、触发方式或是否启用 | 修改计划和设置 | 否 |
| [`DELETE /key-macros/{name}`](#delete-key-macrosname) | 删除按键宏 | 修改计划和设置 | 否 |
| [`POST /key-macros/{name}/run`](#post-key-macrosnamerun) | 把按键宏执行一遍 | 运行任务 | 是 |

**自动演奏**

| 接口 | 说明 | 权限 | 公开 |
| --- | --- | --- | --- |
| [`GET /music/scores`](#get-musicscores) | 列出曲库目录中的曲谱 | 查看 | 否 |
| [`GET /music/playback`](#get-musicplayback) | 取得正在演奏的曲目和进度 | 查看 | 否 |
| [`POST /music/play`](#post-musicplay) | 从一首曲谱开始演奏 | 运行任务 | 否 |
| [`POST /music/pause`](#post-musicpause) | 暂停演奏 | 运行任务 | 否 |
| [`POST /music/resume`](#post-musicresume) | 继续演奏 | 运行任务 | 否 |
| [`POST /music/next`](#post-musicnext) | 切换到下一首 | 运行任务 | 否 |
| [`POST /music/previous`](#post-musicprevious) | 切换到上一首 | 运行任务 | 否 |
| [`POST /music/stop`](#post-musicstop) | 停止演奏 | 运行任务 | 否 |

**插件、通知、下载与存储**

| 接口 | 说明 | 权限 | 公开 |
| --- | --- | --- | --- |
| [`GET /plugins`](#get-plugins) | 列出已安装的插件和状态 | 查看 | 否 |
| [`PATCH /plugins/{id}`](#patch-pluginsid) | 启用或停用一个已安装的插件；补丁插件在重启后生效 | 修改计划和设置 | 否 |
| [`GET /notifications/channels`](#get-notificationschannels) | 列出通知渠道和是否启用 | 查看 | 否 |
| [`POST /notifications/channels/{id}/test`](#post-notificationschannelsidtest) | 通过一个已启用的渠道发送测试通知 | 运行任务 | 否 |
| [`GET /downloads`](#get-downloads) | 列出本次启动后的下载任务和进度 | 查看 | 否 |
| [`GET /storage`](#get-storage) | 列出软件各部分占用的磁盘空间 | 查看 | 否 |
| [`POST /storage/{id}/cleanup`](#post-storageidcleanup) | 清理一块磁盘空间 | 修改计划和设置 | 否 |

## 账号

### GET /accounts

列出全部账号：在哪里玩、游戏是否打开、正在做什么、有多少计划在排队；不包含登录资料。省略 account 参数的操作使用其中第一个账号。

操作 ID `accounts.list` · MCP 工具 `accounts_list` · 权限：查看

请求：

```http
GET /accounts
```

响应：`200 OK`，[Account](#account) 数组

```json
[
  {
    "id": "acc_main",
    "name": "大号",
    "uid": "100000001",
    "serverTimeZone": "utcPlus8",
    "place": "local",
    "state": "busy",
    "activity": {
      "kind": "run",
      "id": "run_20261227-203000-ab12",
      "name": "每日采集",
      "paused": false,
      "startedAt": "2026-12-27T20:30:01+08:00",
      "taskName": "自动伐木",
      "index": 1,
      "total": 12,
      "loginRequest": null
    },
    "queuedRuns": 1,
    "error": null,
    "reconnecting": false
  },
  {
    "id": "acc_sub",
    "name": "小号",
    "uid": null,
    "serverTimeZone": "utcPlus8",
    "place": "cloud",
    "state": "needsLogin",
    "activity": null,
    "queuedRuns": 0,
    "error": null,
    "reconnecting": false
  }
]
```

- 按软件中的顺序排列，第一个就是省略 `account` 时使用的账号。
- `state` 的含义见 [GameState](#gamestate)。等待登录时，用 `POST /runtime/activate-window` 在电脑上显示登录画面，由用户登录，之后自动继续。
- `activity.loginRequest` 不为 `null` 时，任务正在等用户在游戏里登录这个账号。

### PUT /accounts/{account}/place

改变账号在哪里玩：本机、桌面分身或云原神；下次打开游戏时生效，不影响已经打开的游戏。

操作 ID `accounts.setPlace` · 不公开，没有 MCP 工具 · 权限：修改计划和设置

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 路径 | 字符串 | 是 | 账号的名称、UID 或 ID，取自 accounts.list |
| `place` | 请求体 | [GamePlace](#gameplace) | 是 | 在哪里玩：local 本机，会占用鼠标键盘；desktop 桌面分身，不占用鼠标键盘；cloud 云原神，不用安装游戏 |

请求：

```http
PUT /accounts/acc_main/place
```

请求体：

```json
{"place": "desktop"}
```

响应：`200 OK`，[AccountPlace](#accountplace)

```json
{"place": "desktop", "needsReopen": true}
```

`needsReopen` 为 `true` 时游戏还开在原来的地方，用 `POST /runtime/close-game` 关闭后再打开才会换过去。

### GET /accounts/{account}/route-completions

列出账号各条路线最近一次完成的时间。

操作 ID `accounts.listRouteCompletions` · 不公开，没有 MCP 工具 · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 路径 | 字符串 | 是 | 账号的名称、UID 或 ID，取自 accounts.list |

请求：

```http
GET /accounts/acc_main/route-completions
```

响应：`200 OK`，[RouteCompletion](#routecompletion) 数组

```json
[
  {
    "route": "repository:official/pathing/地方特产/蒙德/示例路线.json",
    "completedAt": "2026-12-27T12:40:00+00:00",
    "runId": "run_20261227-203000-ab12"
  }
]
```

最近完成的在前。

### DELETE /accounts/{account}/route-completions

清除指定路线的完成记录，下次运行时会重新执行这些路线。

操作 ID `accounts.clearRouteCompletions` · 不公开，没有 MCP 工具 · 权限：修改计划和设置

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 路径 | 字符串 | 是 | 账号的名称、UID 或 ID，取自 accounts.list |
| `routes` | 请求体 | 字符串 数组 | 是 | 要清除的路线标识，取自 accounts.listRouteCompletions |

请求：

```http
DELETE /accounts/acc_main/route-completions
```

请求体：

```json
{"routes": ["repository:official/pathing/地方特产/蒙德/示例路线.json"]}
```

响应：`200 OK`，[ClearRouteCompletions](#clearroutecompletions)

```json
{"clearedCount": 1}
```

`DELETE` 请求需要带请求体。

### GET /accounts/{account}/inventory

取得账号各种物品最近一次记录的数量。

操作 ID `accounts.getInventory` · MCP 工具 `accounts_get_inventory` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 路径 | 字符串 | 是 | 账号的名称、UID 或 ID，取自 accounts.list |

请求：

```http
GET /accounts/acc_main/inventory
```

响应：`200 OK`，[Inventory](#inventory)

```json
{
  "updatedAt": "2026-12-27T20:52:10+08:00",
  "items": [{"name": "小灯草", "category": "地方特产", "quantity": 128, "recordedAt": "2026-12-27T20:52:10+08:00"}]
}
```

只包含软件记录过的物品；还没有记录时 `updatedAt` 为 `null`。

## 游戏

### POST /runtime/start

打开账号的游戏，在它所选的地方（本机、桌面分身或云原神）启动，直到能够截图和操作；已经打开时不做任何事。立即返回，用 accounts.list 查看是否已打开、是否需要登录，失败原因在 error 中。

操作 ID `runtime.start` · MCP 工具 `runtime_start` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /runtime/start
```

响应：`202 Accepted`，没有内容。

- 开始任务的接口会自动打开游戏，只在想提前打开时调用。已经打开或正在打开时不做任何事。
- 打开可能持续很久（启动、登录、排队）。用 `GET /accounts` 或 `account.changed` 事件等待 `state` 变为 `ready`。失败时回到 `closed`，原因在 `error` 中。
- 账号正开在别处，或要用的地方正开着别的账号时返回 `busy`。

### POST /runtime/stop

停止截图和正在运行的任务，不关闭游戏；立即返回。只用于在本机玩的账号，在桌面分身和云原神里玩的请用 activity.stop 停止任务，或用 runtime.closeGame 关闭。

操作 ID `runtime.stop` · 不公开，没有 MCP 工具 · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /runtime/stop
```

响应：`202 Accepted`，没有内容。

账号不在本机玩时返回 `operation_failed`。

### POST /runtime/close-game

关闭账号的游戏，正在运行的任务随之停止，正在打开时取消打开；立即返回。

操作 ID `runtime.closeGame` · MCP 工具 `runtime_close_game` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /runtime/close-game
```

响应：`202 Accepted`，没有内容。

游戏没有打开时返回 `runtime_not_running`。在桌面分身里玩的，分身随之注销。

### POST /runtime/activate-window

显示账号的游戏画面：在本机玩的切到前台，在桌面分身和云原神里玩的打开它的窗口。需要登录时，显示后由用户在窗口中登录。操作键鼠前不需要调用。

操作 ID `runtime.activateWindow` · MCP 工具 `runtime_activate_window` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /runtime/activate-window
```

响应：`204 No Content`，没有内容。

用于让用户登录或自己看画面。`POST /input` 会自动切换到需要的窗口，不需要先调用它。游戏没有打开时返回 `runtime_not_running`。

### GET /runtime/screenshot

截取当前游戏画面，返回 JPEG 图片，UID 会被遮住；可以只截取一块区域，看清小字。

操作 ID `runtime.screenshot` · MCP 工具 `runtime_screenshot` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `maxWidth` | 查询 | 整数 | 否 | 图片最大宽度，超过时等比缩小；不填则为原始大小 |
| `x` | 查询 | 整数 | 否 | 区域左边的横坐标，以 1920×1080 的画面为准；四个区域参数都不填时为整个画面 |
| `y` | 查询 | 整数 | 否 | 区域上边的纵坐标；不填则从画面上边开始 |
| `width` | 查询 | 整数 | 否 | 区域宽度；不填则到画面右边 |
| `height` | 查询 | 整数 | 否 | 区域高度；不填则到画面下边 |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /runtime/screenshot?maxWidth=1280
```

响应：`200 OK`，JPEG 图片。

响应是图片本身，`Content-Type` 为 `image/jpeg`。MCP 工具在图片后面附一句说明，写明图片中的位置怎样换算为点击用的坐标。游戏没有打开时返回 `runtime_not_running`，游戏窗口最小化时返回 `operation_failed`。

### POST /activity/stop

停止账号正在运行的任务，与停止快捷键相同；排队的计划用 runs.cancel 取消。

操作 ID `activity.stop` · MCP 工具 `activity_stop` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /activity/stop
```

响应：`204 No Content`，没有内容。

空闲时调用不会报错。

### POST /activity/pause

暂停正在运行的任务，与暂停快捷键相同。

操作 ID `activity.pause` · MCP 工具 `activity_pause` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /activity/pause
```

响应：`204 No Content`，没有内容。

没有正在运行的任务时返回 `operation_failed`。

### POST /activity/resume

继续已暂停的任务。

操作 ID `activity.resume` · MCP 工具 `activity_resume` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /activity/resume
```

响应：`204 No Content`，没有内容。

## 软件与日志

### GET /health

检查 BetterGI 是否正常运行，返回进程标识和运行时长。

操作 ID `system.health` · MCP 工具 `system_health` · 权限：查看

请求：

```http
GET /health
```

响应：`200 OK`，[Health](#health)

```json
{
  "status": "healthy",
  "processId": 12345,
  "startedAt": "2026-12-27T18:00:00+08:00",
  "uptimeSeconds": 9000
}
```

### GET /version

取得 BetterGI 版本和接口版本。

操作 ID `system.version` · MCP 工具 `system_version` · 权限：查看

请求：

```http
GET /version
```

响应：`200 OK`，[Version](#version)

```json
{"product": "BetterGI", "version": "1.0.0", "apiVersion": "v1"}
```

### GET /system/update

检查 BetterGI 是否有新的稳定版本，只查询，不会更新。

操作 ID `system.checkUpdate` · 不公开，没有 MCP 工具 · 权限：查看

请求：

```http
GET /system/update
```

响应：`200 OK`，[Update](#update)

```json
{"currentVersion": "1.0.0", "latestVersion": "1.0.1", "hasUpdate": true}
```

没有查询到时 `latestVersion` 为 `null`。

### POST /system/shutdown

退出 BetterGI，全部账号正在运行的任务也会停止，云原神和桌面分身会一并关闭。

操作 ID `system.shutdown` · MCP 工具 `system_shutdown` · 权限：退出 BetterGI

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `confirmed` | 请求体 | 布尔 | 否 | 还有任务在运行、有未完成的下载或未保存的设置时，传 true 仍然退出；默认 `false` |

请求：

```http
POST /system/shutdown
```

请求体：

```json
{"confirmed": false}
```

响应：`202 Accepted`，没有内容。

还有任务在运行、有未完成的下载或未保存的设置时返回 `needs_confirm`，`message` 说明是哪些。

### GET /logs

查询 BetterGI 最近的日志，按时间从旧到新，包括桌面分身和云原神中产生的。

操作 ID `logs.list` · MCP 工具 `logs_list` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `minimumLevel` | 查询 | 字符串 | 否 | 最低级别：Debug、Information、Warning、Error，默认 Information |
| `limit` | 查询 | 整数 | 否 | 最多返回最近多少条，默认 200；主程序和每个后台进程各保留 1000 条 |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，只返回它在桌面分身或云原神中产生的日志；不填则返回全部 |

请求：

```http
GET /logs?minimumLevel=Warning&limit=50
```

响应：`200 OK`，[ExternalLogEvent](#externallogevent) 数组

```json
[
  {
    "type": "log",
    "sequence": 1024,
    "timestampUtc": "2026-12-27T12:30:00.123+00:00",
    "level": "Warning",
    "source": "BetterGenshinImpact.GameTask.TaskRunner",
    "message": "示例日志",
    "exception": null,
    "account": null,
    "instance": "Primary:S1:P12345:T1766838600000"
  }
]
```

- `account` 只有桌面分身和云原神中产生的日志才有；在本机玩的账号由主程序操作，它的日志与主程序的其他日志在一起。
- 后台进程的日志由它自己转发到主程序，会晚约 0.2 秒；正文和异常超过 3000 字的部分被截断。
- 实时日志见[实时日志](#实时日志)。

## 看画面和操作键鼠

用于自己编排操作：先看画面，再按键或点击，然后看画面确认结果。已有现成任务能完成的，优先运行任务。

**坐标**：以 1920×1080 的画面为准，左上角为 (0, 0)，与游戏窗口的实际大小无关。画面不是 16:9 时，宽或高会超过 1920 或 1080，以 [`GET /screen/state`](#get-screenstate) 返回的为准。识别结果中的 `centerX`、`centerY` 可以直接用来点击。

本组接口都要求游戏已打开并能够操作，否则返回 `runtime_not_running`。查看画面的接口在游戏窗口最小化时返回 `operation_failed`；游戏被其他窗口挡住不影响查看。右下角的 UID 会遮住，识别不到。

一个完整的例子，找到“领取”并点击：

```http
GET /screen/texts?text=领取&waitSeconds=5
```

```http
POST /input
Content-Type: application/json

{"steps": [{"type": "click", "x": 212, "y": 1016}, {"type": "wait", "durationMs": 800}, {"type": "keyPress", "key": "esc"}]}
```

### GET /screen/state

查看游戏窗口和当前界面：是否在前台、是否最小化、画面大小，以及处于主界面、对话、大地图还是其他界面。

操作 ID `screen.getState` · MCP 工具 `screen_get_state` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /screen/state
```

响应：`200 OK`，[ScreenState](#screenstate)

```json
{"foreground": true, "minimized": false, "width": 1920, "height": 1080, "ui": "bigMap", "hasCloseButton": true, "hasDialog": false, "inDomain": false}
```

最小化时也能查询，此时 `ui` 为 `null`。

### GET /screen/texts

识别游戏画面中的文字及其位置；可以只识别一块区域、只找指定的文字，或等待文字出现。

操作 ID `screen.readText` · MCP 工具 `screen_read_text` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `text` | 查询 | 字符串 | 否 | 只返回包含它的文字，忽略空格和大小写；不填则返回全部 |
| `waitSeconds` | 查询 | 数字 | 否 | 没有结果时继续等待，最多等多少秒，不超过 30；不填则只看一次 |
| `x` | 查询 | 整数 | 否 | 区域左边的横坐标，以 1920×1080 的画面为准；四个区域参数都不填时为整个画面 |
| `y` | 查询 | 整数 | 否 | 区域上边的纵坐标；不填则从画面上边开始 |
| `width` | 查询 | 整数 | 否 | 区域宽度；不填则到画面右边 |
| `height` | 查询 | 整数 | 否 | 区域高度；不填则到画面下边 |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /screen/texts?text=圣原&x=960&width=960
```

响应：`200 OK`，[ScreenText](#screentext) 数组

```json
[{"text": "慈皑圣原", "score": 1, "area": {"x": 1250, "y": 572, "width": 126, "height": 36, "centerX": 1313, "centerY": 590}}]
```

没有找到时返回空数组，等待超时也一样。

### GET /screen/images

在游戏画面中查找模板图片，返回相似程度和位置，最相似的在前；可以等待图片出现。

操作 ID `screen.findImage` · MCP 工具 `screen_find_image` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `template` | 查询 | 字符串 | 是 | 模板名称，取自 `GET /screen/templates`，或用 `PUT /screen/templates/{name}` 保存 |
| `threshold` | 查询 | 数字 | 否 | 相似程度要求，0～1；不填则使用模板自带的要求，一般为 0.8 |
| `maxCount` | 查询 | 整数 | 否 | 最多返回几处，1～100；默认 `10` |
| `waitSeconds` | 查询 | 数字 | 否 | 没有结果时继续等待，最多等多少秒，不超过 30；不填则只看一次 |
| `x` | 查询 | 整数 | 否 | 区域左边的横坐标，以 1920×1080 的画面为准；四个区域参数都不填时为整个画面 |
| `y` | 查询 | 整数 | 否 | 区域上边的纵坐标；不填则从画面上边开始 |
| `width` | 查询 | 整数 | 否 | 区域宽度；不填则到画面右边 |
| `height` | 查询 | 整数 | 否 | 区域高度；不填则到画面下边 |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /screen/images?template=QuickTeleport/MapCloseButton
```

响应：`200 OK`，[ScreenMatch](#screenmatch) 数组

```json
[{"score": 0.97, "area": {"x": 1822, "y": 26, "width": 40, "height": 40, "centerX": 1842, "centerY": 46}}]
```

没有找到时返回空数组。自带模板默认只在它平时出现的位置查找，填写区域后按区域查找。没有这个模板时返回 `not_found`。

### GET /screen/templates

列出可以用来找图的模板：软件自带的界面按钮和图标，以及保存的模板。

操作 ID `screen.listTemplates` · MCP 工具 `screen_list_templates` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `query` | 查询 | 字符串 | 否 | 只列出名称包含它的模板，不区分大小写 |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /screen/templates?query=close
```

响应：`200 OK`，[ScreenTemplates](#screentemplates)

```json
{"saved": ["活动关闭按钮"], "builtIn": ["QuickTeleport/MapCloseButton"]}
```


### PUT /screen/templates/{name}

保存一张模板图片，供 `GET /screen/images` 使用；只能用于这个账号，关闭游戏或退出软件后清除。

操作 ID `screen.saveTemplate` · MCP 工具 `screen_save_template` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `name` | 路径 | 字符串 | 是 | 模板名称，不能包含 `/`；同名的会被替换 |
| `image` | 请求体 | 字符串 | 否 | 图片文件的 base64，要从 1920×1080 的画面中截取；不填则从当前画面截取，此时必须填写区域 |
| `x` | 请求体 | 整数 | 否 | 区域左边的横坐标，以 1920×1080 的画面为准；四个区域参数都不填时为整个画面 |
| `y` | 请求体 | 整数 | 否 | 区域上边的纵坐标；不填则从画面上边开始 |
| `width` | 请求体 | 整数 | 否 | 区域宽度；不填则到画面右边 |
| `height` | 请求体 | 整数 | 否 | 区域高度；不填则到画面下边 |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
PUT /screen/templates/活动关闭按钮
```

请求体：

```json
{"x": 1820, "y": 24, "width": 44, "height": 44}
```

响应：`204 No Content`，没有内容。

边长要在 6 以上，不能是纯色，最多保存 100 张。

### GET /screen/color

取得游戏画面中一个位置的颜色。

操作 ID `screen.getColor` · MCP 工具 `screen_get_color` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `x` | 查询 | 整数 | 是 | 横坐标，以 1920×1080 的画面为准 |
| `y` | 查询 | 整数 | 是 | 纵坐标 |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /screen/color?x=960&y=540
```

响应：`200 OK`，[ScreenColor](#screencolor)

```json
{"color": "#FFCC32"}
```

### GET /screen/color-blocks

在游戏画面中查找颜色相近的部分，返回所占比例和各块的位置，最大的在前；用来判断按钮是否亮起、进度到哪里。

操作 ID `screen.findColor` · MCP 工具 `screen_find_color` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `color` | 查询 | 字符串 | 是 | 颜色，格式为 #RRGGBB；在网址中 # 写成 %23，也可以省略 |
| `tolerance` | 查询 | 整数 | 否 | 红、绿、蓝各自允许的差值，0～255；默认 `10` |
| `minSize` | 查询 | 整数 | 否 | 宽和高都小于它的部分视为杂点，不返回；默认 `5` |
| `maxCount` | 查询 | 整数 | 否 | 最多返回几块，1～100；默认 `10` |
| `x` | 查询 | 整数 | 否 | 区域左边的横坐标，以 1920×1080 的画面为准；四个区域参数都不填时为整个画面 |
| `y` | 查询 | 整数 | 否 | 区域上边的纵坐标；不填则从画面上边开始 |
| `width` | 查询 | 整数 | 否 | 区域宽度；不填则到画面右边 |
| `height` | 查询 | 整数 | 否 | 区域高度；不填则到画面下边 |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /screen/color-blocks?color=FFCC32&x=0&y=900&width=960&height=180
```

响应：`200 OK`，[ScreenColorBlocks](#screencolorblocks)

```json
{"ratio": 0.0417, "blocks": [{"area": {"x": 120, "y": 960, "width": 120, "height": 60, "centerX": 180, "centerY": 990}, "fill": 1}]}
```

### POST /input

操作游戏的键盘和鼠标：依次执行一组动作，全部做完才返回。

操作 ID `input.perform` · MCP 工具 `input_perform` · 权限：操作键鼠

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `steps` | 请求体 | [GameInputStep](#gameinputstep) 数组 | 是 | 依次执行的动作，最多 100 个，共不超过 60 秒；相邻动作之间自动间隔 50 毫秒 |
| `background` | 请求体 | 布尔 | 否 | 后台操作，不把游戏切到前台；默认 `false` |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /input
```

请求体（向前跑两秒并跳一下）：

```json
{"steps": [
  {"type": "keyDown", "action": "moveForward"},
  {"type": "wait", "durationMs": 1000},
  {"type": "keyPress", "action": "jump"},
  {"type": "wait", "durationMs": 1000},
  {"type": "keyUp", "action": "moveForward"}
]}
```

响应：`204 No Content`，没有内容。

- 游戏不在前台时先切到前台。执行中游戏离开前台、按下停止快捷键、不再操作游戏或有任务开始运行时，会中途停下并返回 `operation_failed`，`message` 写明停在第几个动作。
- 结束时按住没有松开的键会自动松开，不会保持到下一次请求。需要连续完成的动作要放在同一次。
- 有任务正在运行时返回 `busy`；先调用 `POST /activity/pause` 暂停任务后可以操作。
- 任何一个动作不能执行时返回 `invalid_argument`，此时一个动作也没有执行。
- 不能按 Windows 键。

后台操作的限制：只支持按键、左右键点击和等待；带坐标的点击会短暂移动鼠标；部分界面在后台没有反应，操作后请查看画面确认。云原神不需要前台，忽略 `background`，但不支持输入文字。

## 实时触发

### GET /triggers

列出自动拾取、自动剧情等实时触发功能及其开关。

操作 ID `triggers.list` · MCP 工具 `triggers_list` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /triggers
```

响应：`200 OK`，[Trigger](#trigger) 数组

```json
[
  {"id": "auto_pick", "name": "自动拾取", "enabled": true},
  {"id": "auto_skip", "name": "自动剧情", "enabled": true},
  {"id": "quick_teleport", "name": "快速传送", "enabled": false},
  {"id": "auto_fishing", "name": "半自动钓鱼", "enabled": false},
  {"id": "auto_eat", "name": "自动吃药", "enabled": false},
  {"id": "map_mask", "name": "地图遮罩", "enabled": false},
  {"id": "skill_cd", "name": "技能冷却提示", "enabled": false}
]
```

### PATCH /triggers/{id}

开启或关闭一个实时触发功能。

操作 ID `triggers.update` · MCP 工具 `triggers_update` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `id` | 路径 | 字符串 | 是 | 功能 ID，取自 triggers.list |
| `enabled` | 请求体 | 布尔 | 是 | 是否开启 |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
PATCH /triggers/auto_pick
```

请求体：

```json
{"enabled": true}
```

响应：`200 OK`，[Trigger](#trigger)

```json
{"id": "auto_pick", "name": "自动拾取", "enabled": true}
```

开关属于账号，立即生效，不影响其他账号。

## 快速运行

按名称运行材料、秘境、首领或脚本，不需要先建计划。

### GET /quick-run/items

按名称搜索可以快速运行的内容；搜索角色或武器时返回它们需要的材料。

操作 ID `quickRun.search` · MCP 工具 `quick_run_search` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `q` | 查询 | 字符串 | 是 | 材料、角色、武器、秘境、首领或脚本的名称 |
| `limit` | 查询 | 整数 | 否 | 最多返回多少条，默认 20 |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /quick-run/items?q=绮良良&limit=5
```

响应：`200 OK`，[QuickRunItem](#quickrunitem) 数组

```json
[
  {
    "key": "talent:巧思",
    "name": "「巧思」天赋书",
    "kind": "talent",
    "source": "昏识塔",
    "availability": "needsConfirm",
    "statusText": "今天没有开放",
    "confirmText": "今天没有开放，仍要运行吗？"
  },
  {
    "key": "boss:无相之草",
    "name": "无相之草",
    "kind": "boss",
    "source": "首领",
    "availability": "ready",
    "statusText": "可以运行",
    "confirmText": null
  }
]
```

只有 `availability` 为 `ready` 或 `needsConfirm` 的条目可以启动。

### POST /quick-run/runs

为账号运行一项内容，返回运行 ID；游戏没有打开时自动打开，已有任务时排队，之后用 runs.get 查看进度。

操作 ID `quickRun.start` · MCP 工具 `quick_run_start` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `key` | 请求体 | 字符串 | 是 | 条目标识，取自 quickRun.search |
| `ignoresCooldown` | 请求体 | 布尔 | 否 | 没刷新的路线也跑；默认 `false` |
| `skipsCharacterRoutes` | 请求体 | 布尔 | 否 | 跳过需要特定角色的路线；默认 `false` |
| `confirmed` | 请求体 | 布尔 | 否 | 材料没刷新或秘境没开放时，确认后传 true 仍然运行；默认 `false` |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /quick-run/runs
```

请求体：

```json
{"key": "talent:巧思", "ignoresCooldown": false, "skipsCharacterRoutes": false, "confirmed": true}
```

响应：`202 Accepted`，[RunStarted](#runstarted)

```json
{"runId": "run_20261227-203000-ab12"}
```

- 材料没刷新或秘境没开放时返回 `needs_confirm`，带 `confirmed: true` 重试。
- 还没有选过队伍时返回 `needs_input`，需要用户在软件的快速运行页面选一次队伍。
- 返回的 `runId` 用 `GET /runs/{runId}` 查询。

## 任务计划与运行

### GET /plans

列出已保存的任务计划；purpose 为 oneDragon 的是一条龙配置。

操作 ID `plans.list` · MCP 工具 `plans_list` · 权限：查看

请求：

```http
GET /plans
```

响应：`200 OK`，[PlanList](#planlist)

```json
{
  "plans": [
    {
      "id": "pln_q8x7nenty5j5ze13",
      "name": "每日采集",
      "description": "每天早上跑一遍",
      "purpose": "general",
      "revision": 1
    }
  ],
  "failures": []
}
```

一条龙配置也是任务计划，`purpose` 为 `oneDragon`。

### GET /plans/{planId}

取得一个任务计划的完整内容，包括任务树和触发器。

操作 ID `plans.get` · 不公开，没有 MCP 工具 · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `planId` | 路径 | 字符串 | 是 | 计划 ID，取自 plans.list |

请求：

```http
GET /plans/pln_q8x7nenty5j5ze13
```

响应：`200 OK`，[PlanDetail](#plandetail)

```json
{
  "id": "pln_q8x7nenty5j5ze13",
  "name": "每日采集",
  "revision": 1,
  "triggers": [{"id": "trg_fbbef67w1tj5hy67", "text": "每天 04:00", "kind": "schedule", "enabled": true}],
  "document": {
    "id": "pln_q8x7nenty5j5ze13",
    "schema_version": 6,
    "revision": 1,
    "name": "每日采集",
    "description": "每天早上跑一遍",
    "purpose": 0,
    "root_task": {
      "id": "tsk_ajc5wx8j8ca9cafp",
      "name": "每日采集",
      "task_type": "group",
      "path": null,
      "is_enabled": true,
      "parameters": {},
      "settings": {},
      "children": [
        {
          "id": "tsk_jd3yg7dd2wf9r869",
          "name": "自动伐木",
          "task_type": "solo.auto_wood",
          "path": null,
          "is_enabled": true,
          "parameters": {},
          "settings": {},
          "children": [],
          "policy": {
            "timeout_seconds": null,
            "failure_behavior": null,
            "max_retries": null,
            "retry_delay_seconds": null
          },
          "source": null
        }
      ],
      "policy": {"timeout_seconds": null, "failure_behavior": null, "max_retries": null, "retry_delay_seconds": null},
      "source": null
    },
    "triggers": [
      {
        "id": "trg_fbbef67w1tj5hy67",
        "enabled": true,
        "kind": 0,
        "cron": "0 4 * * *",
        "server_time_zone": 8,
        "activated_at_utc": "2026-12-27T08:46:35.590051+00:00",
        "hotkey": "Ctrl + Alt + F8",
        "hotkey_type": 0,
        "target_task_id": null,
        "window_minutes": 360,
        "catch_up": true,
        "busy_policy": 0,
        "accounts": [],
        "run_mode": 0
      }
    ],
    "combat_team_id": null
  }
}
```

`document` 是计划文件的原始内容：字段名为下划线形式，枚举为数字。修改计划时以它为基础。

### GET /plans/{planId}/preview

预测为账号运行一次计划时哪些任务会执行、哪些会跳过，不会实际运行。

操作 ID `plans.preview` · 不公开，没有 MCP 工具 · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `planId` | 路径 | 字符串 | 是 | 计划 ID，取自 plans.list |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /plans/pln_q8x7nenty5j5ze13/preview
```

响应：`200 OK`，[PlanPreview](#planpreview)

```json
{
  "accountName": "大号",
  "notices": [],
  "executeCount": 1,
  "skipCount": 0,
  "tasks": [
    {
      "taskAddress": "pln_q8x7nenty5j5ze13/tsk_ajc5wx8j8ca9cafp/tsk_jd3yg7dd2wf9r869",
      "name": "自动伐木",
      "taskType": "solo.auto_wood",
      "outcome": "execute",
      "nextEligibleAt": null
    }
  ]
}
```

只是预测，不会运行；实际运行到各任务时会重新判断。

### PATCH /plans/{planId}/triggers/{triggerId}

启用或停用计划的一个定时或快捷键触发器。

操作 ID `plans.updateTrigger` · 不公开，没有 MCP 工具 · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `planId` | 路径 | 字符串 | 是 | 计划 ID |
| `triggerId` | 路径 | 字符串 | 是 | 触发器 ID，取自 plans.get |
| `enabled` | 请求体 | 布尔 | 是 | 是否启用 |
| `confirmed` | 请求体 | 布尔 | 否 | 触发器会停止正在运行的任务时，确认后传 true；默认 `false` |

请求：

```http
PATCH /plans/pln_q8x7nenty5j5ze13/triggers/trg_fbbef67w1tj5hy67
```

请求体：

```json
{"enabled": false}
```

响应：`200 OK`，[PlanDetail](#plandetail)

```json
{
  "id": "pln_q8x7nenty5j5ze13",
  "name": "每日采集",
  "revision": 2,
  "triggers": [{"id": "trg_fbbef67w1tj5hy67", "text": "每天 04:00", "kind": "schedule", "enabled": false}],
  "document": {
    "id": "pln_q8x7nenty5j5ze13",
    "schema_version": 6,
    "revision": 2,
    "name": "每日采集",
    "description": "每天早上跑一遍",
    "purpose": 0,
    "root_task": {
      "id": "tsk_ajc5wx8j8ca9cafp",
      "name": "每日采集",
      "task_type": "group",
      "path": null,
      "is_enabled": true,
      "parameters": {},
      "settings": {},
      "children": [
        {
          "id": "tsk_jd3yg7dd2wf9r869",
          "name": "自动伐木",
          "task_type": "solo.auto_wood",
          "path": null,
          "is_enabled": true,
          "parameters": {},
          "settings": {},
          "children": [],
          "policy": {
            "timeout_seconds": null,
            "failure_behavior": null,
            "max_retries": null,
            "retry_delay_seconds": null
          },
          "source": null
        }
      ],
      "policy": {"timeout_seconds": null, "failure_behavior": null, "max_retries": null, "retry_delay_seconds": null},
      "source": null
    },
    "triggers": [
      {
        "id": "trg_fbbef67w1tj5hy67",
        "enabled": false,
        "kind": 0,
        "cron": "0 4 * * *",
        "server_time_zone": 8,
        "activated_at_utc": "2026-12-27T08:46:35.590051+00:00",
        "hotkey": "Ctrl + Alt + F8",
        "hotkey_type": 0,
        "target_task_id": null,
        "window_minutes": 360,
        "catch_up": true,
        "busy_policy": 0,
        "accounts": [],
        "run_mode": 0
      }
    ],
    "combat_team_id": null
  }
}
```

启用“停止当前任务”类触发器时返回 `needs_confirm`，带 `confirmed: true` 重试。

### GET /plan-triggers

列出全部计划的定时和快捷键触发器：为谁运行，下次什么时候运行，上次是否按时运行。

操作 ID `plans.listTriggers` · 不公开，没有 MCP 工具 · 权限：查看

请求：

```http
GET /plan-triggers
```

响应：`200 OK`，[PlanTriggerStatus](#plantriggerstatus) 数组

```json
[
  {
    "planId": "pln_q8x7nenty5j5ze13",
    "planName": "每日采集",
    "triggerId": "trg_3h8d1mz0q5c7w2xa",
    "text": "每天 08:00",
    "kind": "schedule",
    "enabled": true,
    "accounts": ["acc_main", "acc_sub"],
    "runMode": "parallel",
    "nextAt": "2026-12-28T08:00:00+08:00",
    "lastOutcome": "submitted",
    "lastRunId": "run_20261227-080001-c3d4",
    "lastRunStatus": "succeeded",
    "lastMessage": "执行完成。"
  }
]
```

- `accounts` 为空时，定时为账号列表中的第一个账号运行，快捷键为眼前的游戏所属的账号运行。
- `lastRunId` 是最近一次提交的运行；为多个账号运行时是其中一个。

### POST /plans

新建任务计划；最简单的做法是读取一个相近的计划，修改后提交。

操作 ID `plans.create` · 不公开，没有 MCP 工具 · 权限：修改计划和设置

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `document` | 请求体 | JSON 对象 | 是 | 计划内容，格式与 plans.get 返回的 document 相同；计划 ID 和修订号由软件生成，不能包含 Shell 任务 |

请求：

```http
POST /plans
```

请求体：

```json
{
  "document": {
    "name": "新计划",
    "root_task": {
      "id": "tsk_root0000000000a",
      "name": "新计划",
      "task_type": "group",
      "children": [
        {
          "id": "tsk_wood0000000000b",
          "name": "自动伐木",
          "task_type": "solo.auto_wood",
          "parameters": {"wood_round_num": 10}
        }
      ]
    }
  }
}
```

响应：`200 OK`，[PlanDetail](#plandetail)

```json
{
  "id": "pln_q8x7nenty5j5ze13",
  "name": "新计划",
  "revision": 1,
  "triggers": [],
  "document": {
    "id": "pln_q8x7nenty5j5ze13",
    "schema_version": 6,
    "revision": 1,
    "name": "新计划",
    "description": null,
    "purpose": 0,
    "root_task": {
      "id": "tsk_root0000000000a",
      "name": "新计划",
      "task_type": "group",
      "path": null,
      "is_enabled": true,
      "parameters": {},
      "settings": {},
      "children": [
        {
          "id": "tsk_wood0000000000b",
          "name": "自动伐木",
          "task_type": "solo.auto_wood",
          "path": null,
          "is_enabled": true,
          "parameters": {"wood_round_num": 10},
          "settings": {},
          "children": [],
          "policy": {
            "timeout_seconds": null,
            "failure_behavior": null,
            "max_retries": null,
            "retry_delay_seconds": null
          },
          "source": null
        }
      ],
      "policy": {"timeout_seconds": null, "failure_behavior": null, "max_retries": null, "retry_delay_seconds": null},
      "source": null
    },
    "triggers": [],
    "combat_team_id": null
  }
}
```

- 计划 ID、修订号由软件生成；任务 `id` 由调用方填写，在计划内不能重复。
- 任务类型和参数最简单的取得方法，是读取一个已有计划的 `document`。
- 含有 Shell 任务时返回 `forbidden`。

### PUT /plans/{planId}

用完整内容替换一个任务计划。

操作 ID `plans.update` · 不公开，没有 MCP 工具 · 权限：修改计划和设置

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `planId` | 路径 | 字符串 | 是 | 计划 ID |
| `document` | 请求体 | JSON 对象 | 是 | 修改后的完整计划，修订号必须是读取时的修订号；不能新增或修改 Shell 任务 |

请求：

```http
PUT /plans/pln_q8x7nenty5j5ze13
```

请求体：

```json
{
  "document": {
    "id": "pln_q8x7nenty5j5ze13",
    "schema_version": 6,
    "revision": 1,
    "name": "每日采集（新）",
    "description": "每天早上跑一遍",
    "purpose": 0,
    "root_task": {
      "id": "tsk_ajc5wx8j8ca9cafp",
      "name": "每日采集",
      "task_type": "group",
      "path": null,
      "is_enabled": true,
      "parameters": {},
      "settings": {},
      "children": [
        {
          "id": "tsk_jd3yg7dd2wf9r869",
          "name": "自动伐木",
          "task_type": "solo.auto_wood",
          "path": null,
          "is_enabled": true,
          "parameters": {},
          "settings": {},
          "children": [],
          "policy": {
            "timeout_seconds": null,
            "failure_behavior": null,
            "max_retries": null,
            "retry_delay_seconds": null
          },
          "source": null
        }
      ],
      "policy": {"timeout_seconds": null, "failure_behavior": null, "max_retries": null, "retry_delay_seconds": null},
      "source": null
    },
    "triggers": [
      {
        "id": "trg_fbbef67w1tj5hy67",
        "enabled": true,
        "kind": 0,
        "cron": "0 4 * * *",
        "server_time_zone": 8,
        "activated_at_utc": "2026-12-27T08:46:35.590051+00:00",
        "hotkey": "Ctrl + Alt + F8",
        "hotkey_type": 0,
        "target_task_id": null,
        "window_minutes": 360,
        "catch_up": true,
        "busy_policy": 0,
        "accounts": [],
        "run_mode": 0
      }
    ],
    "combat_team_id": null
  }
}
```

响应：`200 OK`，[PlanDetail](#plandetail)

```json
{
  "id": "pln_q8x7nenty5j5ze13",
  "name": "每日采集（新）",
  "revision": 2,
  "triggers": [{"id": "trg_fbbef67w1tj5hy67", "text": "每天 04:00", "kind": "schedule", "enabled": true}],
  "document": {
    "id": "pln_q8x7nenty5j5ze13",
    "schema_version": 6,
    "revision": 2,
    "name": "每日采集（新）",
    "description": "每天早上跑一遍",
    "purpose": 0,
    "root_task": {
      "id": "tsk_ajc5wx8j8ca9cafp",
      "name": "每日采集",
      "task_type": "group",
      "path": null,
      "is_enabled": true,
      "parameters": {},
      "settings": {},
      "children": [
        {
          "id": "tsk_jd3yg7dd2wf9r869",
          "name": "自动伐木",
          "task_type": "solo.auto_wood",
          "path": null,
          "is_enabled": true,
          "parameters": {},
          "settings": {},
          "children": [],
          "policy": {
            "timeout_seconds": null,
            "failure_behavior": null,
            "max_retries": null,
            "retry_delay_seconds": null
          },
          "source": null
        }
      ],
      "policy": {"timeout_seconds": null, "failure_behavior": null, "max_retries": null, "retry_delay_seconds": null},
      "source": null
    },
    "triggers": [
      {
        "id": "trg_fbbef67w1tj5hy67",
        "enabled": true,
        "kind": 0,
        "cron": "0 4 * * *",
        "server_time_zone": 8,
        "activated_at_utc": "2026-12-27T08:46:35.590051+00:00",
        "hotkey": "Ctrl + Alt + F8",
        "hotkey_type": 0,
        "target_task_id": null,
        "window_minutes": 360,
        "catch_up": true,
        "busy_policy": 0,
        "accounts": [],
        "run_mode": 0
      }
    ],
    "combat_team_id": null
  }
}
```

- `document` 是完整内容，没有写的部分会被清除。
- `document.revision` 必须是读取时的修订号，不符时返回 `revision_conflict`，请重新读取。
- 已有的 Shell 任务必须原样保留，新增或修改时返回 `forbidden`。

### DELETE /plans/{planId}

删除一个任务计划，保留执行记录；仍被其他计划引用时拒绝。

操作 ID `plans.delete` · 不公开，没有 MCP 工具 · 权限：修改计划和设置

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `planId` | 路径 | 字符串 | 是 | 计划 ID |
| `revision` | 查询 | 整数 | 是 | 读取时的修订号 |

请求：

```http
DELETE /plans/pln_q8x7nenty5j5ze13?revision=2
```

响应：`204 No Content`，没有内容。

修订号不符时返回 `revision_conflict`；仍被其他计划引用时返回 `invalid_argument`。

### GET /task-types

列出可以放进计划的任务类型，包括各独立任务、路线、JS 脚本和键鼠脚本。

操作 ID `taskTypes.list` · 不公开，没有 MCP 工具 · 权限：查看

请求：

```http
GET /task-types
```

响应：`200 OK`，[TaskType](#tasktype) 数组

```json
[
  {
    "taskType": "pathing",
    "name": "地图追踪",
    "description": "运行一条地图追踪路线。",
    "group": "",
    "requiresPath": true
  },
  {
    "taskType": "solo.auto_ley_line_outcrop",
    "name": "自动地脉花",
    "description": "自动刷取地脉花。",
    "group": "树脂与战斗",
    "requiresPath": false
  }
]
```

`requiresPath` 为 `true` 的类型需要选择脚本。Shell 任务可以执行任意命令，不会列出。

### GET /task-types/{taskType}

取得一种任务的参数和共享设置说明，包括中文名、默认值和可选内容。

操作 ID `taskTypes.get` · 不公开，没有 MCP 工具 · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `taskType` | 路径 | 字符串 | 是 | 任务类型，取自 taskTypes.list |

请求：

```http
GET /task-types/solo.auto_ley_line_outcrop
```

响应：`200 OK`，[TaskTypeDetail](#tasktypedetail)

```json
{
  "type": {
    "taskType": "solo.auto_ley_line_outcrop",
    "name": "自动地脉花",
    "description": "自动刷取地脉花。",
    "group": "树脂与战斗",
    "requiresPath": false
  },
  "parameterSchema": {
    "properties": {
      "country": {
        "type": ["string", "null"],
        "title": "国家",
        "description": "选择任务前往的国家。",
        "x-choices": ["蒙德", "璃月", "稻妻", "须弥", "枫丹", "纳塔", "挪德卡莱", "至冬"]
      },
      "timeout": {
        "type": "integer",
        "title": "战斗超时（秒）",
        "description": "单次战斗超过这个时间后结束本次战斗。"
      }
    },
    "additionalProperties": false,
    "type": "object"
  },
  "defaultParameters": {"country": "蒙德", "timeout": 120},
  "settings": [
    {
      "key": "party.party_name",
      "category": "队伍",
      "name": "队伍名称",
      "description": "",
      "schema": {"type": "string"},
      "default": "",
      "choices": [],
      "unit": null,
      "advanced": false,
      "visibleWhen": []
    }
  ]
}
```

示例省略了部分参数和设置。

- `parameterSchema` 是 JSON Schema，`x-choices` 为可选内容，`x-advanced` 为 `true` 的参数通常不需要修改。
- `settings` 是可以在分组、计划中统一填写的设置，写在任务的 `settings` 中。

### POST /plan-tasks

按任务类型或脚本生成一个计划任务并返回，不会保存；放进计划内容的 children 后用 plans.create 或 plans.update 保存。

操作 ID `plans.createTask` · 不公开，没有 MCP 工具 · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `taskType` | 请求体 | 字符串 | 是 | 任务类型，取自 taskTypes.list；group 表示空的分组 |
| `name` | 请求体 | 字符串 | 否 | 任务名称；不填则使用脚本或任务类型的名称 |
| `path` | 请求体 | 字符串 | 否 | 脚本或目录的路径，取自 scripts.list；不需要脚本的任务不填 |
| `parameters` | 请求体 | JSON 对象 | 否 | 与默认值不同的任务参数，见 taskTypes.get |
| `settings` | 请求体 | JSON 对象 | 否 | 要单独设置的共享设置，键为设置项 ID，见 taskTypes.get |
| `directoryMode` | 请求体 | JSON | 否 | 选择目录时的添加方式：reference 每次运行前重新读取目录，structured 按子目录展开成分组，flat 全部展开到同一个分组；默认 `"reference"` |

请求：

```http
POST /plan-tasks
```

请求体：

```json
{
  "taskType": "solo.auto_ley_line_outcrop",
  "name": "璃月地脉花",
  "parameters": {"country": "璃月"}
}
```

响应：`200 OK`

```json
{
  "id": "tsk_9g6v0gsdrd7k1rvw",
  "name": "璃月地脉花",
  "task_type": "solo.auto_ley_line_outcrop",
  "path": null,
  "is_enabled": true,
  "parameters": {"country": "璃月"},
  "settings": {},
  "children": [],
  "policy": {
    "timeout_seconds": null,
    "failure_behavior": null,
    "max_retries": null,
    "retry_delay_seconds": null
  },
  "source": null
}
```

只生成任务，不会保存。把它放进计划的 `root_task.children`，再用 `POST /plans` 或 `PUT /plans/{planId}` 保存。

- `taskType` 填 `group` 时得到空分组。
- 没有写的参数在运行时使用默认值。

### POST /runs

为一个或多个账号运行一个已保存的任务计划，返回每个账号的运行 ID；游戏没有打开时自动打开，已有任务时排队等待。

操作 ID `runs.start` · MCP 工具 `runs_start` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `planId` | 请求体 | 字符串 | 是 | 计划 ID，取自 plans.list |
| `targetTaskId` | 请求体 | 字符串 | 否 | 只运行计划中的这个任务或分组 |
| `startTaskAddress` | 请求体 | 字符串 | 否 | 从计划中的这个任务开始运行 |
| `allowDuplicate` | 请求体 | 布尔 | 否 | 账号还没有跑完同一计划时是否继续排队，默认拒绝 |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |
| `accounts` | 请求体 | 字符串 数组 | 否 | 为多个账号运行时使用，填写账号的名称、UID 或 ID，按运行顺序排列；填写后忽略 account |
| `mode` | 请求体 | [AccountRunMode](#accountrunmode) | 否 | 多个账号的先后关系：parallel 同时运行，同一个地方的仍依次运行；sequential 一次只运行一个账号；默认 `parallel` |

请求：

```http
POST /runs
```

请求体：

```json
{"planId": "pln_q8x7nenty5j5ze13", "accounts": ["大号", "小号"], "mode": "parallel"}
```

响应：`202 Accepted`，[RunsStarted](#runsstarted)

```json
{
  "runs": [
    {"accountId": "acc_main", "runId": "run_20261227-203000-ab12"},
    {"accountId": "acc_sub", "runId": "run_20261227-203000-cd34"}
  ]
}
```

- 只为一个账号运行时用 `account`，返回的 `runs` 中也只有一项。
- 同一个地方的运行依次排队，成功只表示已经排队。
- 其中任何一个账号还没有跑完同一计划时返回 `busy`，全部都不开始；`details.runId` 是正在进行的运行。
- 需要登录或换账号时不会弹窗，等待和跳过的规则见[设计文档](../design/account-first.md#5-运行与调度)。

### GET /runs

列出全部账号的计划运行，最近提交的在前。

操作 ID `runs.list` · MCP 工具 `runs_list` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `active` | 查询 | 布尔 | 否 | true 只返回没有结束的，false 只返回已结束的，不填则全部返回 |
| `limit` | 查询 | 整数 | 否 | 最多返回多少条，默认 20，上限 100 |
| `before` | 查询 | 字符串 | 否 | 只返回比这个运行 ID 更早的运行，用于翻页 |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，只返回它的运行；不填则返回全部账号的 |

请求：

```http
GET /runs?active=true&limit=20
```

响应：`200 OK`，[Run](#run) 数组

```json
[
  {
    "runId": "run_20261227-203000-ab12",
    "planId": "pln_q8x7nenty5j5ze13",
    "planName": "每日采集",
    "source": "external",
    "status": "running",
    "message": "正在执行“自动伐木”（第 1/1 次）。",
    "currentTaskAddress": "pln_q8x7nenty5j5ze13/tsk_ajc5wx8j8ca9cafp/tsk_jd3yg7dd2wf9r869",
    "progress": {"taskName": "自动伐木", "taskType": "solo.auto_wood", "index": 1, "total": 1},
    "accountId": "acc_main",
    "submittedAt": "2026-12-27T20:30:00+08:00",
    "startedAt": "2026-12-27T20:30:01+08:00",
    "finishedAt": null,
    "results": null
  }
]
```

列表不返回各任务的结果，`results` 固定为 `null`。翻页时把最后一条的 `runId` 传给 `before`。

### GET /runs/{runId}

取得一次计划运行的状态和各任务的结果。

操作 ID `runs.get` · MCP 工具 `runs_get` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `runId` | 路径 | 字符串 | 是 | 运行 ID |

请求：

```http
GET /runs/run_20261227-203000-ab12
```

响应：`200 OK`，[Run](#run)

```json
{
  "runId": "run_20261227-203000-ab12",
  "planId": "pln_q8x7nenty5j5ze13",
  "planName": "每日采集",
  "source": "external",
  "status": "succeeded",
  "message": "执行完成。",
  "currentTaskAddress": "pln_q8x7nenty5j5ze13/tsk_ajc5wx8j8ca9cafp/tsk_jd3yg7dd2wf9r869",
  "progress": null,
  "accountId": "acc_main",
  "submittedAt": "2026-12-27T20:30:00+08:00",
  "startedAt": "2026-12-27T20:30:01+08:00",
  "finishedAt": "2026-12-27T20:52:10+08:00",
  "results": [
    {
      "taskAddress": "pln_q8x7nenty5j5ze13/tsk_ajc5wx8j8ca9cafp/tsk_jd3yg7dd2wf9r869",
      "taskName": "自动伐木",
      "taskType": "solo.auto_wood",
      "attempt": 1,
      "status": "succeeded",
      "message": "执行完成。",
      "startedAt": "2026-12-27T20:30:01+08:00",
      "finishedAt": "2026-12-27T20:52:10+08:00",
      "gains": [{"name": "竹节", "count": 60}],
      "highlights": [{"label": "伐木轮数", "value": 10}],
      "data": null
    }
  ]
}
```

- `status` 为 `queued`、`running`、`cancelling` 时表示还没结束。
- `progress` 只有正在执行的运行才有。
- `gains` 和 `highlights` 与软件的执行记录显示的一致，没有时为空数组。

### POST /runs/{runId}/cancel

取消一次计划运行，不等待它退出。

操作 ID `runs.cancel` · MCP 工具 `runs_cancel` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `runId` | 路径 | 字符串 | 是 | 运行 ID |

请求：

```http
POST /runs/run_20261227-203000-ab12/cancel
```

响应：`202 Accepted`，没有内容。

不等待退出，之后用 `GET /runs/{runId}` 查看。

## 独立任务

### GET /solo-tasks

列出自动秘境、自动伐木等可以单独运行的任务。

操作 ID `soloTasks.list` · MCP 工具 `solo_tasks_list` · 权限：查看

请求：

```http
GET /solo-tasks
```

响应：`200 OK`，[SoloTask](#solotask) 数组

```json
[{"taskId": "auto_wood", "name": "自动伐木", "description": "自动循环伐木", "group": "日常"}]
```

### GET /solo-tasks/{taskId}

取得一个独立任务的参数说明，以及按账号当前设置生成的参数；在桌面分身或云原神里玩的账号，打开游戏后才有生成的参数。

操作 ID `soloTasks.get` · MCP 工具 `solo_tasks_get` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `taskId` | 路径 | 字符串 | 是 | 任务标识，取自 soloTasks.list |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /solo-tasks/auto_wood
```

响应：`200 OK`，[SoloTaskDetail](#solotaskdetail)

```json
{
  "taskId": "auto_wood",
  "name": "自动伐木",
  "description": "自动循环伐木",
  "group": "日常",
  "parameterSchema": {
    "properties": {
      "wood_round_num": {"type": "integer", "title": "伐木循环次数"},
      "wood_daily_max_count": {"type": "integer", "title": "每日伐木上限"}
    },
    "additionalProperties": false,
    "type": "object"
  },
  "currentParameters": {"wood_round_num": 0, "wood_daily_max_count": 2000},
  "requiredInput": null
}
```

- `parameterSchema` 带有中文名、说明和可选内容，写法见 [`GET /task-types/{taskType}`](#get-task-typestasktype)。
- `requiredInput` 有值时，说明启动前还缺内容，例如没有选择战斗策略。

### POST /solo-runs

启动一个独立任务，没有写的参数使用账号的当前设置；游戏没有打开时先打开，等到能够操作才返回；已有任务在运行时返回 busy。

操作 ID `soloRuns.start` · MCP 工具 `solo_runs_start` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `taskId` | 请求体 | 字符串 | 是 | 任务标识，取自 soloTasks.list |
| `parameters` | 请求体 | JSON 对象 | 否 | 任务参数，没有写的使用账号的当前设置；字段见 soloTasks.get |
| `runId` | 请求体 | GUID | 否 | 自己生成的运行 ID（GUID），重复提交时不会重复启动 |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /solo-runs
```

请求体：

```json
{"taskId": "auto_wood", "parameters": {"wood_round_num": 10}, "runId": "3f0c9a52-6f0e-4b43-9d0e-7a7e3c1c2b10"}
```

响应：`202 Accepted`，[SoloRun](#solorun)

```json
{
  "runId": "3f0c9a52-6f0e-4b43-9d0e-7a7e3c1c2b10",
  "taskId": "auto_wood",
  "taskName": "自动伐木",
  "status": "starting",
  "startedAt": "2026-12-27T20:30:00+08:00",
  "finishedAt": null,
  "message": null,
  "result": null
}
```

- 没有写的参数使用账号的当前设置。
- 游戏没有打开时先打开，等到能够操作才返回，可能需要几分钟；需要用户登录时会更久。
- 独立任务不排队，已有任务时返回 `busy`；缺少内容时返回 `needs_input`。
- 自己生成 `runId` 时，任务运行期间重复提交不会重复启动。

### GET /solo-runs

列出账号正在运行和最近结束的独立任务，包括从软件界面启动的，最近开始的在前；关闭桌面分身、云原神或重启软件后不再保留。

操作 ID `soloRuns.list` · MCP 工具 `solo_runs_list` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /solo-runs
```

响应：`200 OK`，[SoloRun](#solorun) 数组

```json
[
  {
    "runId": "3f0c9a52-6f0e-4b43-9d0e-7a7e3c1c2b10",
    "taskId": "auto_wood",
    "taskName": "自动伐木",
    "status": "running",
    "startedAt": "2026-12-27T20:30:00+08:00",
    "finishedAt": null,
    "message": null,
    "result": null
  }
]
```

包括从软件界面启动的独立任务。只保留最近 20 次，关闭桌面分身、云原神或重启软件后清空。游戏没有打开时返回 `runtime_not_running`。

### GET /solo-runs/{runId}

查询一次独立任务运行的状态和结果；关闭桌面分身、云原神或重启软件后不再保留。

操作 ID `soloRuns.get` · MCP 工具 `solo_runs_get` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `runId` | 路径 | GUID | 是 | 运行 ID |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /solo-runs/3f0c9a52-6f0e-4b43-9d0e-7a7e3c1c2b10
```

响应：`200 OK`，[SoloRun](#solorun)

```json
{
  "runId": "3f0c9a52-6f0e-4b43-9d0e-7a7e3c1c2b10",
  "taskId": "auto_wood",
  "taskName": "自动伐木",
  "status": "completed",
  "startedAt": "2026-12-27T20:30:00+08:00",
  "finishedAt": "2026-12-27T20:52:10+08:00",
  "message": null,
  "result": {"kind": "succeeded", "message": "伐木完成", "reasonCode": null, "data": null}
}
```

`status` 为 `completed` 只表示执行完毕，任务是否成功看 `result.kind`。只保留最近 20 次，关闭桌面分身、云原神或重启软件后清空。

### POST /solo-runs/{runId}/stop

停止一次独立任务运行，不等待它退出。

操作 ID `soloRuns.stop` · MCP 工具 `solo_runs_stop` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `runId` | 路径 | GUID | 是 | 运行 ID |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /solo-runs/3f0c9a52-6f0e-4b43-9d0e-7a7e3c1c2b10/stop
```

响应：`202 Accepted`，没有内容。

## 脚本与仓库

### GET /repositories

列出脚本仓库，以及是否正在同步。

操作 ID `repositories.list` · 不公开，没有 MCP 工具 · 权限：查看

请求：

```http
GET /repositories
```

响应：`200 OK`，[Repository](#repository) 数组

```json
[
  {
    "id": "official",
    "name": "官方仓库",
    "isOfficial": true,
    "canSync": true,
    "isSyncing": false,
    "lastError": null
  }
]
```

`isSyncing` 和 `lastError` 只反映经本接口发起的同步。

### POST /repositories/{id}/sync

从网络同步一个脚本仓库；立即返回，用 repositories.list 查看是否完成。

操作 ID `repositories.sync` · 不公开，没有 MCP 工具 · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `id` | 路径 | 字符串 | 是 | 仓库 ID，取自 repositories.list |

请求：

```http
POST /repositories/official/sync
```

响应：`202 Accepted`，没有内容。

正在同步时重复调用不会再次开始。

### GET /scripts

浏览或搜索路线、JS 脚本和键鼠脚本。

操作 ID `scripts.list` · MCP 工具 `scripts_list` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `type` | 查询 | [ScriptType](#scripttype) | 是 | 脚本种类 |
| `path` | 查询 | 字符串 | 否 | 要浏览的目录，取自上一次结果的 path；不填则从最上层开始 |
| `q` | 查询 | 字符串 | 否 | 搜索文字；填写后在该目录及其下级中搜索 |
| `limit` | 查询 | 整数 | 否 | 最多返回多少条，默认 200 |

请求：

```http
GET /scripts?type=pathing&path=official/地方特产
```

响应：`200 OK`，[Script](#script) 数组

```json
[
  {
    "path": "official/地方特产/蒙德",
    "name": "蒙德",
    "isDirectory": true,
    "description": "",
    "version": "",
    "authors": [],
    "tags": []
  }
]
```

- 不填 `q` 时只返回 `path` 的下一级；填写后在 `path` 之下全部搜索。
- 路径的第一段是仓库 ID，不要自己拼接，使用上一次结果中的 `path`。

### GET /scripts/detail

取得一个脚本的说明；JS 脚本还包括 README 和可以填写的设置项。

操作 ID `scripts.get` · MCP 工具 `scripts_get` · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `type` | 查询 | [ScriptType](#scripttype) | 是 | 脚本种类 |
| `path` | 查询 | 字符串 | 是 | 脚本或目录的路径，取自 scripts.list |

请求：

```http
GET /scripts/detail?type=javascript&path=official/AutoHoeingOneDragon
```

响应：`200 OK`，[ScriptDetail](#scriptdetail)

```json
{
  "script": {
    "path": "official/AutoHoeingOneDragon",
    "name": "锄地一条龙",
    "isDirectory": false,
    "description": "按顺序运行锄地路线",
    "version": "1.2.0",
    "authors": ["示例作者"],
    "tags": []
  },
  "readme": "# 锄地一条龙\n\n使用说明……",
  "settings": [
    {
      "name": "partyName",
      "type": "input-text",
      "label": "队伍名称",
      "options": null,
      "cascadeOptions": null,
      "default": ""
    }
  ],
  "settingsError": null,
  "hasSettingsPage": false
}
```

运行 JS 脚本时，把填写的内容放进 `parameters.settings`，键为设置项的 `name`。

### POST /script-runs

为账号直接运行一个脚本或一个路线目录，返回运行 ID；游戏没有打开时自动打开，已有任务时排队，之后用 runs.get 查看进度。

操作 ID `scripts.run` · MCP 工具 `scripts_run` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `type` | 请求体 | [ScriptType](#scripttype) | 是 | 脚本种类 |
| `path` | 请求体 | 字符串 | 是 | 脚本或路线目录的路径，取自 scripts.list |
| `parameters` | 请求体 | JSON 对象 | 否 | 覆盖默认值的任务参数，通常不需要填写；JS 脚本的设置项写在 settings 中，见 scripts.get |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /script-runs
```

请求体：

```json
{"type": "pathing", "path": "official/地方特产/蒙德/小灯草"}
```

响应：`202 Accepted`，[RunStarted](#runstarted)

```json
{"runId": "run_20261227-203000-ab12"}
```

目录中的路线会按顺序全部运行。返回的 `runId` 用 `GET /runs/{runId}` 查询。

## 设置与战斗队伍

### GET /settings

列出可以读取和修改的设置分类。

操作 ID `settings.list` · 不公开，没有 MCP 工具 · 权限：查看

请求：

```http
GET /settings
```

响应：`200 OK`，[SettingsSection](#settingssection) 数组

```json
[
  {"id": "auto_pick", "name": "自动拾取"},
  {"id": "auto_skip", "name": "自动剧情"},
  {"id": "quick_teleport", "name": "快速传送"},
  {"id": "auto_fishing", "name": "钓鱼"},
  {"id": "auto_eat", "name": "自动吃药"},
  {"id": "map_mask", "name": "地图遮罩"},
  {"id": "skill_cd", "name": "技能冷却提示"},
  {"id": "auto_fight", "name": "自动战斗"},
  {"id": "auto_domain", "name": "自动秘境"},
  {"id": "auto_boss", "name": "自动首领讨伐"},
  {"id": "auto_stygian_onslaught", "name": "自动幽境危战"},
  {"id": "auto_ley_line", "name": "自动地脉花"},
  {"id": "auto_genius_invokation", "name": "自动七圣召唤"},
  {"id": "auto_wood", "name": "自动伐木"},
  {"id": "auto_cook", "name": "自动烹饪"},
  {"id": "auto_music_game", "name": "自动音游"},
  {"id": "macro", "name": "辅助操控"},
  {"id": "teleport", "name": "传送"}
]
```

通知密钥、网络、外部访问等分类不开放。

### GET /settings/{section}

读取账号在一个分类中的全部设置。

操作 ID `settings.get` · 不公开，没有 MCP 工具 · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `section` | 路径 | 字符串 | 是 | 分类 ID，取自 settings.list |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /settings/quick_teleport
```

响应：`200 OK`

```json
{"enabled": false, "teleportListClickDelay": 200, "waitTeleportPanelDelay": 50, "hotkeyTpEnabled": false}
```

字段与软件保存的账号设置中该分类的内容一致，各字段的含义见 [`GET /settings/{section}/schema`](#get-settingssectionschema)。

### GET /settings/{section}/schema

取得一个分类的全部设置说明，格式为 JSON Schema，包括类型、默认值、可选内容，以及软件设置页上的名称和说明。

操作 ID `settings.describe` · 不公开，没有 MCP 工具 · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `section` | 路径 | 字符串 | 是 | 分类 ID，取自 settings.list |

请求：

```http
GET /settings/quick_teleport/schema
```

响应：`200 OK`

```json
{
  "type": "object",
  "properties": {
    "enabled": {
      "type": "boolean",
      "default": false,
      "title": "快速传送",
      "description": "在大地图上点击传送点（或列表中有传送点）时，自动点击传送"
    },
    "teleportListClickDelay": {
      "type": "integer",
      "default": 200,
      "title": "点击候选列表传送点的间隔时间（毫秒）",
      "description": "普通用户请不要修改此配置，需要根据文字识别耗时配置，太低会导致点击失败",
      "x-group": "快速传送"
    },
    "waitTeleportPanelDelay": {
      "type": "integer",
      "default": 50,
      "title": "等待右侧传送弹出界面的时间（毫秒）",
      "description": "普通用户请不要修改此配置，不建议低于80ms，太低会导致传送按钮识别不到",
      "x-group": "快速传送"
    },
    "hotkeyTpEnabled": {
      "type": "boolean",
      "default": false,
      "title": "启用快捷键传送",
      "x-group": "快速传送"
    }
  }
}
```

除标准的 JSON Schema 内容外，还有：

| 名称 | 说明 |
| --- | --- |
| `title`、`description` | 软件设置页上的名称和说明。没有出现在设置页上的设置没有 `title` |
| `x-group` | 所在的卡片 |
| `x-choices`、`x-choice-labels` | 文字类设置的可选内容和逐项对应的展示文字 |
| `x-enum-labels` | 与 `enum` 逐项对应的展示文字 |

### PATCH /settings/{section}

修改账号在一个分类中的若干设置，立即生效，返回修改后的全部设置；每个账号各有一份设置。

操作 ID `settings.update` · 不公开，没有 MCP 工具 · 权限：修改计划和设置

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `section` | 路径 | 字符串 | 是 | 分类 ID，取自 settings.list |
| `values` | 请求体 | JSON 对象 | 是 | 只写要修改的设置，名称与 settings.get 返回的一致；含有下级设置的项目也只写要修改的下级设置 |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
PATCH /settings/quick_teleport
```

请求体：

```json
{"values": {"teleportListClickDelay": 300}}
```

响应：`200 OK`

```json
{"enabled": false, "teleportListClickDelay": 300, "waitTeleportPanelDelay": 50, "hotkeyTpEnabled": false}
```

只写要修改的设置，含有下级设置的项目也是如此，没有写的保持不变。有一项名称或类型不正确时全部不修改，返回 `invalid_argument`。

### GET /combat-teams

取得账号的全部战斗队伍和默认队伍。

操作 ID `combatTeams.get` · 不公开，没有 MCP 工具 · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /combat-teams
```

响应：`200 OK`

```json
{
  "schema_version": 1,
  "revision": 0,
  "default_team_id": "cbt_kvabtsrsrgnxg4zr",
  "teams": [
    {
      "id": "cbt_kvabtsrsrgnxg4zr",
      "name": "默认队伍",
      "setup": {
        "party_name": "",
        "strategy": "根据队伍自动选择",
        "action_scheduler_by_cd": "",
        "guardian_avatar": "",
        "guardian_avatar_hold": false,
        "guardian_combat_skip": false,
        "guardian_burst_enabled": false
      }
    }
  ]
}
```

字段名为下划线形式，与软件保存的文件一致。

### PUT /combat-teams

用完整内容替换账号的全部战斗队伍；仍在使用的队伍不能移除。

操作 ID `combatTeams.update` · 不公开，没有 MCP 工具 · 权限：修改计划和设置

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `document` | 请求体 | JSON 对象 | 是 | 修改后的全部战斗队伍，格式与 combatTeams.get 相同，修订号必须是读取时的修订号 |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
PUT /combat-teams
```

请求体：

```json
{
  "document": {
    "schema_version": 1,
    "revision": 0,
    "default_team_id": "cbt_kvabtsrsrgnxg4zr",
    "teams": [
      {
        "id": "cbt_kvabtsrsrgnxg4zr",
        "name": "默认队伍",
        "setup": {
          "party_name": "锄地队",
          "strategy": "根据队伍自动选择",
          "action_scheduler_by_cd": "",
          "guardian_avatar": "",
          "guardian_avatar_hold": false,
          "guardian_combat_skip": false,
          "guardian_burst_enabled": false
        }
      }
    ]
  }
}
```

响应：`200 OK`

```json
{
  "schema_version": 1,
  "revision": 1,
  "default_team_id": "cbt_kvabtsrsrgnxg4zr",
  "teams": [
    {
      "id": "cbt_kvabtsrsrgnxg4zr",
      "name": "默认队伍",
      "setup": {
        "party_name": "锄地队",
        "strategy": "根据队伍自动选择",
        "action_scheduler_by_cd": "",
        "guardian_avatar": "",
        "guardian_avatar_hold": false,
        "guardian_combat_skip": false,
        "guardian_burst_enabled": false
      }
    }
  ]
}
```

整体替换；`revision` 必须是读取时的修订号，不符时返回 `revision_conflict`。仍在使用的队伍不能移除。

## 按键宏

### GET /key-macros

列出按键宏。

操作 ID `keyMacros.list` · MCP 工具 `key_macros_list` · 权限：查看

请求：

```http
GET /key-macros
```

响应：`200 OK`，[KeyMacro](#keymacro) 数组

```json
[{"name": "重击取消", "enabled": true, "hotkey": "", "triggerMode": "once", "isRunning": false, "script": null}]
```

列表不返回脚本，`script` 固定为 `null`。

### GET /key-macros/{name}

取得一个按键宏，包括脚本。

操作 ID `keyMacros.get` · 不公开，没有 MCP 工具 · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `name` | 路径 | 字符串 | 是 | 宏名称，取自 keyMacros.list |

请求：

```http
GET /key-macros/重击取消
```

响应：`200 OK`，[KeyMacro](#keymacro)

```json
{
  "name": "重击取消",
  "enabled": true,
  "hotkey": "",
  "triggerMode": "once",
  "isRunning": false,
  "script": "mousedown(left)\nwait(0.35)\nmouseup(left)\nkeypress(space)"
}
```

### POST /key-macros

新建按键宏，不设置快捷键。

操作 ID `keyMacros.create` · 不公开，没有 MCP 工具 · 权限：修改计划和设置

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `name` | 请求体 | 字符串 | 是 | 名称，重名时自动加序号 |
| `script` | 请求体 | 字符串 | 是 | 宏脚本，写法见软件的按键宏页面 |
| `triggerMode` | 请求体 | [KeyMacroTriggerMode](#keymacrotriggermode) | 否 | 快捷键触发方式，默认单次 |

请求：

```http
POST /key-macros
```

请求体：

```json
{
  "name": "重击取消",
  "script": "mousedown(left)\nwait(0.35)\nmouseup(left)\nkeypress(space)",
  "triggerMode": "once"
}
```

响应：`200 OK`，[KeyMacro](#keymacro)

```json
{
  "name": "重击取消",
  "enabled": true,
  "hotkey": "",
  "triggerMode": "once",
  "isRunning": false,
  "script": "mousedown(left)\nwait(0.35)\nmouseup(left)\nkeypress(space)"
}
```

快捷键只能在软件中设置。

### PATCH /key-macros/{name}

修改按键宏的名称、脚本、触发方式或是否启用。

操作 ID `keyMacros.update` · 不公开，没有 MCP 工具 · 权限：修改计划和设置

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `name` | 路径 | 字符串 | 是 | 宏名称 |
| `newName` | 请求体 | 字符串 | 否 | 新名称 |
| `script` | 请求体 | 字符串 | 否 | 宏脚本 |
| `triggerMode` | 请求体 | [KeyMacroTriggerMode](#keymacrotriggermode) | 否 | 快捷键触发方式 |
| `enabled` | 请求体 | 布尔 | 否 | 是否启用快捷键 |

请求：

```http
PATCH /key-macros/重击取消
```

请求体：

```json
{"enabled": false}
```

响应：`200 OK`，[KeyMacro](#keymacro)

```json
{
  "name": "重击取消",
  "enabled": false,
  "hotkey": "",
  "triggerMode": "once",
  "isRunning": false,
  "script": "mousedown(left)\nwait(0.35)\nmouseup(left)\nkeypress(space)"
}
```

没有写的内容保持不变；`newName` 用于改名。

### DELETE /key-macros/{name}

删除按键宏，文件移到回收站。

操作 ID `keyMacros.delete` · 不公开，没有 MCP 工具 · 权限：修改计划和设置

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `name` | 路径 | 字符串 | 是 | 宏名称，取自 keyMacros.list |

请求：

```http
DELETE /key-macros/重击取消
```

响应：`204 No Content`，没有内容。

### POST /key-macros/{name}/run

把按键宏执行一遍，不论它的触发方式；要求游戏窗口在前台，用 activity.stop 中止。

操作 ID `keyMacros.run` · MCP 工具 `key_macros_run` · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `name` | 路径 | 字符串 | 是 | 宏名称，取自 keyMacros.list |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /key-macros/重击取消/run
```

响应：`202 Accepted`，没有内容。

要求游戏窗口在前台，否则返回 `operation_failed`。循环类的宏也只执行一遍。

## 自动演奏

### GET /music/scores

列出曲库目录中的曲谱。

操作 ID `music.listScores` · 不公开，没有 MCP 工具 · 权限：查看

请求：

```http
GET /music/scores
```

响应：`200 OK`，[MusicScore](#musicscore) 数组

```json
[{"path": "示例/风起地.mid", "name": "风起地", "author": "", "instrument": "风物之诗琴", "error": null}]
```

`error` 有值的曲谱不能播放。

### GET /music/playback

取得正在演奏的曲目和进度。

操作 ID `music.getPlayback` · 不公开，没有 MCP 工具 · 权限：查看

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 查询 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
GET /music/playback
```

响应：`200 OK`，[MusicPlayback](#musicplayback)

```json
{"state": "playing", "trackName": "风起地", "positionSeconds": 12.4, "durationSeconds": 96.0, "speed": 1.0}
```

### POST /music/play

从一首曲谱开始演奏，之后按播放方式继续演奏曲库中的其他曲谱；需要先在游戏中打开乐器。

操作 ID `music.play` · 不公开，没有 MCP 工具 · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `path` | 请求体 | 字符串 | 是 | 曲谱路径，取自 music.listScores |
| `mode` | 请求体 | [MusicPlaybackMode](#musicplaybackmode) | 否 | 播放方式：sequential 顺序、singleLoop 单曲循环、shuffle 随机；不填则使用软件设置 |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /music/play
```

请求体：

```json
{"path": "示例/风起地.mid", "mode": "sequential"}
```

响应：`202 Accepted`，没有内容。

需要先在游戏中打开乐器。已有任务时返回 `busy`。

### POST /music/pause

暂停演奏。

操作 ID `music.pause` · 不公开，没有 MCP 工具 · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /music/pause
```

响应：`204 No Content`，没有内容。

没有正在演奏的曲谱时返回 `operation_failed`，下面几个接口相同。

### POST /music/resume

继续演奏。

操作 ID `music.resume` · 不公开，没有 MCP 工具 · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /music/resume
```

响应：`204 No Content`，没有内容。

### POST /music/next

切换到下一首。

操作 ID `music.next` · 不公开，没有 MCP 工具 · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /music/next
```

响应：`204 No Content`，没有内容。

### POST /music/previous

切换到上一首。

操作 ID `music.previous` · 不公开，没有 MCP 工具 · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /music/previous
```

响应：`204 No Content`，没有内容。

### POST /music/stop

停止演奏。

操作 ID `music.stop` · 不公开，没有 MCP 工具 · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `account` | 请求体 | 字符串 | 否 | 账号的名称、UID 或 ID，取自 accounts.list；不填则为账号列表中的第一个 |

请求：

```http
POST /music/stop
```

响应：`204 No Content`，没有内容。

## 插件、通知、下载与存储

### GET /plugins

列出已安装的插件和状态。

操作 ID `plugins.list` · 不公开，没有 MCP 工具 · 权限：查看

请求：

```http
GET /plugins
```

响应：`200 OK`，[Plugin](#plugin) 数组

```json
[
  {
    "id": "bettergi.example",
    "name": "示例插件",
    "version": "1.0.0",
    "description": "示例",
    "state": "enabled",
    "error": null,
    "pendingVersion": null,
    "patch": false,
    "restartRequired": false
  }
]
```

安装和卸载插件只能在软件中操作。

### PATCH /plugins/{id}

启用或停用一个已安装的插件。补丁插件（`patch` 为 `true`）在重启后生效：响应中的 `state` 仍是重启前的状态，`restartRequired` 为 `true`。

操作 ID `plugins.update` · 不公开，没有 MCP 工具 · 权限：修改计划和设置

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `id` | 路径 | 字符串 | 是 | 插件 ID，取自 plugins.list |
| `enabled` | 请求体 | 布尔 | 是 | 是否启用 |

请求：

```http
PATCH /plugins/bettergi.example
```

请求体：

```json
{"enabled": false}
```

响应：`200 OK`，[Plugin](#plugin)

```json
{
  "id": "bettergi.example",
  "name": "示例插件",
  "version": "1.0.0",
  "description": "示例",
  "state": "disabled",
  "error": null,
  "pendingVersion": null,
  "patch": false,
  "restartRequired": false
}
```

### GET /notifications/channels

列出通知渠道和是否启用，不包含令牌和密钥。

操作 ID `notifications.listChannels` · 不公开，没有 MCP 工具 · 权限：查看

请求：

```http
GET /notifications/channels
```

响应：`200 OK`，[NotificationChannel](#notificationchannel) 数组

```json
[
  {"id": "webhook", "name": "Webhook", "enabled": false},
  {"id": "windows", "name": "Windows 通知", "enabled": false},
  {"id": "feishu", "name": "飞书", "enabled": false}
]
```

示例只列出前三个渠道。不返回令牌和密钥。

### POST /notifications/channels/{id}/test

通过一个已启用的渠道发送测试通知。

操作 ID `notifications.test` · 不公开，没有 MCP 工具 · 权限：运行任务

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `id` | 路径 | 字符串 | 是 | 渠道 ID，取自 notifications.listChannels |

请求：

```http
POST /notifications/channels/qq/test
```

响应：`204 No Content`，没有内容。

渠道没有启用或发送失败时返回 `operation_failed`，`message` 是原因。

### GET /downloads

列出本次启动后的下载任务和进度。

操作 ID `downloads.list` · 不公开，没有 MCP 工具 · 权限：查看

请求：

```http
GET /downloads
```

响应：`200 OK`，[Download](#download) 数组

```json
[
  {
    "id": "3f0c9a52-6f0e-4b43-9d0e-7a7e3c1c2b10",
    "name": "示例文件",
    "state": "downloading",
    "receivedBytes": 10485760,
    "totalBytes": 52428800,
    "bytesPerSecond": 2097152.0,
    "error": null
  }
]
```

### GET /storage

列出软件各部分占用的磁盘空间；需要统计文件大小，可能较慢。

操作 ID `storage.list` · 不公开，没有 MCP 工具 · 权限：查看

请求：

```http
GET /storage
```

响应：`200 OK`，[StorageArea](#storagearea) 数组

```json
[
  {
    "id": "cache:inference",
    "name": "识别模型编译缓存",
    "group": "cache",
    "description": "加快模型启动的编译结果",
    "cleanupEffect": "下次启动时重新编译",
    "sizeBytes": 73400320,
    "canCleanup": true,
    "busyReason": null,
    "requiresConfirmation": false,
    "isCleanupPending": false
  }
]
```

需要统计文件大小，可能需要几秒。

### POST /storage/{id}/cleanup

清理一块磁盘空间；部分空间在下次启动时才清理。

操作 ID `storage.cleanup` · 不公开，没有 MCP 工具 · 权限：修改计划和设置

| 参数 | 位置 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- | --- |
| `id` | 路径 | 字符串 | 是 | 标识，取自 storage.list |
| `confirmed` | 请求体 | 布尔 | 否 | 清理会丢失数据时，确认后传 true；默认 `false` |

请求：

```http
POST /storage/cache:inference/cleanup
```

请求体：

```json
{"confirmed": false}
```

响应：`200 OK`，[StorageCleanupResult](#storagecleanupresult)

```json
{"freedBytes": 73400320, "skippedFiles": 0, "deferred": false}
```

`requiresConfirmation` 为 `true` 的空间没有带 `confirmed: true` 时返回 `needs_confirm`。`deferred` 为 `true` 表示下次启动时才清理。

## 数据类型

名称中的“数组”表示 JSON 数组。

### Account

账号和它的游戏现在的状态，不含登录资料。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `id` | 字符串 |  | 账号 ID。 |
| `name` | 字符串 |  | 名称。 |
| `uid` | 字符串 | 是 | UID，还没有识别到时为 null。 |
| `serverTimeZone` | [TaskServerTimeZone](#taskservertimezone) |  | 服务器时区。 |
| `place` | [GamePlace](#gameplace) |  | 在哪里玩。 |
| `state` | [GameState](#gamestate) |  | 游戏的状态。 |
| `activity` | [AccountActivity](#accountactivity) | 是 | 正在做的任务，空闲时为 null。 |
| `queuedRuns` | 整数 |  | 在排队、还没有开始的计划数量。 |
| `error` | 字符串 | 是 | 最近一次打开失败的原因；重新打开后清除。 |
| `reconnecting` | 布尔 |  | 是否正在重新连接后台进程；此时游戏和任务可能仍在继续，但不能操作。 |

### AccountPlace

改变“在哪里玩”的结果。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `place` | [GamePlace](#gameplace) |  | 账号所选的地方。 |
| `needsReopen` | 布尔 |  | 游戏是否还开在原来的地方；为 true 时要关闭后重新打开才会换过去。 |

### GamePlace

在哪里玩。

| 值 | 说明 |
| --- | --- |
| `local` | 本机 |
| `desktop` | 桌面分身 |
| `cloud` | 云原神 |

### GameState

账号的游戏的状态。

| 值 | 说明 |
| --- | --- |
| `closed` | 没有打开。 |
| `opening` | 正在打开，包括启动游戏、云原神排队。 |
| `needsLogin` | 需要用户登录，或打开桌面分身时需要输入 Windows 密码；登录后自动继续。 |
| `ready` | 已进入游戏，没有任务在运行，实时触发正在工作。 |
| `busy` | 正在做任务，见 `activity`。 |
| `lost` | 与后台进程的连接断开了，需要重新打开。 |

### AccountActivity

账号正在做的任务。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `kind` | [ActivityKind](#activitykind) |  | 任务种类。 |
| `id` | 字符串 | 是 | 运行 ID，可用于查询和停止；`other` 没有 ID。 |
| `name` | 字符串 | 是 | 计划或任务的名称，不知道时为 null。 |
| `paused` | 布尔 |  | 是否已暂停。 |
| `startedAt` | 时间 |  | 开始时间。 |
| `taskName` | 字符串 | 是 | 计划中正在执行的任务；还没有开始第一个任务，或不是计划时为 null。 |
| `index` | 整数 |  | 计划中的第几个任务，从 1 开始；还没有开始第一个任务，或不是计划时为 0。 |
| `total` | 整数 |  | 计划的任务总数；不是计划时为 0。 |
| `loginRequest` | 字符串 | 是 | 正在等用户在游戏里登录这个账号时，给用户的说明。 |

### ActivityKind

正在运行的任务种类。

| 值 | 说明 |
| --- | --- |
| `run` | 任务计划运行，包括快速运行和脚本。 |
| `soloRun` | 独立任务。 |
| `other` | 从界面启动、没有运行 ID 的任务，例如旧调度器。 |

### AccountRunMode

为多个账号运行时的先后关系。

| 值 | 说明 |
| --- | --- |
| `parallel` | 不同地方的账号同时运行，同一个地方的仍依次运行。 |
| `sequential` | 按顺序，一次只运行一个账号。 |

### ExternalLogEvent

通过 WebSocket 对外传输的一条结构化日志事件。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `type` | 字符串 |  | 消息类型。 |
| `sequence` | 整数 |  | 进程内单调递增的日志序号。 |
| `timestampUtc` | 时间 |  | 日志产生的 UTC 时间。 |
| `level` | 字符串 |  | 日志级别名称。 |
| `source` | 字符串 | 是 | 日志来源上下文。 |
| `message` | 字符串 |  | 已渲染的日志正文。 |
| `exception` | 字符串 | 是 | 异常详情；没有异常时为空。 |
| `account` | 字符串 | 是 | 在桌面分身或云原神中产生时，那个账号的 ID；主程序的日志为 null。 |
| `instance` | 字符串 |  | 产生该日志的 BetterGI 进程标识，与日志文件中的一致。 |

### Health

服务健康状态。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `status` | 字符串 |  | 固定为 `healthy`。 |
| `processId` | 整数 |  | 进程标识。 |
| `startedAt` | 时间 |  | 启动时间。 |
| `uptimeSeconds` | 整数 |  | 已运行的秒数。 |

### Version

版本信息。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `product` | 字符串 |  | 产品名称。 |
| `version` | 字符串 |  | 软件版本。 |
| `apiVersion` | 字符串 |  | 接口版本。 |

### ScreenState

游戏窗口和当前界面。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `foreground` | 布尔 |  | 游戏是否在前台。 |
| `minimized` | 布尔 |  | 是否已最小化。 |
| `width` | 整数 |  | 画面宽度，也是横坐标的最大值；16:9 时为 1920。 |
| `height` | 整数 |  | 画面高度，也是纵坐标的最大值；16:9 时为 1080。 |
| `ui` | [GameUiCategory](#gameuicategory) | 是 | 当前界面；最小化时为 `null`。 |
| `hasCloseButton` | 布尔 |  | 右上角是否有关闭按钮，此时按 Esc 可以关闭。 |
| `hasDialog` | 布尔 |  | 是否有提示框或确认框。 |
| `inDomain` | 布尔 |  | 是否在秘境中。 |

### GameUiCategory

游戏界面。

| 值 | 说明 |
| --- | --- |
| `unknown` | 其他界面，例如菜单、背包和加载中 |
| `main` | 主界面，即大世界或秘境中可以移动角色的状态 |
| `talk` | 对话 |
| `bigMap` | 大地图 |

### ScreenArea

画面中的区域，以 1920×1080 的画面为准。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `x` | 整数 |  | 左边的横坐标。 |
| `y` | 整数 |  | 上边的纵坐标。 |
| `width` | 整数 |  | 宽度。 |
| `height` | 整数 |  | 高度。 |
| `centerX` | 整数 |  | 中心的横坐标，用于点击。 |
| `centerY` | 整数 |  | 中心的纵坐标，用于点击。 |

### ScreenText

识别到的一段文字。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `text` | 字符串 |  | 文字。 |
| `score` | 数字 |  | 可信程度，0～1。 |
| `area` | [ScreenArea](#screenarea) |  | 位置。 |

### ScreenMatch

找到的一处图片。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `score` | 数字 |  | 相似程度，0～1。 |
| `area` | [ScreenArea](#screenarea) |  | 位置。 |

### ScreenTemplates

可以用来找图的模板。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `saved` | 字符串数组 |  | 保存的模板。 |
| `builtIn` | 字符串数组 |  | 软件自带的模板，格式为“功能目录/名称”。 |

### ScreenColor

一个位置的颜色。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `color` | 字符串 |  | 颜色，格式为 `#RRGGBB`。 |

### ScreenColorBlocks

颜色的查找结果。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `ratio` | 数字 |  | 相近的像素占查找区域的比例，0～1。 |
| `blocks` | [ScreenColorBlock](#screencolorblock) 数组 |  | 连在一起的各块，最大的在前。 |

### ScreenColorBlock

颜色相近、连在一起的一块。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `area` | [ScreenArea](#screenarea) |  | 位置。 |
| `fill` | 数字 |  | 相近的像素占这块区域的比例，0～1；越接近 1 越像实心的矩形。 |

### GameInputStep

一个键鼠动作。

| 字段 | 类型 | 必填 | 说明 |
| --- | --- | --- | --- |
| `type` | [GameInputStepType](#gameinputsteptype) | 是 | 动作。 |
| `key` | 字符串 |  | 键盘动作的按键名，例如 `f`、`1`、`space`、`esc`、`enter`、`lshift`、`f1`、`up`；与 `action` 二选一。 |
| `action` | 字符串 |  | 键盘动作对应的游戏动作，按用户在游戏中的键位换成按键，例如 `moveForward`、`jump`、`pickUpOrInteract`、`openMap`、`openPaimonMenu`、`showCursor`。全部取值见接口描述。 |
| `button` | 字符串 |  | 鼠标键：`left`、`right`、`middle`、`x1`、`x2`；默认 `left`。 |
| `x` | 整数 |  | 横坐标，`moveTo` 必填；`click`、`mouseDown`、`mouseUp` 填写时先移到这里，不填则在当前位置。`moveBy` 是横向移动距离，正数向右。 |
| `y` | 整数 |  | 纵坐标，规则与 `x` 相同；`moveBy` 时正数向下。 |
| `amount` | 整数 |  | `scroll` 滚动的格数，正数向上，负数向下。 |
| `durationMs` | 整数 |  | 持续时间（毫秒）：`wait` 等待多久；`keyPress` 和 `click` 按住多久，默认 50；`moveTo` 和 `moveBy` 用多久移动过去，默认立即到达，拖动时填 300 以上。 |
| `text` | 字符串 |  | `text` 要输入的文字，先点击输入框再输入；会覆盖用户的剪贴板。 |

### GameInputStepType

键鼠动作的种类。

| 值 | 说明 |
| --- | --- |
| `keyPress` | 按一下键 |
| `keyDown` | 按下键，不松开 |
| `keyUp` | 松开键 |
| `click` | 点击鼠标 |
| `mouseDown` | 按下鼠标键，不松开 |
| `mouseUp` | 松开鼠标键 |
| `moveTo` | 移到画面中的位置 |
| `moveBy` | 相对移动，在大世界中转动视角 |
| `scroll` | 滚轮 |
| `wait` | 等待 |
| `text` | 输入文字 |

### DataChanged

事件 `data.changed` 的内容。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `kind` | [DataKind](#datakind) |  | 哪一类数据变了。 |

### DataKind

会通知变化的数据种类。

| 值 | 说明 |
| --- | --- |
| `plans` | 任务计划。 |
| `accounts` | 账号的增减、名称、顺序和在哪里玩；游戏的状态由 `account.changed` 通知。 |
| `settings` | 账号或软件的设置，包括实时触发功能的开关。 |
| `repositories` | 脚本仓库和其中的脚本。 |
| `downloads` | 下载任务的增减和状态，不含进度。 |
| `plugins` | 插件。 |
| `music` | 演奏状态和曲目，不含进度。 |

### Update

更新检查结果。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `currentVersion` | 字符串 |  | 当前版本。 |
| `latestVersion` | 字符串 | 是 | 最新稳定版本，没有查询到时为 null。 |
| `hasUpdate` | 布尔 |  | 是否有新版本。 |

### Trigger

一个实时触发功能。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `id` | 字符串 |  | 功能 ID。 |
| `name` | 字符串 |  | 名称。 |
| `enabled` | 布尔 |  | 是否开启。 |

### QuickRunItem

可以快速运行的一项内容。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `key` | 字符串 |  | 标识，用于启动。 |
| `name` | 字符串 |  | 名称。 |
| `kind` | [QuickRunItemKind](#quickrunitemkind) |  | 种类。 |
| `source` | 字符串 |  | 来源，例如秘境名称。 |
| `availability` | [QuickRunAvailability](#quickrunavailability) |  | 能不能运行。 |
| `statusText` | 字符串 |  | 状态说明，例如“可跑 4/6 条”。 |
| `confirmText` | 字符串 | 是 | 需要确认时的说明。 |

### QuickRunItemKind

快速运行条目的种类，决定用什么任务执行，以及在分类和搜索结果中的顺序。

| 值 | 说明 |
| --- | --- |
| `talent` | 天赋书：自动秘境。 |
| `weaponMaterial` | 武器秘境材料：自动秘境。 |
| `artifact` | 圣遗物：自动秘境。 |
| `boss` | 首领材料：自动首领讨伐。 |
| `leyLine` | 经验书和摩拉：自动地脉花。 |
| `specialty` | 地方特产：采集路线。 |
| `monster` | 怪物掉落：打怪路线。 |
| `mineral` | 矿物：采集路线。 |
| `food` | 食材与炼金材料：采集路线。 |
| `weeklyBoss` | 周本材料：只说明来源，不能自动执行。 |
| `script` | JS 脚本。 |
| `soloTask` | 独立任务：打开独立任务页。 |

### QuickRunAvailability

条目现在能不能运行。

| 值 | 说明 |
| --- | --- |
| `ready` | 可以直接运行。 |
| `needsConfirm` | 没刷新或不开放，确认一次后仍可运行。 |
| `needsRepository` | 需要先同步脚本仓库。 |
| `open` | 打开对应页面，不在这里运行。 |
| `unavailable` | 不能运行。 |

### RunsStarted

为账号新开始的计划运行。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `runs` | [AccountRunStarted](#accountrunstarted) 数组 |  | 每个账号的运行，按填写的账号顺序排列。 |

### AccountRunStarted

一个账号新开始的计划运行。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `accountId` | 字符串 |  | 账号 ID。 |
| `runId` | 字符串 |  | 运行 ID。 |

### RunStarted

新开始的计划运行。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `runId` | 字符串 |  | 运行 ID。 |

### PlanList

计划列表。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `plans` | [Plan](#plan) 数组 |  | 可以读取的计划。 |
| `failures` | 字符串 数组 |  | 文件损坏而没有读取的计划。 |

### Plan

计划摘要。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `id` | 字符串 |  | 计划 ID。 |
| `name` | 字符串 |  | 名称。 |
| `description` | 字符串 | 是 | 说明。 |
| `purpose` | [TaskPlanPurpose](#taskplanpurpose) |  | 用途，一条龙配置也是任务计划。 |
| `revision` | 整数 |  | 修订号。 |

### TaskPlanPurpose

任务计划的用途标记，用于界面归属分组和选择通知事件，不影响任务执行。

| 值 | 说明 |
| --- | --- |
| `general` | 普通计划，旧文件与新建计划的默认用途。 |
| `oneDragon` | 一条龙计划，由一条龙界面创建和管理。 |

### PlanDetail

计划的完整内容。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `id` | 字符串 |  | 计划 ID。 |
| `name` | 字符串 |  | 名称。 |
| `revision` | 整数 |  | 修订号，修改和删除时需要带上。 |
| `triggers` | [PlanTrigger](#plantrigger) 数组 |  | 触发器。 |
| `document` | JSON | 是 | 计划文件的内容，字段名与计划文件一致。 |

### PlanTrigger

计划的一个触发器。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `id` | 字符串 |  | 触发器 ID。 |
| `text` | 字符串 |  | 触发时间或快捷键的说明。 |
| `kind` | [TaskTriggerKind](#tasktriggerkind) |  | 触发器种类。 |
| `enabled` | 布尔 |  | 是否启用。 |

### TaskTriggerKind

触发入口类型。

| 值 | 说明 |
| --- | --- |
| `schedule` | 定时日程。 |
| `hotkey` | 全局热键或键鼠监听快捷键。 |

### PlanPreview

对一次运行的预测。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `accountName` | 字符串 |  | 预测使用的账号。 |
| `notices` | 字符串 数组 |  | 需要留意的内容，例如账号里没有指定的战斗队伍、改用默认队伍。 |
| `executeCount` | 整数 |  | 会执行的任务数。 |
| `skipCount` | 整数 |  | 因路线没有刷新而跳过的任务数。 |
| `tasks` | [PlanPreviewTask](#planpreviewtask) 数组 |  | 按执行顺序排列的任务。 |

### PlanPreviewTask

预测中的一个任务。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `taskAddress` | 字符串 |  | 任务地址，可用于 runs.start 的 startTaskAddress。 |
| `name` | 字符串 |  | 名称。 |
| `taskType` | 字符串 |  | 任务类型。 |
| `outcome` | [TaskPreviewOutcome](#taskpreviewoutcome) |  | 预测结果。 |
| `nextEligibleAt` | 时间 | 是 | 路线下次刷新的时间。 |

### TaskPreviewOutcome

运行预览中一个叶子节点的预测结果。

| 值 | 说明 |
| --- | --- |
| `execute` | 预计执行。 |
| `disabled` | 节点自身或祖先已关闭。 |
| `coolingDown` | 路线仍在 CD 中，跳过。 |
| `completed` | 一次性路线已成功执行，跳过。 |
| `repeatedInRun` | 与本次前面的节点是同一文件，前一项成功后跳过。 |

### PlanTriggerStatus

一个触发器的安排和最近一次处理结果。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `planId` | 字符串 |  | 计划 ID。 |
| `planName` | 字符串 |  | 计划名称。 |
| `triggerId` | 字符串 |  | 触发器 ID。 |
| `text` | 字符串 |  | 触发时间或快捷键的说明。 |
| `kind` | [TaskTriggerKind](#tasktriggerkind) |  | 触发器种类。 |
| `enabled` | 布尔 |  | 是否启用。 |
| `accounts` | 字符串 数组 |  | 为谁运行：账号 ID，按运行顺序排列。为空时，定时为账号列表中的第一个账号运行，快捷键为眼前的游戏所属的账号运行。 |
| `runMode` | [AccountRunMode](#accountrunmode) |  | 为多个账号运行时，同时还是依次。 |
| `nextAt` | 时间 | 是 | 下次触发的时间。 |
| `lastOutcome` | [TaskTriggerOutcome](#tasktriggeroutcome) | 是 | 最近一次的处理结果；`waiting` 表示启用后还没有到过时间。 |
| `lastMessage` | 字符串 | 是 | 处理结果的说明，例如错过的原因。 |
| `lastRunId` | 字符串 | 是 | 最近一次提交的运行 ID。 |
| `lastRunStatus` | [TaskRunStatus](#taskrunstatus) | 是 | 最近一次提交的运行的状态。 |

### TaskTriggerOutcome

定时触发的处理结果。

| 值 | 说明 |
| --- | --- |
| `waiting` | 配置已生效，等待下一个日程时刻。 |
| `submitted` | 已提交运行请求，具体进度见关联运行状态。 |
| `missed` | 发生时刻已遗漏（超出允许延迟启动时间或未启用补触发），未启动任务。 |
| `merged` | 同一计划/账号已有请求，按忙碌策略合并本次触发。 |
| `prepareFailed` | 快照准备或请求提交失败，本次发生时刻不再重试。 |

### TaskType

可以放进计划的一种任务。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `taskType` | 字符串 |  | 任务类型。 |
| `name` | 字符串 |  | 名称。 |
| `description` | 字符串 |  | 说明。 |
| `group` | 字符串 |  | 分组；脚本类任务没有分组。 |
| `requiresPath` | 布尔 |  | 是否需要选择脚本；需要时路径取自 scripts.list。 |

### TaskTypeDetail

一种任务的参数和设置说明。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `type` | [TaskType](#tasktype) |  | 任务类型。 |
| `parameterSchema` | JSON |  | 任务参数的 JSON Schema，带中文名、说明和可选内容。 |
| `defaultParameters` | JSON |  | 任务参数的默认值。 |
| `settings` | [TaskSetting](#tasksetting) 数组 |  | 可以使用的共享设置。 |

### TaskSetting

任务可以使用的一项共享设置。没有填写时依次沿用上级分组、计划和账号设置中的值。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `key` | 字符串 |  | 设置项 ID，作为任务 settings 的键。 |
| `category` | 字符串 |  | 分类名称。 |
| `name` | 字符串 |  | 名称。 |
| `description` | 字符串 |  | 说明。 |
| `schema` | JSON |  | 值的 JSON Schema。 |
| `default` | JSON |  | 默认值。 |
| `choices` | [TaskSettingChoice](#tasksettingchoice) 数组 |  | 可选内容；为空表示自由填写。 |
| `unit` | 字符串 | 是 | 单位。 |
| `advanced` | 布尔 |  | 是否属于通常不需要修改的设置。 |
| `visibleWhen` | [TaskSettingCondition](#tasksettingcondition) 数组 |  | 全部条件成立时才需要显示。 |

### TaskSettingChoice

共享设置的一个可选项。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `value` | JSON |  | 保存的值。 |
| `label` | 字符串 |  | 展示的文字。 |

### TaskSettingCondition

共享设置的显示条件：指定设置的值在列表中时显示。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `key` | 字符串 |  | 设置项 ID。 |
| `values` | JSON 数组 |  | 值列表。 |
| `negate` | 布尔 |  | 为 true 时相反，值不在列表中才显示。 |

### Run

一次计划运行。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `runId` | 字符串 |  | 运行 ID。 |
| `planId` | 字符串 |  | 计划 ID。 |
| `planName` | 字符串 |  | 计划名称。 |
| `source` | 字符串 |  | 启动来源，经接口启动的为 `external`。 |
| `status` | [TaskRunStatus](#taskrunstatus) |  | 状态。 |
| `message` | 字符串 |  | 状态摘要或结束原因。 |
| `currentTaskAddress` | 字符串 | 是 | 正在执行或最近结束的任务地址。 |
| `progress` | [RunProgress](#runprogress) | 是 | 执行进度，只有正在执行的运行才有。 |
| `accountId` | 字符串 | 是 | 使用的账号 ID；还没有确定，或不需要账号时为 null。 |
| `submittedAt` | 时间 |  | 提交时间。 |
| `startedAt` | 时间 | 是 | 开始执行的时间。 |
| `finishedAt` | 时间 | 是 | 结束时间。 |
| `results` | [RunTaskResult](#runtaskresult) 数组 | 是 | 已结束任务的结果，只在查询单次运行时返回。 |

### RunProgress

正在执行的任务在本次运行中的位置。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `taskName` | 字符串 | 是 | 任务名称；还没有开始第一个任务时为 null。 |
| `taskType` | 字符串 | 是 | 任务类型。 |
| `index` | 整数 |  | 第几个任务，从 1 开始；还没有开始第一个任务时为 0。 |
| `total` | 整数 |  | 本次运行要依次处理的任务数，不含停用的任务。 |

### TaskRunStatus

Pulonia 请求从排队到完成的运行状态。

| 值 | 说明 |
| --- | --- |
| `queued` | 已固定运行快照，正在等待串行协调器执行。 |
| `running` | 正在执行快照中的任务节点。 |
| `cancelling` | 已收到取消请求，正在等待当前执行器释放资源。 |
| `succeeded` | 全部应执行节点均已成功或按策略继续。 |
| `failed` | 节点失败或执行基础设施发生错误。 |
| `cancelled` | 已确认当前执行器退出并完成取消。 |
| `interrupted` | 应用退出或崩溃时仍在执行，不能推断副作用是否发生。 |
| `needsAttention` | 存在未决副作用，需要人工或能力核验后才能安全继续。 |
| `expired` | 自动请求超过最晚开始时间，没有启动执行器。 |

### RunTaskResult

运行中一个任务的结果。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `taskAddress` | 字符串 |  | 任务地址。 |
| `taskName` | 字符串 |  | 任务名称。 |
| `taskType` | 字符串 |  | 任务类型。 |
| `attempt` | 整数 |  | 第几次尝试。 |
| `status` | [TaskNodeStatus](#tasknodestatus) |  | 结果。 |
| `message` | 字符串 |  | 说明。 |
| `startedAt` | 时间 |  | 开始时间。 |
| `finishedAt` | 时间 |  | 结束时间。 |
| `gains` | [RunGain](#rungain) 数组 |  | 识别到的获得物。 |
| `highlights` | [RunHighlight](#runhighlight) 数组 |  | 整理后的关键结果，与软件的执行记录一致。 |
| `data` | JSON |  | 任务自己的结果数据。 |

### RunGain

运行识别到的一种获得物。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `name` | 字符串 |  | 名称。 |
| `count` | 整数 | 是 | 数量，没有识别到时为 null。 |

### RunHighlight

一项可以直接展示的关键结果。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `label` | 字符串 |  | 中文名称。 |
| `value` | JSON |  | 内容。 |

### TaskNodeStatus

单个准备节点一次执行尝试的结果状态。

| 值 | 说明 |
| --- | --- |
| `skipped` | 节点因自身或祖先关闭而未执行。 |
| `succeeded` | 执行器返回成功结果。 |
| `failed` | 执行器返回失败结果或抛出异常。 |
| `cancelled` | 节点随运行取消，并已完成资源清理。 |
| `timedOut` | 节点执行超过自身时限，并已完成资源清理。 |
| `needsAttention` | 节点可能已产生副作用，但状态文件中没有可确认的结果。 |

### SoloTask

独立任务摘要。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `taskId` | 字符串 |  | 任务标识。 |
| `name` | 字符串 |  | 名称。 |
| `description` | 字符串 |  | 说明。 |
| `group` | 字符串 |  | 分组。 |

### SoloTaskDetail

独立任务的参数说明。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `taskId` | 字符串 |  | 任务标识。 |
| `name` | 字符串 |  | 名称。 |
| `description` | 字符串 |  | 说明。 |
| `group` | 字符串 |  | 分组。 |
| `parameterSchema` | JSON | 是 | 参数的 JSON Schema。 |
| `currentParameters` | JSON | 是 | 按当前设置生成的参数；还缺内容时为 null。 |
| `requiredInput` | 字符串 | 是 | 启动前还需要补充什么；不需要时为 null。 |

### SoloRun

一次独立任务运行。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `runId` | 字符串 |  | 运行 ID。 |
| `taskId` | 字符串 |  | 任务标识。 |
| `taskName` | 字符串 |  | 任务名称。 |
| `status` | [SoloRunStatus](#solorunstatus) |  | 状态。 |
| `startedAt` | 时间 | 是 | 开始时间；对外接口启动之前就在运行的任务为 null。 |
| `finishedAt` | 时间 | 是 | 结束时间，结束后才有。 |
| `message` | 字符串 | 是 | 错误说明。 |
| `result` | [SoloTaskResult](#solotaskresult) | 是 | 任务结果，结束后才有。 |

### SoloRunStatus

独立任务运行的状态。

| 值 | 说明 |
| --- | --- |
| `starting` | 正在准备。 |
| `running` | 正在执行。 |
| `stopping` | 正在停止。 |
| `completed` | 执行完毕，任务自己的结果见 `result`。 |
| `cancelled` | 已取消。 |
| `faulted` | 发生错误。 |
| `rejected` | 没有开始执行，例如游戏没有打开成功。 |

### SoloTaskResult

独立任务自己的结果。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `kind` | [SoloTaskResultKind](#solotaskresultkind) |  | 结果种类。 |
| `message` | 字符串 |  | 说明。 |
| `reasonCode` | 字符串 | 是 | 原因代码。 |
| `data` | JSON | 是 | 结果数据。 |

### SoloTaskResultKind

任务结果种类。取消不属于结果，以 OperationCanceledException 表示。

| 值 | 说明 |
| --- | --- |
| `succeeded` | 完成，且完成情况已确认。 |
| `unverified` | 流程正常结束，但没有确认副作用。 |
| `partial` | 只确认了部分副作用。 |
| `failed` | 业务失败，必须带原因码。 |
| `skipped` | 条件不满足，没有执行。 |

### TaskServerTimeZone

原神各服务器使用的固定时区。

| 值 | 说明 |
| --- | --- |
| `europe` | 欧洲服，UTC+1。 |
| `utcPlus8` | 天空岛、世界树、亚洲服和港澳台服，UTC+8。 |
| `america` | 美洲服，UTC-5。 |

### RouteCompletion

一条路线完成记录。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `route` | 字符串 |  | 路线标识。 |
| `completedAt` | 时间 |  | 最近一次完成的时间。 |
| `runId` | 字符串 |  | 完成它的运行。 |

### ClearRouteCompletions

清除结果。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `clearedCount` | 整数 |  | 清除的记录数。 |

### Inventory

账号库存。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `updatedAt` | 时间 | 是 | 最近更新时间；还没有记录时为 null。 |
| `items` | [InventoryItem](#inventoryitem) 数组 |  | 物品。 |

### InventoryItem

一种物品。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `name` | 字符串 |  | 名称。 |
| `category` | 字符串 | 是 | 分类。 |
| `quantity` | 整数 |  | 数量。 |
| `recordedAt` | 时间 |  | 记录时间。 |

### Repository

一个脚本仓库。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `id` | 字符串 |  | 仓库 ID。 |
| `name` | 字符串 |  | 名称。 |
| `isOfficial` | 布尔 |  | 是否为官方仓库。 |
| `canSync` | 布尔 |  | 是否可以同步；本地仓库不能。 |
| `isSyncing` | 布尔 |  | 是否正在由接口同步。 |
| `lastError` | 字符串 | 是 | 最近一次由接口同步失败的原因。 |

### ScriptType

脚本种类。

| 值 | 说明 |
| --- | --- |
| `pathing` | 地图追踪路线。 |
| `javascript` | JS 脚本。 |
| `keymouse` | 键鼠录制脚本。 |

### Script

一个脚本或目录。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `path` | 字符串 |  | 路径，用于继续浏览或运行。 |
| `name` | 字符串 |  | 名称。 |
| `isDirectory` | 布尔 |  | 是否可以继续浏览。 |
| `description` | 字符串 |  | 说明。 |
| `version` | 字符串 |  | 版本，只有 JS 脚本有值。 |
| `authors` | 字符串 数组 |  | 作者，只有 JS 脚本有值。 |
| `tags` | 字符串 数组 |  | 标签。 |

### ScriptDetail

一个脚本的说明和设置项。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `script` | [Script](#script) |  | 脚本。 |
| `readme` | 字符串 | 是 | README 的 Markdown 原文；没有时为 null。 |
| `settings` | [ScriptSetting](#scriptsetting) 数组 |  | 可以填写的设置项，只有 JS 脚本才有。 |
| `settingsError` | 字符串 | 是 | 设置项无法读取的原因。 |
| `hasSettingsPage` | 布尔 |  | 是否另有网页形式的设置页；这种设置页只能在软件中打开。 |

### ScriptSetting

JS 脚本的一个设置项。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `name` | 字符串 |  | 设置名，运行时作为 parameters.settings 的键；分隔线没有名称。 |
| `type` | 字符串 |  | 控件种类：input-text、select、checkbox、multi-checkbox、cascade-select 或 separator。 |
| `label` | 字符串 |  | 展示的文字。 |
| `options` | 字符串 数组 | 是 | 可选内容。 |
| `cascadeOptions` | JSON 对象 | 是 | 两级可选内容，键为第一级。 |
| `default` | JSON |  | 默认值。 |

### SettingsSection

一个设置分类。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `id` | 字符串 |  | 分类 ID。 |
| `name` | 字符串 |  | 名称。 |

### KeyMacro

一个按键宏。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `name` | 字符串 |  | 名称。 |
| `enabled` | 布尔 |  | 是否启用快捷键。 |
| `hotkey` | 字符串 |  | 快捷键，没有设置时为空字符串。 |
| `triggerMode` | [KeyMacroTriggerMode](#keymacrotriggermode) |  | 快捷键触发方式。 |
| `isRunning` | 布尔 |  | 是否正在运行。 |
| `script` | 字符串 | 是 | 脚本，列表中不返回。 |

### KeyMacroTriggerMode

按键宏的触发方式

| 值 | 说明 |
| --- | --- |
| `once` | 单次：按一下执行一遍，执行中再按忽略 |
| `hold` | 按住循环：按住时重复执行，松开立即终止 |
| `toggle` | 切换循环：按一下开始循环，再按一下立即终止 |

### MusicScore

一首曲谱。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `path` | 字符串 |  | 相对曲库目录的路径，用于播放。 |
| `name` | 字符串 |  | 曲名。 |
| `author` | 字符串 |  | 制谱者。 |
| `instrument` | 字符串 |  | 乐器。 |
| `error` | 字符串 | 是 | 不能播放的原因；可以播放时为 null。 |

### MusicPlayback

演奏状态。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `state` | [MusicPlaybackState](#musicplaybackstate) |  | 状态。 |
| `trackName` | 字符串 |  | 曲名。 |
| `positionSeconds` | 小数 |  | 当前位置。 |
| `durationSeconds` | 小数 |  | 总时长。 |
| `speed` | 小数 |  | 速度倍率。 |

### MusicPlaybackState

演奏状态。

| 值 | 说明 |
| --- | --- |
| `stopped` | 没有演奏 |
| `playing` | 正在演奏 |
| `paused` | 已暂停 |

### MusicPlaybackMode

播放方式。

| 值 | 说明 |
| --- | --- |
| `sequential` | 顺序播放 |
| `singleLoop` | 单曲循环 |
| `shuffle` | 随机播放 |

### Plugin

一个已安装的插件。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `id` | 字符串 |  | 插件 ID。 |
| `name` | 字符串 |  | 名称。 |
| `version` | 字符串 |  | 版本。 |
| `description` | 字符串 |  | 说明。 |
| `state` | [PluginState](#pluginstate) |  | 状态。 |
| `error` | 字符串 | 是 | 不可用的原因。 |
| `pendingVersion` | 字符串 | 是 | 重启后替换的新版本。 |
| `patch` | 布尔 |  | 是否为补丁插件，启用和停用在重启后生效。 |
| `restartRequired` | 布尔 |  | 补丁插件的启用或停用是否要重启后才生效；此时状态仍是重启前的。 |

### PluginState

插件状态，见 Docs/design/plugin-system.md 第 11.1 节。

| 值 | 说明 |
| --- | --- |
| `disabled` | 已发现，未启用（可能已加载过）。 |
| `enabled` | 已启用，实现已交给注册表。 |
| `disabling` | 正在停用，等待该插件实现上进行中的调用结束。 |
| `incompatible` | 清单或版本检查未通过，不加载。 |
| `loadFailed` | 加载、校验失败，或运行时出现二进制不兼容。可以再次尝试启用。 |
| `duplicate` | 与先扫描到的插件标识相同，不加载。 |
| `suspended` | 已启用的补丁插件，本次启动因安全模式没有加载。 |
| `uninstalled` | 已卸载，文件在下次启动时删除。 |

### NotificationChannel

一个通知渠道，不含令牌和密钥。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `id` | 字符串 |  | 渠道 ID。 |
| `name` | 字符串 |  | 名称。 |
| `enabled` | 布尔 |  | 是否启用。 |

### Download

一个下载任务。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `id` | GUID |  | 任务标识。 |
| `name` | 字符串 |  | 名称。 |
| `state` | [DownloadState](#downloadstate) |  | 状态。 |
| `receivedBytes` | 整数 |  | 已下载的字节数。 |
| `totalBytes` | 整数 | 是 | 总字节数，未知时为 null。 |
| `bytesPerSecond` | 小数 |  | 速度。 |
| `error` | 字符串 | 是 | 失败原因。 |

### DownloadState

下载状态

| 值 | 说明 |
| --- | --- |
| `queued` | 排队等待空闲的下载位置 |
| `downloading` | 正在下载 |
| `verifying` | 正在校验大小和哈希 |
| `completed` | 已完成 |
| `failed` | 失败，已下载部分保留供续传（校验失败时除外） |
| `canceled` | 已取消，已下载部分保留供续传 |

### StorageArea

一块可以清理的磁盘空间。

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `id` | 字符串 |  | 标识。 |
| `name` | 字符串 |  | 名称。 |
| `group` | [StorageGroup](#storagegroup) |  | 分组。 |
| `description` | 字符串 |  | 存放的内容。 |
| `cleanupEffect` | 字符串 |  | 清理后的影响。 |
| `sizeBytes` | 整数 |  | 占用的字节数。 |
| `canCleanup` | 布尔 |  | 现在是否可以清理。 |
| `busyReason` | 字符串 | 是 | 现在不能清理的原因。 |
| `requiresConfirmation` | 布尔 |  | 清理前是否需要确认。 |
| `isCleanupPending` | 布尔 |  | 是否已安排在下次启动时清理。 |

### StorageGroup

存储区域分组，决定在存储空间窗口中的分组和图标

| 值 | 说明 |
| --- | --- |
| `cache` | 可再生的缓存 |
| `download` | 下载的文件 |
| `webData` | 网页数据 |
| `temp` | 临时文件 |
| `diagnostics` | 日志、截图与调试图片 |
| `userData` | 用户数据 |

### StorageCleanupResult

清理结果

| 字段 | 类型 | 可为 null | 说明 |
| --- | --- | --- | --- |
| `freedBytes` | 整数 |  | 释放的字节数 |
| `skippedFiles` | 整数 |  | 因被占用或无权限而跳过的文件数 |
| `deferred` | 布尔 |  | 是否推迟到下次启动执行 |
