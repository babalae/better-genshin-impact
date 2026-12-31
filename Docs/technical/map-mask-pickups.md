# 地图遮罩自动记录神瞳与宝箱

BGI 将左侧获得提示或自动拾取交互，与小地图定位得到的角色位置配对，在当前地图中查找最近的同类点位。匹配成功后，BGI 把点位写入当前运行账号的 `MapPickups.json`，并在大地图图标右下角画绿色对勾。

**两种状态的判定依据不同。** “已拾取”来自游戏画面中的神瞳获得提示。“已开启”来自 BGI 识别宝箱名称并发出交互按键。游戏若未响应按键，仍有可能留下开启记录。单纯手动按键和跳过文字识别的强制交互缺少宝箱名称，无法触发这条记录路径。

## 1. 设置和使用

在 **实时触发 → 地图遮罩** 中打开总开关，再开启 **自动记录神瞳与宝箱**。新开关按账号保存，默认为关闭。旧版 `settings.json` 缺少该字段时也按关闭处理。

| 操作 | 生效条件 |
| --- | --- |
| 记录神瞳 | 实时触发器运行，游戏主界面可定位，左侧获得列表出现可识别的神瞳名称 |
| 记录宝箱 | 另需开启自动拾取，当前拾取规则允许对该宝箱发出交互按键 |
| 查看对勾 | 开启大地图遮罩，在对应地图和数据源中勾选该类点位。采集时可以尚未勾选 |
| 导出记录 | 在同一设置行点击“导出记录”，选择 JSON 保存位置。关闭遮罩后仍可导出 |

`MapMaskConfig.Enabled` 和 `MapMaskConfig.AutoRecordPickupsEnabled` 共同控制记录。账号设置文件采用小驼峰字段名，例如 `mapMaskConfig.autoRecordPickupsEnabled`。小地图显示、移动轨迹记录和大地图显示均可独立关闭。关闭自动记录后，历史记录仍可在大地图加载时显示。

## 2. 从截图到点位

```mermaid
flowchart TD
    A[每帧共享的 CaptureContent] --> B[自动拾取识别名称并发出按键]
    B --> C[AutoPickText 匹配宝箱并入队]
    A --> D[主界面小地图定位]
    D --> E[地图类型、角色坐标、截图时间]
    E --> F[处理时间窗口内的宝箱交互]
    C --> F
    E --> G[裁剪同帧左侧获得列表并识别神瞳]
    F --> H[查询当前地图的同类点位]
    G --> H
    H --> I[在距离上限内选最近点]
    I --> J{账号内已有该点记录？}
    J -->|是| K[结束]
    J -->|否| L[原子写入 MapPickups.json]
    L --> M[Changed 通知界面刷新对勾和详情]
```

### 2.1 交互传递与定位

`TaskTriggerDispatcher` 把同一帧的 `CaptureContent` 依次交给可执行的触发器。`AutoPickTrigger` 的优先级为 30，`MapMaskTrigger` 为 1。前者通过 `Interact` 发出按键后填写 `AutoPickText`，后者在限制定位频率之前读取该字段，避免漏掉两次定位之间的短暂交互。每一帧都有独立的 `CaptureContent`。

普通拾取、名单放行和滚轮选中后的白名单拾取都经过 `Interact`。模糊匹配成功时传递规则中校正后的名称。地图记录只消费该结果，交互动作由自动拾取执行。调度器暂停地图遮罩触发器时，记录也随之暂停。[实时触发器生命周期](../design/realtime-trigger.md) · [滚轮拾取](../design/scroll-pick.md)

`MapMaskTrigger` 在游戏主界面复用 `MiniMapSceneLocator`，通过 `ConvertImageCoordinatesToGenshinMapCoordinates` 把定位结果换成游戏平面坐标。玩家可以把大地图拖到远处，因此匹配始终使用角色所在地图和小地图定位结果。只为轨迹或拾取定位时，入队间隔至少为 250 ms。开启小地图遮罩或有其他位置请求时沿用原有定位频率。

### 2.2 识别、时间窗口与去重

