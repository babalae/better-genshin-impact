# 设计文档 / ADR

本目录存放设计文档与架构决策记录（Architecture Decision Record）。

每份 ADR 建议记录：背景、备选方案、决策结果，以及取舍原因。

## 文档列表

- [Pulonia 任务系统概要设计](pulonia/README.md)（用户故事见 [pulonia/requirements.md](pulonia/requirements.md)，进度见 [pulonia/roadmap.md](pulonia/roadmap.md)；旧入口 [automation-system.md](automation-system.md) 保留为跳转页）
- [三种实例的能力边界与 IPC 规划](instance-capability-boundaries.md)（现状核对与后续规划）
- [实例、账户、配置与路线 CD 统筹设计](instance-account-model.md)（第 4 版，已实施，待用户验收；账户归入 Pulonia，由游戏画面的 UID 决定；账本改为按账户存放的完成记录；各实例自己协调运行，主实例一步下发；触发器按执行实例触发）
- [以账号为中心：多账号、多配置与多开的重新设计](account-first.md)（第 2 版，方向已确认，第 1 步“设置按账号保存”已实现待验收；界面只保留“账号”和“计划”，设置跟着账号走，本机、桌面分身、云原神是账号的“在哪里玩”；只有一个主窗口，计划可为多个账号同时或依次运行，对外接口改为单一地址；取代统筹设计、核心概念、能力边界、IPC 和外部接口中冲突的部分；含界面图）
- [Pulonia 核心概念简化：账户、任务、游戏实例](core-concepts.md)（概要设计第 2 版，已于 2026-12-18 实施，待用户验收；运行开始时由游戏右下角的 UID 决定账户，删除“实例当前账户”及其比对、提示和检查；标题栏账户徽标与子实例图标合并为胶囊；统筹设计已同步为第 4 版）
- [BetterGI 多实例命名管道协议](multi-instance-ipc.md)
- [BetterGI 输入层 InputHub 设计](input-hub.md)
- [键鼠监听与热键重构](input-monitor-hotkey.md)（第 1 版，待确认；全局钩子收归 `GlobalInputMonitor`，热键收归 `HotkeyService`，键鼠监听支持组合键，热键输入控件改造）
- [遮罩窗口（MaskWindow）统一设计](mask-window.md)
- [小地图分层 SIFT 与区域分类定位设计](minimap-layered-sift.md)（第 1 版，主程序已实施，待游戏内验收）
- [地图遮罩支持独立地图设计](map-mask-scenes.md)（第 2 版，已实施，待游戏内验收；含米游社、HoYoLAB、空荧酒馆的接口梳理与 7 张地图的坐标换算参数，大地图用特征匹配识别所属地图，小地图用区域分类模型识别）
- [配置持久化链路（AllConfig 保存）优化](config-persistence.md)
- [实时触发器生命周期与启停设计](realtime-trigger.md)
- [TaskTriggerDispatcher 依赖注入改造设计](task-trigger-dispatcher-di.md)
- [移除 TaskContext：按生命周期显式传递 GameRuntime](task-context-removal.md)
- [BetterGI 外部访问服务设计](external-access.md)
- [外部接口（HTTP / MCP）对接范围](external-api.md)（第 5 版，三批接口均已实现，未在真实环境验收；对接用的[接口文档](../api/external-api.md)含示例 JSON；每个实例各有一套接口，子实例端口自动分配，经主实例发现；主实例可以新建、启动、删除子实例，接口就绪后直接调用子实例；操作与传输方式无关，HTTP、MCP 共用；分三批实现）
- [独立任务合同重构：ISoloTask 泛型化](task-contract.md)（核心迁移已完成，统一会话租约待实施；2026-10-24 核对）
- [自动战斗策略统一：策略模型、键鼠录制实现与策略选择控件](auto-fight-strategy.md)（第 3 版，已确认）
- [树脂使用设置统一：弹窗界面、参数合同与任务适配](resin-usage-settings.md)（第 3 版，已实施，待界面与游戏内验收）
- [战斗队伍：统一秘境、首领、幽境危战、地脉花的队伍与战斗设置](combat-team.md)（第 2 版，已实施，待界面与游戏内验收）
- [基础设施统一：WebView2、网络与下载、缓存、临时文件](infrastructure-foundation.md)（第 2 版，已确认，待实施）
- [JS 脚本自定义 HTML 设置页](js-script-html-settings.md)（第 3 版，已在 `feat/js-html-settings` 分支实现，待界面验收）
- [悬浮小窗（攻略小窗）](guide-window.md)（第 2 版，已确认，实施中；首版代码已完成，待游戏内验证）
- [视频跟跑：识别小窗视频的路线，画到地图遮罩](guide-route.md)（第 3 版，实时跟跑已实现，待游戏内验收；拦截 B 站播放器的视频数据提前识别小地图，最多领先约 74 秒，拖动进度条后跟着读新的流；代码集中在 `BetterGenshinImpact/GuideRoute/`；离线生成带版本号的全程路线 JSON 已实现，待登录后验收）
- [轨迹记录与上传：用小地图记录玩家走过的路线](map-track.md)（第 3 版，第一期已实现，待游戏内验收；地图遮罩的新开关，把位置、时间和跳跃、攀爬、飞行写入 `User/MapTrack` 下的 JSONL 文件，纳入存储空间；上传为第二期，默认关闭，服务端推荐 Cloudflare Worker + R2）
- [自动剧情选项去重：选过的选项不再重复点](auto-skip-chosen-options.md)（第 1 版，待确认，未实施；一次对话内自动选过的选项记下来，再次出现时改选没选过的，解决回到同一菜单的死循环；明确指定的选项不去重，后台模式放在第二期）
- [屏幕指引：在屏幕四周指出视频人物的方向和距离](guide-pointer.md)（第 2 版，已实现，待游戏内验收；视频跟跑的衍生功能，镜头朝向从小地图识别，目标位置优先用跟跑的定位结果，失败时用两张小地图直接匹配兜底；含识别率与匹配距离的实测数据）
- [自动配音优化](questvoice-simplification.md)（第 4 版，已实施，待游戏内验收；入口并入实时触发页，OCR 直接使用全局 OCR 及其配置）
- [插件系统与 OCR 模型插件化](plugin-system.md)（第 2 版，部分实施；可插拔机制、插件宿主、插件页、插件设置界面已实现，主程序只保留 PP-OCRv6，其他模型作为 6 个插件在 `bettergi-plugins` 仓库中；传送任务抽出接口 `ITpTask`，经可插拔能力 `ITpTaskFactory` 创建，PR #3697 的实验传送作为插件提供完整实现；自动拾取的文字识别抽出接口 `IPickTextRecognizer`，Yap 移到插件 `yap_pick`；待界面与游戏内验收）
- [插件页改版与插件商店](plugin-store.md)（第 3 版，已实现，插件仓库的索引与 CI 在 bettergi-plugins；插件有图标与封面，卡片网格展示，分“已安装”“商店”两个标签，功能选择放在插件详情页；商店从 JSON 索引拉取，内置 CNB、GitHub 两个官方源并支持自定义源，安装包可来自 Release 或 NuGet；取代 plugin-system.md 中未实现的 NuGet 浏览与检查更新）
- [补丁插件：让插件修改 BetterGI 的任意代码](patch-plugin.md)（第 2 版，已实现，待真实启动验收；用 Harmony 在运行时修改主程序方法，作为现有插件的一种，在启动最早期加载，启用和停用重启后生效，启动失败时自动进入安全模式；依赖“单文件 exe + 自带 `dotnet\` 运行时”的发布形式，含全方法扫描等实测数据）
- [界面语言插件化](ui-language-plugin.md)（第 1 版，已实施，待界面验收；插件用程序集特性 `[assembly: UiLanguage]` 声明界面语言并可覆盖内置语言，意大利语迁移为 `bettergi-plugins` 中的 `lang_it` 插件）
- [按键宏：不识图的键鼠宏](key-macro.md)（第 2 版，已确认，第一期实施中，2026-10-31；每个宏保存为 `User/BgiMacro` 下的一个 txt，单独绑定快捷键，支持单次、按住循环、切换循环；只有基础键鼠指令和 wait，解析与执行独立于战斗策略；提供步骤视图和带高亮、补全、实时校验的脚本视图）
- [滚轮拾取：在多个 F 选项中选中白名单物品](scroll-pick.md)（第 3 版，已实现，待游戏内验收；地图追踪始终启用，普通实时触发由开关决定，默认关闭；当前行不该拾取时按固定行距识别其余各行，用滚轮选中后重新识别再拾取；含行距与识别耗时的实测数据）
- [地图追踪卡死脱困重写](pathing-unstuck.md)（第 3 版，已实现，待游戏内验收；完全移除 `TrapEscaper`，改为进度监测、逐级绕行并验证结果，按路径点计数；含等待时间初始值与移除清单）
- [快速运行：搜到就能跑的素材与脚本入口](quick-run.md)（第 3 版，设计已确认，第一批已实现待验收；新增「快速运行」页，按角色、武器、材料、秘境、首领、脚本搜索并直接运行，不用先建计划；第一次运行引导选择队伍；含界面图）
- [快速查找：一个窗口，找到就打开](command-palette.md)（已实现，待验收；标题栏按钮打开的查找窗口，形式参考 VS Code 命令面板；首期可找设置项、页面和快捷键，支持口语说法，选中后切页、展开卡片、滚动并高亮；含新增设置项的写法要求和加入新内容的方式）
- [AI 助手：对话即可运行、配置和排查 BetterGI](ai-agent.md)（第 3 版，第一期已实现，待真实环境验收；基于 Microsoft Agent Framework，工具来自现有对外操作，能读取当前版本源码，改动先由用户确认；含界面图）
- [BetterGI 作为操作器：看画面和操作键鼠的底层能力](game-operator.md)（第 1 版，已实现，待真实环境验收；统计开发功能时常用的底层能力，把截图、识别文字、找图、取色、切换前台和键鼠操作开放给 AI 助手、MCP 和 HTTP；坐标统一为 1920×1080）
- [游戏文本多语言（GameText）改造设计](game-text-i18n.md)
