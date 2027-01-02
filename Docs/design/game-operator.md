# BetterGI 作为操作器：看画面和操作键鼠的底层能力

状态：第 1 版（2026-12-28），已实现，编译和单元测试通过，未在真实游戏、真实模型和 MCP 客户端中验收。

## 1. 结论

- 之前对外开放的都是包装好的能力：运行任务、改设置、查记录。遇到没有现成任务的事情，AI 助手和 MCP 客户端无法处理。
- 现在开放底层能力，BetterGI 充当“眼睛和手”：看画面（截图、识别文字、找图、取色、判断界面）和操作键鼠（按键、点击、移动、滚轮、输入文字、切到前台）。
- 能力只实现一次，做成对外操作，AI 助手、MCP、HTTP 同时可用，参数相同。
- 坐标统一为 1920×1080，看到的位置可以直接用来点击。

## 2. 开发功能时常用的能力

统计 `GameTask` 和 `Core` 中的调用次数，按用途归类。次数用正则统计，只反映相对多少。

| 用途 | 主要写法 | 次数 | 涉及文件 | 是否开放 |
| --- | --- | --- | --- | --- |
| 等待 | `Sleep`、`Delay` | 949 | 134 | 是，`wait` 动作 |
| 截图 | `CaptureToRectArea` | 405 | 101 | 是 |
| 按游戏动作按键（跟随用户键位） | `SimulateAction` | 328 | 51 | 是，`action` |
| 找图 | `Region.Find`、`FindMulti` | 373 | 约 80 | 是 |
| 点击 | 左键点击、`ClickTo`、`GameRegion1080PPosClick` | 345 | 约 80 | 是 |
| 按键、按住、松开 | `KeyPress`、`KeyDown`、`KeyUp` | 256 | 约 60 | 是 |
| 识别文字 | `Ocr`、`OcrMulti` | 188 | 68 | 是 |
| 等待某个画面出现 | `BvPage`、`BvLocator`、`NewRetry` | 242 | 约 40 | 是，`waitSeconds` |
| 判断当前界面 | `Bv.IsInMainUi`、`Bv.WhichGameUi` 等 | 158 | 56 | 是 |
| 颜色和轮廓 | `InRange`、`FindContours`、取像素 | 121 | 约 50 | 是 |
| 移动鼠标、转动视角、滚轮 | `MoveMouseBy`、`MoveMouseTo`、滚轮 | 128 | 约 50 | 是 |
| 后台发消息 | `PostMessage` | 76 | 14 | 是，`background` |
| 切到前台 | `Activate`、`FocusWindow`、`RestoreFocus` | 约 40 | 约 12 | 是 |
| 输入文字 | 剪贴板加粘贴、`TextEntry` | 28 | 约 7 | 是，`text` 动作 |
| 小地图定位、视角方向 | `Navigation`、`CameraOrientation` | 101 | 约 30 | 暂不，见第 7 节 |
| 目标检测模型 | YOLO | 28 | 14 | 暂不，见第 7 节 |
| 回到主界面、切换队伍、传送 | `ReturnMainUiTask`、`SwitchParty`、`Tp` | 87 | 约 45 | 属于包装好的能力，不在本文范围 |

规律：绝大多数功能都是“截图 → 识别 → 操作 → 等待 → 再识别”。所以开放的能力也围绕这个循环设计。

## 3. 操作

| 操作 | HTTP | 权限 | 用途 |
| --- | --- | --- | --- |
| `runtime.screenshot` | `GET /runtime/screenshot` | 操作游戏 | 截图，新增只截一块区域 |
| `screen.getState` | `GET /screen/state` | 操作游戏 | 是否在前台、画面大小、在哪个界面 |
| `screen.readText` | `GET /screen/texts` | 操作游戏 | 识别文字和位置，可等待文字出现 |
| `screen.findImage` | `GET /screen/images` | 操作游戏 | 找图，可等待图片出现 |
| `screen.listTemplates` | `GET /screen/templates` | 操作游戏 | 列出模板；软件自带的识别图可以直接用 |
| `screen.saveTemplate` | `PUT /screen/templates/{name}` | 操作游戏 | 从画面截取或上传一张模板 |
| `screen.getColor` | `GET /screen/color` | 操作游戏 | 一个位置的颜色 |
| `screen.findColor` | `GET /screen/color-blocks` | 操作游戏 | 颜色相近的部分及其比例 |
| `runtime.activateWindow` | `POST /runtime/activate-window` | 操作游戏 | 切到前台 |
| `input.perform` | `POST /input` | 操作游戏 | 依次执行一组键鼠动作 |