| 环节 | 实现规则 | 影响 |
| --- | --- | --- |
| 神瞳裁剪 | 设处理帧宽高为 `W`、`H`，`s = min(W / 1920, H / 1080)`。左上角为 `(145s, H/2 − 110s)`，宽高为 `260s × 280s`，各缩放量取整 | 1920 × 1080 下裁剪框为 `(145, 430, 260, 280)`，覆盖左侧获得列表 |
| 神瞳 OCR | 定位成功后最多每 500 ms 采样一次。后台只处理一份裁剪副本，调用全局 `IOcrService.OcrResult`，取首条分数 ≥ 0.8 且名称匹配的结果 | 复用 BGI 配置的 OCR 模型。任务忙时跳过本次采样，同一帧最多记录一种神瞳 |
| 神瞳文本 | 去掉半角空格和可选前缀“散失的”，再去掉末尾的 `×`、`x`、`X`、`*`、`1`，精确匹配名称 | `散失的月神瞳1` 可命中，`风神瞳共鸣石 × 1` 和 `冒险阅历 × 60` 均被排除 |
| 神瞳连续提示 | 与上次识别种类相同且间隔小于 3 秒时，仅更新最后出现时间 | 长时间停留的同一提示只提交一次。短时间连续获得同种神瞳可能被合并 |
| 宝箱文本 | 去掉首尾空白及可选的“开启”或“打开”前缀，再按完整宝箱名匹配 | `开启精致的宝箱` 与 `精致的宝箱` 指向同一品质。`被束缚的宝箱` 缺少可匹配的品质 |
| 宝箱时间 | 相邻同类交互间隔小于 500 ms 时合并。取交互当帧或之后首个成功定位的帧，要求两者的截图时间差 ≤ 1 秒 | 定位迟迟未成功时丢弃过期交互，防止用传送后的坐标。时间差按截图时间计算，网络请求耗时另计 |

`MapPickupSession` 持有当前运行账号、数据源键、游戏语言、待处理宝箱队列和去重时间。定位工作项保留入队时的会话引用。关闭功能、停用触发器、切换账号、游戏语言或数据源会使旧会话失效。异步处理在查询和写盘前检查会话、开关及运行环境，丢弃过期结果。

## 3. 地图数据与最近点算法

`IMaskMapPointService.GetLabelCategoriesAsync` 提供标签树。`MapPickupItem.Matches` 筛出当前物品对应的标签，再由 `GetPointsAsync` 查询角色所在地图的候选点。查询直接使用匹配到的标签，界面勾选项只决定哪些点位可见。接口、缓存及坐标换算沿用现有点位服务。本地进度文件只保存成功匹配的点位，重启后仍需由点位服务提供地图图标及候选数据。[地图点位服务](../../BetterGenshinImpact/Service/MaskMapPointService.cs) · [地图来源与坐标换算](../design/map-mask-scenes.md)

米游社与 HoYoLAB 通过官方标签编号匹配。空荧酒馆按简体中文名称匹配，兼容省略“的”的名称和带“散失的”前缀的神瞳，保留合并标签中的各区域 `LabelIds`。

| 神瞳 | 官方标签 ID | 宝箱 | 官方标签 ID |
| --- | --- | --- | --- |
| 风神瞳 | 5 | 普通的宝箱 | 17 |
| 岩神瞳 | 6 | 精致的宝箱 | 44 |
| 雷神瞳 | 194 | 珍贵的宝箱 | 45 |
| 草神瞳 | 403 | 华丽的宝箱 | 46 |
| 水神瞳 | 508 | 奇馈宝箱 | 269 |
| 火神瞳 | 626 | 光映的宝箱 | 879 |
| 月神瞳 | 694 | — | — |
| 冰神瞳 | 833 | — | — |

游戏文字通过 `GameTextService` 读取。本次在 `zh-Hans.json` 中登记 14 个物品名和 3 个动作或名称前缀。其他语言缺项时回退到简体中文，当前识别验证覆盖简体中文游戏画面。地图标签语言与游戏语言分别配置。

扩展物品类型时，在 `GameTextKeys.MapPickup` 和 `zh-Hans.json` 中成对添加文本键，在 `MapPickupItem.Items` 中登记官方标签编号与 `IsChest`，并用 `MapPickupTests` 覆盖正确名称、相似名称和数据源标签。新类型如果来自其他提示区域，还需调整对应的识别入口。

`MapPickupService.FindNearest` 遍历同类候选，忽略空白点位 ID，比较 `(GameX − playerX)² + (GameY − playerY)²`。距离上限为 **12 个游戏坐标单位**，即距离平方 ≤ 144。若有等距候选，遍历时靠后的点位胜出。匹配仅使用平面坐标，地表与地下重叠时可能误标。

**先选最近点，再查是否已记录。** 如果最近点已存在，本次处理直接结束。这样可以避免同一次拾取的多帧提示依次标记附近的其他点。缺少标签、查询失败或范围内没有候选时，本次不新增记录。后续处理依赖新的有效识别。

## 4. 本地记录与导出

正常运行时，记录保存在 `User/Pulonia/accounts/<账号 ID>/MapPickups.json`。测试或临时配置的 `AccountConfig.DirectoryPath` 为空时，回退到 `User/MapPickups.json`。记录跟随运行账号，导出读取设置页当前选中的账号。两者在多账号任务期间可能不同。

存储文件与导出文件均为 UTF-8 无 BOM 的 JSON 数组。存储使用紧凑格式，导出使用缩进格式，默认文件名为 `MapPickups-yyyyMMdd-HHmmss.json`。一次导出包含所选账号的全部地图和来源。没有记录时导出 `[]`。

以下示例取自月神瞳截图回放，坐标保留三位小数。

```json
[
  {
    "Source": "MihoyoMap",
    "Map": "Teyvat",
    "PointId": "92921",
    "LabelId": "694",
    "Item": "月神瞳",
    "IsChest": false,
    "GameX": 9462.751,
    "GameY": 5503.000,
    "RecordedAt": "2026-12-31T18:05:00+08:00"
  }
]
```

| 字段 | 含义 |
| --- | --- |
| `Source` | 数据源键。取值为 `MihoyoMap`、`KongyingTavern` 或 `HoYoLab_<规范化语言>`，例如 `HoYoLab_en-us` |
| `Map` | 角色所在地图的 `MapTypes` 枚举名 |
| `PointId`、`LabelId` | 字符串形式的具体点位编号和该点实际标签编号 |
| `Item`、`IsChest` | 基准语言下的物品名称。`true` 表示宝箱，`false` 表示神瞳 |
| `GameX`、`GameY` | 匹配到的地图点位坐标。角色坐标只参与距离计算 |
| `RecordedAt` | 查询完成、构造记录时的本地时间，含时区偏移。网络延迟会影响这个时间 |

每个账号文件内按 `(Source, Map, PointId)` 去重。切换来源或 HoYoLAB 语言后，遮罩只显示新来源的进度。切回原来源即可再次看到原有记录。

`MapPickupService` 用进程内锁串行执行读取、判重、写入和导出。每次新增都读取并重写整个数组，`AtomicFile.WriteAllText` 先写同目录临时文件再替换目标文件。已有文件解析失败时，读取方记录警告并显示空进度，新增操作中止，导出会提示失败。进程内锁的保护范围限于当前进程。[原子文件写入](../../BetterGenshinImpact/Infrastructure/Storage/AtomicFile.cs)

## 5. 大地图刷新与排查

写入成功后，`MapPickupService.Changed` 通知 `MaskWindowViewModel`。`UiCoalescer` 将通知合并到 UI 线程，`ReplaceMapPoints` 按当前账号、来源和地图读取记录，再用点位 ID 回填 `PickupStatus`。当前已加载的点位可直接刷新，之后首次勾选的点位也会在加载时取得状态。

大地图图标、重叠点位菜单和详情标题分别显示对勾或状态文字。手动隐藏由 `IsHidden` 控制，继续使用 `User/MapMask/` 下的来源状态文件。隐藏时图标和对勾一起淡化。恢复显示保留拾取记录。小地图负责定位，绿色对勾只绘制在大地图。

| 现象 | 核查方法 |
| --- | --- |
| 神瞳没有记录 | 确认主界面能定位，核对游戏语言、左侧获得文字和 OCR 分数。调试日志中搜索“识别神瞳获得列表失败” |
| 有宝箱提示但没有记录 | 确认自动拾取规则实际放行该名称，检查交互后 1 秒内是否有成功定位的截图 |
| 已识别但未匹配 | 检查数据源标签、点位接口与距离上限。调试日志中搜索“当前位置附近找到”，警告日志中搜索“地图遮罩记录” |
| 已写入但看不到对勾 | 从“地图遮罩已记录”日志取点位 ID，对照导出记录中的来源、地图和当前账号，确认大地图遮罩已打开并勾选对应类型 |
| 切换账号或重启后进度为空 | 检查运行账号目录及数据源键。若日志提示“读取地图拾取记录失败”，核对文件内容与目录访问权限 |