参数和示例见[外部接口文档](../api/external-api.md#看画面和操作键鼠)。

## 4. 分层

```
AI 助手 / MCP / HTTP
        │  对外操作注册表
Service/ExternalAccess/Operations   ScreenOperations、InputOperations：参数和返回内容
        │
GameTask/Operator                   GameScreenFrame：一帧画面上的识别
                                    GameScreenTemplates：自带和保存的模板
                                    GameInputPerformer：切到前台、与任务的关系、中途停下
                                    GameInputSequence：在一个线程中依次执行动作
        │
现有能力                             ImageRegion、IOcrService、KeyMacroExecutor、InputHub
```

`GameTask/Operator` 不依赖对外接口。识别、输入和分辨率换算都使用任务同样在用的接口，不另写一套：

| 能力 | 使用的接口 |
| --- | --- |
| 截图 | `runtime.CaptureToRectArea()`，之后遮住 UID；给人或模型看的原始大小截图用 `TaskControl.CaptureGameImage` |
| 缩放比例 | `Region.GetAssetScale()`、`Region.GetScaleTo1080PRatio()`、`ISystemInfo.ScaleTo1080PRatio` |
| 找图 | `ImageRegion.FindMulti`，自带模板由 `RecognitionAssets` 按画面大小读取 |
| 识别文字 | `OcrFactory.PaddleOcr`。没有经过 `FindMulti`，因为它不返回可信程度 |
| 判断界面 | `Bv.WhichGameUi`、`Bv.IsInAnyClosableUi`、`Bv.IsInPromptDialog`、`Bv.IsInDomain` |
| 移动和点击位置 | `runtime.GameRegion1080PPosMove` |
| 相对移动 | `MoveMouseBy`，乘以 `SystemInfo.DpiScale`，与脚本的 `moveMouseBy` 相同 |
| 按键和松开 | `KeyMacroExecutor`，前台和后台分别使用 `InputHub.Foreground`、`InputHub.Background` |
| 切到前台 | `IGameWindow.Activate`、`SystemControl.FocusWindow`、`SystemControl.MinimizeAndActivateWindow` |

等待文字或图片出现时没有使用 `BvLocator`：它在等待期间会把游戏切到前台，任务暂停时会一直等到恢复，截图也不遮 UID。

## 5. 主要决定

| 决定 | 原因 |
| --- | --- |
| 坐标统一为 1920×1080，与窗口大小无关 | 与项目现有写法一致；调用方不需要换算。截图缩小或裁剪后，在图片说明中写明换算方法 |
| 键鼠用一个操作接收一组动作 | AI 每一轮要几秒，按住移动、拖动、点击后马上按键等对时间敏感的动作不能分开发送 |
| 一组动作结束时松开所有按键 | 调用方断开或出错时，不会让按键一直按住 |
| 找图用模板名称，不在查找时传图片 | 查找是只读操作，HTTP 使用 GET，不适合传图片；同一张图通常要找很多次 |
| 模板只保存在内存 | 不增加需要管理的文件。长期使用的图应当做成任务 |
| 识别文字、找图支持等待 | 减少来回查询 |

## 6. 前台、后台与安全

**前台（默认）**：先把游戏切到前台，再发送系统输入，支持全部动作。每个动作前都检查游戏是否仍在前台，用户切到其他窗口后立即停下，避免把按键发到别的程序。

**后台**：直接给游戏窗口发消息，不切换窗口，只支持按键、左右键点击和等待。游戏按真实鼠标的位置判断点击位置，所以带坐标的点击会短暂移动鼠标再移回。部分界面在后台没有反应，需要看画面确认。

**网页版云原神实例**：输入直接发到网页，不需要前台，也不影响用户的键鼠，但不支持输入文字。

与任务的关系：

- 有任务在运行时不能操作，返回 `busy`，避免两边同时控制角色。
- 任务暂停后可以操作，用来处理卡住的地方，然后继续任务。
- 操作途中有任务开始运行时让给任务，中途停下。

其他限制：

- 不能按 Windows 键；一次最多 100 个动作、60 秒。
- 按停止快捷键可以随时停下。停止之前提交的全部动作都不再执行，包括还在排队和正在切换窗口的。
- 截图和识别文字都会遮住右下角的 UID；昵称、聊天等其他内容不遮。
- 对外接口仍只监听本机并要求令牌。助手操作前先问用户，见 [AI 助手](ai-agent.md)第 14 节。

## 7. 暂不处理

- 小地图定位、视角方向和目标检测：依赖连续的状态或专用模型，单次查询的结果容易误用。需要走路和传送时使用地图追踪任务。
- 按多边形或图片掩码找图：自带模板已包含掩码，保存的模板暂不支持。
- 录制一组操作并保存为脚本：可以使用现有的键鼠录制和按键宏。
- 网页版输入文字：写入本机剪贴板对云端无效，需要另外实现。

## 8. 检查

单元测试覆盖：9 种分辨率（含 21:9 和 16:10）下，返回的坐标与直接点击识别结果落在同一位置；取色、找颜色、找图和区域检查；用一张真实的大地图截图判断界面、找到关闭按钮、识别地名；动作的执行顺序、拖动、相对移动、中途停下时松开按键；每种不能执行的动作在发送前拒绝。

需要在真实游戏中检查：

1. 截图器启动后，依次调用 `screen.getState`、`screen.readText`、`screen.findImage`，确认位置准确。
2. 用识别到的位置点击，确认点中。
3. 游戏在后台和最小化时调用 `input.perform`，确认能切到前台；执行中切换窗口，确认立即停下。
4. 后台按键和点击在哪些界面有效。
5. 用真实模型让助手完成一件没有现成任务的事，例如领取邮件。