## 6. 文件变更清单

以 `68f4c8d` 为基线，功能实现涉及 14 个修改文件和 4 个新增文件。下表中的应用代码路径相对于 `BetterGenshinImpact/`，测试文件位于 `Test/BetterGenshinImpact.UnitTest/`。

| 操作 | 文件 | 职责与改动 |
| --- | --- | --- |
| 修改 | [App.xaml.cs](../../BetterGenshinImpact/App.xaml.cs) | 注册单例 `MapPickupService`，复用现有地图点位服务与全局 OCR 代理。 |
| 修改 | [GameTask/TaskTriggerDispatcher.cs](../../BetterGenshinImpact/GameTask/TaskTriggerDispatcher.cs) | 构造注入记录服务，启动截图会话时传给触发器工厂。 |
| 修改 | [GameTask/GameTaskManager.cs](../../BetterGenshinImpact/GameTask/GameTaskManager.cs) | 扩展 `CreateTriggers` 的参数，把记录服务交给 `MapMaskTrigger`。 |
| 修改 | [GameTask/CaptureContent.cs](../../BetterGenshinImpact/GameTask/CaptureContent.cs) | 新增可空的帧内交互名 `AutoPickText`。 |
| 修改 | [GameTask/AutoPick/AutoPickTrigger.cs](../../BetterGenshinImpact/GameTask/AutoPick/AutoPickTrigger.cs) | 抽取 `Interact`，在按键返回后传递物品名或校正后的白名单名称。 |
| 修改 | [GameTask/MapMask/MapMaskConfig.cs](../../BetterGenshinImpact/GameTask/MapMask/MapMaskConfig.cs) | 增加账号级开关，集中生成数据源键，修正配置类注释。 |
| 修改 | [GameTask/MapMask/MapMaskTrigger.cs](../../BetterGenshinImpact/GameTask/MapMask/MapMaskTrigger.cs) | 管理识别会话，在定位节流前接收交互，将会话、地图、坐标与截图时间配对。构造函数的记录服务参数可省略，兼容已有调用。 |
| 新增 | [GameTask/MapMask/MapPickupSession.cs](../../BetterGenshinImpact/GameTask/MapMask/MapPickupSession.cs) | 管理交互队列、OCR 裁剪和后台识别、连续提示去重与会话有效性。 |
| 新增 | [GameTask/MapMask/MapPickupItem.cs](../../BetterGenshinImpact/GameTask/MapMask/MapPickupItem.cs) | 维护物品与官方标签的映射，解析两类游戏文本，匹配各数据源标签。 |
| 新增 | [GameTask/MapMask/MapPickupService.cs](../../BetterGenshinImpact/GameTask/MapMask/MapPickupService.cs) | 定义 `MapPickupRecord`，负责查询、最近点计算、去重、读写、导出及变更通知。 |
| 修改 | [GameTask/I18n/GameTextKeys.cs](../../BetterGenshinImpact/GameTask/I18n/GameTextKeys.cs) | 新增 `GameTextKeys.MapPickup` 下的 17 个游戏文本键。 |
| 修改 | [GameTask/I18n/zh-Hans.json](../../BetterGenshinImpact/GameTask/I18n/zh-Hans.json) | 提供上述键对应的简体中文游戏文本。 |
| 修改 | [Model/MaskMap/MaskMapPoint.cs](../../BetterGenshinImpact/Model/MaskMap/MaskMapPoint.cs) | 增加展示属性 `PickupStatus`，空字符串表示无记录。 |
| 修改 | [ViewModel/MaskWindowViewModel.cs](../../BetterGenshinImpact/ViewModel/MaskWindowViewModel.cs) | 订阅记录变更和账号切换，加载点位时回填状态，更新详情标题，复用数据源键。 |
| 修改 | [View/Controls/PointsCanvas.cs](../../BetterGenshinImpact/View/Controls/PointsCanvas.cs) | 在大地图绘制绿色对勾，给重叠点位菜单附加状态。 |
| 修改 | [View/Pages/TriggerSettingsPage.xaml](../../BetterGenshinImpact/View/Pages/TriggerSettingsPage.xaml) | 新增同风格设置行，将总开关的启用条件移到各子开关，使导出和轨迹目录按钮可独立使用。 |
| 修改 | [ViewModel/Pages/TriggerSettingsPageViewModel.cs](../../BetterGenshinImpact/ViewModel/Pages/TriggerSettingsPageViewModel.cs) | 注入服务，新增 `ExportMapPickupsCommand`，处理保存对话框和成功、失败提示。 |
| 新增 | [MapPickupTests.cs](../../Test/BetterGenshinImpact.UnitTest/GameTaskTests/MapMaskTests/MapPickupTests.cs) | 新增文本、来源、距离、去重、重载、账号隔离与 JSON 导出回归用例。 |

## 7. 验证与复现

### 7.1 仓库内的回归测试

Windows 下使用 x64 .NET 10 SDK 和 Windows SDK 10.0.22621.0。在仓库根目录执行下列 PowerShell 命令。首次运行若缺少 `Test/BetterGenshinImpact.UnitTest/Assets/MapMask`，先执行 `git submodule update --init --depth 1 -- Test/BetterGenshinImpact.UnitTest/Assets`，其中包含地图锚点和截图样本。

```powershell
$dotnet = 'C:\Program Files\dotnet\dotnet.exe'
& $dotnet msbuild BetterGenshinImpact.sln -restore -p:Configuration=Debug -nologo -tl:off -clp:ErrorsOnly
if ($LASTEXITCODE -ne 0) { throw 'Debug 构建失败' }

$assembly = 'Test\BetterGenshinImpact.UnitTest\bin\Debug\net10.0-windows10.0.22621.0\BetterGenshinImpact.UnitTest.dll'
$cases = @(
    'MapPickupTests'
    'GameTextServiceTests'
    'MaskMapPointServiceTests'
    'MapTrackRecorderTests'
    'MapTrackSamplerTests'
    'MapTrackTriggerTests'
    'MiniMapViewportTests'
    'AutoPickTests'
    'GameWebMapCoordinateConverterTests'
    'MaskWindowMapStateTests'
    'ServiceTests.SettingSearch'
)
$filter = ($cases | ForEach-Object { "FullyQualifiedName~$_" }) -join '|'
& $dotnet vstest $assembly "--TestCaseFilter:$filter"
```

该筛选范围内 **132 项通过，0 项失败，0 项跳过**。其中 `MapPickupTests` 提供 13 个用例，覆盖文本正反例、不同来源的标签、同品质最近点、过远或失效结果、重复记录、重新读取、账号及地图隔离、导出后反序列化。其余用例覆盖已有定位、轨迹、拾取、遮罩状态、游戏词表与设置搜索。

### 7.2 本次开发期间的独立回放

下列检查使用临时测试代码，已在验收后移除。上面的回归命令只执行仓库保留的测试。

| 场景 | 输入与观察结果 |
| --- | --- |
| 月神瞳截图 | 将提供的 2560 × 1440 截图按正常流程缩放，PP-OCRv6 读到 `散失的月神瞳1`。模板定位得到角色坐标约 `(9466.775, 5506.647)`，从米游社 197 个候选中选中 `92921`，距离约 5.43。关闭小地图显示时，完整触发器回放仍成功写入并导出一条记录 |
| 精致宝箱交互 | 查询米游社 1131 个精致宝箱点位，以 `106930` 的坐标模拟角色位置，输入过期的普通宝箱交互和连续两次精致宝箱交互。最终只写入 `106930`，标签为 `44` |
| 设置界面 | 在 WPF 的 STA 线程中单独实例化新增设置行，验证布局、总开关对记录开关的控制、双向绑定和导出命令绑定 |

### 7.3 待游戏内验收

- 在实际游戏中分别拾取神瞳和自动开启宝箱，核对游戏结果、日志点位 ID、对勾与导出记录，尤其关注交互被打断的情况。
- 在上下层重叠、同品质宝箱密集和不同宽高比的场景中，检查二维距离与裁剪范围是否会造成误标或漏记。
- 使用空荧酒馆和 HoYoLAB 实际采集，切换来源、语言和账号后再切回，核对历史进度。当前真实点位回放覆盖米游社，另外两个来源已做标签匹配测试。
