# 战斗队伍：统一秘境、首领、幽境危战、地脉花的队伍与战斗设置

状态：第 1 版（2026-12-19），待确认，未实施。  
相关文档：[树脂使用设置统一](resin-usage-settings.md) · [自动战斗策略统一](auto-fight-strategy.md) · [独立任务合同](task-contract.md) · [Pulonia 概要设计](pulonia/README.md) · [Pulonia 体力计划](pulonia/roadmap.md#体力计划步骤-11)

## 1. 结论

- **队伍和打法只设置一次。** 新增“战斗队伍”：游戏内队伍名、战斗策略和少量打法放在一起，起一个名字。秘境、首领、幽境危战、地脉花只选用哪个战斗队伍，不再各填一遍。
- **大多数人只改一处。** 程序自带一个“默认队伍”。新一条龙和任务计划默认都用它，把它的队伍名和策略改成自己的，所有战斗任务就都生效。
- **三层取值，就近优先**：任务自己选的 → 计划的默认战斗队伍 → 全局默认战斗队伍。任务也可以“单独设置”，不引用任何战斗队伍。
- **参数合同只有一个字段。** 四个任务现有的四种队伍字段、四种策略字段和两份内嵌战斗配置，合并为 `combat`。JS 的旧属性名继续可用。
- **执行层只有一处生成战斗参数。** 四个任务各自拼装 `AutoFightParam`、运行中替换全局配置的做法全部去掉。
- **体力计划最后接入。** 它正在修改，本设计不动它的文件；第 1 步可以与它并行，第 2 步起要等它合入（第 9 节）。

范围：新一条龙、任务计划。旧一条龙、旧调度器不改；独立任务页本期不改（第 3 节）。

## 2. 现状与问题

### 2.1 同一件事有多种写法

| 任务 | 队伍 | 战斗策略 | 超时 | 内嵌战斗配置 |
| --- | --- | --- | --- | --- |
| 自动秘境 | `party_name` | `combat_strategy_path` | JSON、键鼠固定 600 秒 | 无 |
| 自动首领讨伐 | `team_name` | `strategy_name` 加 `combat_strategy_path`，路径非空时优先 | `timeout`，默认 240 | `fight_config`，整份自动战斗配置 |
| 自动幽境危战 | `fight_team_name` | `strategy_name` 加 `combat_script_bag_path`，路径非空时优先 | JSON、键鼠固定 600 秒 | 无 |
| 自动地脉花 | `team`、`friendship_team` | `fight_config.strategy_name`，为空时复制全局配置 | `timeout` 和 `fight_config.timeout` 两个 | `fight_config`，28 项 |
| 体力计划 | 上面四种各嵌一份 | 同左 | 同左 | 同左 |

用户看到的是：

- 一条龙里有四个战斗任务，同一个队伍名和策略要填四遍；换一次队伍要改四处，体力计划里再改四处。
- 地脉花的专属设置只有“跳过准备流程”和“树脂使用”两项，队伍和策略要到“更多任务设置”里，从几十项中找。
- 给小号另建一条龙时，上面的内容全部重来。

### 2.2 设置不生效或互相影响

以下都是读代码得出的，没有运行验证。

| # | 问题 | 位置 |
| --- | --- | --- |
| 1 | 首领用 JSON 或键鼠策略时，任务里的 `fight_config` 不生效，用的是全局配置 | `AutoBossTask.StartEntryFight` |
| 2 | 自动连招的索敌开关和结束检测只读全局配置，调用方传入的参数无效 | `AutoComboRunTask.cs:137`、`:352` |
| 3 | 地脉花战斗期间把 `AllConfig.AutoFightConfig` 整个换掉，结束再换回 | `AutoLeyLineOutcropTask.cs:1540` |
| 4 | 地脉花参数直接引用全局的 `FightConfig` 对象。策略为空时，第一次运行就把当时的自动战斗配置写进去，之后不再跟随 | `AutoLeyLineOutcropParam.cs:164`、`AutoLeyLineOutcropTask.cs:1554` |
| 5 | 共享设置“强制指定队伍角色”（`fight.team_names`）没有代码读取；独立任务页对应的输入框也已注释掉 | `PuloniaSettingCatalog.cs:183` |
| 6 | 计划节点的默认队伍和策略来自独立任务页的全局配置，而且只在程序启动时读一次。改了独立任务页，要重启才影响计划 | `PuloniaSoloTaskExecutor.cs:203` |
| 7 | 独立任务页的“自动战斗”和“自动秘境”绑定同一个策略字段，改一个，另一个也变 | `TaskSettingsPage.xaml:430`、`:1367` |

## 3. 目标与范围

目标（对应用户故事 US-04、US-09、US-11）：

1. 只有一支队伍的用户，设置一次就够。
2. 个别任务换队伍（例如用雷抗队打首领），在任务上选一下，不用重填策略和打法。
3. 多个账号各建一条龙时，每个配置选自己的默认战斗队伍。
4. 看得出每个任务实际用哪支队伍、从哪里来。

本期范围：

| 内容 | 本期 |
| --- | --- |
| 新一条龙、任务计划：秘境、首领、幽境危战、地脉花 | 做 |
| 体力计划的四个子任务 | 做，排在体力计划当前修改合入之后 |
| 四个任务的执行层 | 做 |
| 从旧一条龙导入 | 做，导入时生成战斗队伍 |
| 地图追踪、JS、独立的“自动战斗”任务 | 仍用共享设置和自己的参数；只在共享设置里提供“从战斗队伍填入” |
| 独立任务页 | 不做。界面和全局配置不变，问题 7 留到它单独改版时处理 |
| 旧一条龙、旧调度器 | 不做 |

## 4. 概念与规则

### 4.1 按“什么时候会改”划分设置

| 类别 | 内容 | 放在哪里 |
| --- | --- | --- |
| 打什么 | 秘境、首领、地脉花类型与国家、危战首领 | 任务卡片，始终可见 |
| **谁去打** | 队伍、策略、打法 | **战斗队伍**，任务只选择 |
| 花多少 | 树脂 | “树脂使用”卡片，已统一，不动 |
| 打完做什么 | 分解圣遗物、识别奖励、返回神像 | 任务卡片，排在后面 |
| 适配这台电脑 | 小步伐、步行到钥匙、左右移动次数、战斗结束延时 | “高级设置” |

### 4.2 战斗队伍包含什么

| 项 | 说明 |
| --- | --- |
| 名称 | 例如“主队”“雷抗队”，不重复 |
| 游戏内队伍名 | 为空时不切换队伍，用当前队伍 |
| 战斗策略 | 自动选择、txt、JSON、自动连招、键鼠录制；默认“根据队伍自动选择” |
| 打法（可选，默认折叠） | 盾奶位及其选项、按 CD 跳过出招。都与具体队伍绑定，换队就要换 |

不包含：

- **结束检测、敌人识别、游泳检测**：与截图和电脑有关，与队伍无关，仍用全局自动战斗配置。
- **拾取**：四个任务的奖励各有领取流程，现在就关闭了战后拾取。
- **战斗超时**：首领默认 240 秒，地脉花默认 120 秒，同一支队伍在不同任务里需要的上限不同，留在任务里。
- **强制指定队伍角色**：独立任务页的入口已经停用，不带进新模型，并删除无效的共享设置项。读取设置方案时会校验设置项，所以填过这一项的方案要先清掉它。
- **好感队**：只有地脉花领奖时用，留在地脉花任务里。

### 4.3 默认队伍

- 战斗队伍目录至少有一支队伍，并且始终有且只有一支是全局默认。
- 首次使用时自动建立“默认队伍”：不切换队伍、根据队伍自动选择策略。用户什么都不设置时，行为就是“用当前队伍打”。
- 默认队伍可以改名，改名后与普通队伍没有区别。不能删除当前的全局默认，要先把别的队伍设为默认。

### 4.4 取值规则

一个任务使用的战斗设置，取下面第一个有值的：

1. 任务上的选择：某个战斗队伍，或“单独设置”。
2. 任务所在计划的默认战斗队伍。
3. 该计划被其他计划引用时，外层计划的默认战斗队伍，由内到外。
4. 全局默认战斗队伍。

取到哪一层就**整份使用**，不逐项合并。例如任务选了“雷抗队”，盾奶位也用雷抗队的；雷抗队没填盾奶位就是不用，不会去取默认队伍的。这样看队伍名就知道全部设置。

分组不能指定战斗队伍。需要一批任务换队时，给这些任务分别选择，或拆成另一份计划再引用。

### 4.5 与共享设置的关系

| | 共享设置、设置方案 | 战斗队伍 |
| --- | --- | --- |
| 作用于 | 地图追踪、JS、键鼠录制、Shell | 秘境、首领、幽境危战、地脉花、体力计划 |
| 传递方式 | 沿任务树逐层继承，可逐项覆盖 | 只有计划默认和任务选择，整份使用 |

两者不合并。共享设置里还有行走、赶路、食物等内容，分组上为采集设置的队伍会一路传给其下的任务；roadmap 已经决定不把队伍和战斗策略绑定给独立任务，避免采集队被带进秘境。本设计遵守这条决定。

为了少填一遍，共享设置的“战斗”部分增加“从战斗队伍填入…”，一次性复制队伍名、策略和打法，之后互不影响。

## 5. 数据模型

### 5.1 分层

`GameTask` 只认识具体的战斗设置，不知道“战斗队伍”和它的 ID；引用由 Pulonia 在运行准备时换成具体的值。

```text
战斗队伍目录（Pulonia）         计划节点参数 combat
        │                         │ 引用 / 单独设置 / 未填
        └──── 运行准备时展开 ──────┘
                    │ 具体的值
                    ▼
        CombatSetup（GameTask 入参）
                    │
                    ▼
        AutoFightParamFactory ──→ AutoFightEntryTask
```

### 5.2 入参 `CombatSetup`

新增 `GameTask/Common/Combat/CombatSetup.cs`，与 `ResinUsage` 同类：

```csharp
/// <summary>一次挑战使用的队伍、战斗策略和打法；由任务入参携带，不含任何引用。</summary>
public sealed record CombatSetup
{
    /// <summary>游戏内队伍名称；为空时不切换队伍。</summary>
    public string PartyName { get; init; } = string.Empty;
    /// <summary>战斗策略，取值规则见 CombatStrategyResolver。</summary>
    public string Strategy { get; init; } = CombatStrategyResolver.AutoSelectName;
    /// <summary>按 CD 跳过出招的角色与秒数，格式与自动战斗配置相同。</summary>
    public string ActionSchedulerByCd { get; init; } = string.Empty;
    /// <summary>盾奶位编号 1–4，战斗中优先释放该角色的技能；为空时不使用。</summary>
    public string GuardianAvatar { get; init; } = string.Empty;
    /// <summary>盾奶位的元素战技是否长按。</summary>
    public bool GuardianAvatarHold { get; init; }
    /// <summary>盾奶位自动释放元素战技，不再执行该角色的策略。</summary>
    public bool GuardianCombatSkip { get; init; }
    /// <summary>盾奶位自动释放元素爆发，不再执行该角色的策略。</summary>
    public bool GuardianBurstEnabled { get; init; }
}
```

四个任务参数各增加 `public CombatSetup Combat { get; set; } = new();`，JSON 字段名为 `combat`。

### 5.3 参数变化

| 任务 | 删除的 JSON 字段 | 保留并调整 |
| --- | --- | --- |
| 自动秘境 | `party_name`、`combat_strategy_path` | 无 |
| 自动首领讨伐 | `team_name`、`strategy_name`、`combat_strategy_path`、`fight_config` | `timeout` 保留 |
| 自动幽境危战 | `fight_team_name`、`strategy_name`、`combat_script_bag_path` | 无 |
| 自动地脉花 | `team`、`fight_config` | `timeout` 成为唯一的超时；`friendship_team` 保留；原 `fight_config` 里只有地脉花使用的 5 项提为顶层：`seek_enemy_enabled`、`seek_enemy_interval_seconds`、`seek_enemy_rotary_factor`、`kazuha_pickup_enabled`、`qin_double_pick_up` |

首领原来可以在任务里单独改结束检测、敌人识别和游泳检测，合并后统一用全局自动战斗配置。地脉花只少了单独的游泳检测：它的结束检测一直由任务关闭，填了也不生效。以后“独立任务接入共享设置”完成时，再由共享设置按计划覆盖。

### 5.4 能力声明

每个任务声明一个静态的 `CombatSetupCapability`，供界面提示和入口校验使用，做法与 `ResinUsageCapability` 相同。它包含两项：允许的策略类型、盾奶位是否生效。

各任务实际支持的情况：

| 任务 | 策略类型 | 盾奶位 | 按 CD 跳过出招 |
| --- | --- | --- | --- |
| 自动秘境 | 全部 | 不生效 | 不跳过出招，只作为战技冷却秒数 |
| 自动首领讨伐 | 除自动连招外 | txt、自动选择时生效 | txt、自动选择时生效；JSON 只作为冷却秒数 |
| 自动幽境危战 | 除自动连招外 | 不生效 | 同自动秘境 |
| 自动地脉花 | 除自动连招外 | txt、自动选择时生效 | 同自动首领讨伐 |

秘境和危战的 txt 策略走任务自己的出招循环，不经过自动战斗，所以盾奶位不生效。把这两个循环并入 `AutoFightEntryTask` 能让打法处处生效，但会改变现有出招行为，需要单独在游戏内验证，本期不做。界面按上表写明范围，不让用户以为设置了就有效。

### 5.5 战斗队伍目录

单个文件 `User/Pulonia/combat-teams.json`，做法与账户目录 `accounts.json` 相同：带修订号、写锁内原子替换，首次读取时在写锁内建立并保存，主实例与子实例共用。

```json
{
  "schema_version": 1,
  "revision": 3,
  "default_team_id": "cbt_4f2k9d7m1q8s3x6a",
  "teams": [
    {
      "id": "cbt_4f2k9d7m1q8s3x6a",
      "name": "主队",
      "setup": { "party_name": "主力", "strategy": "根据队伍自动选择" }
    }
  ]
}
```

- 列表顺序就是界面显示顺序。`PuloniaId` 增加 `NewCombatTeamId()`，前缀 `cbt`。
- 保存前校验：名称非空且不重复、默认队伍存在、盾奶位为空或 1–4。策略文件不存在只提示，不阻止保存，因为文件可能稍后才放进来。
- 删除前检查所有计划：计划默认或任何节点参数引用了它，就拒绝删除并列出计划名，与设置方案一致。

### 5.6 计划与节点

**计划**：`PuloniaTaskPlan` 增加 `combat_team_id`，可空，空表示使用全局默认（被引用时先看外层计划）。

**节点**：选择写在参数的 `combat` 字段，不给 `PuloniaTask` 加新字段。这样撤销、自动保存、复制粘贴和体力计划的嵌套参数都沿用现有机制。

| 节点参数 | 含义 |
| --- | --- |
| 没有 `combat`，或为 `null` | 使用默认 |
| `"combat": { "team_id": "cbt_…" }` | 使用指定的战斗队伍 |
| `"combat": { "party_name": "…", "strategy": "…" }` | 单独设置，不受任何战斗队伍影响 |

能力定义的调整：

- `PuloniaTaskDefinition` 增加 `CombatSetupPaths`，列出参数中 `CombatSetup` 的位置，由 `PuloniaSoloTaskSchema` 扫描参数类型得到。秘境是 `combat`；体力计划会自动得到 `domain.param.combat` 等四处。参数 Schema 只支持固定的关键字，因此不用 `x-` 标记。
- 在这些位置的 Schema 中补一个 `team_id` 字符串属性。
- 从默认参数中去掉这些位置。计划的队伍和策略从此与独立任务页无关，问题 6 中的这部分随之消失。

### 5.7 运行准备与快照

新增纯函数 `PuloniaCombatTeamResolver`，在 `PuloniaParameterResolver` 得到有效参数之后、Schema 校验之前执行：

1. 对 `CombatSetupPaths` 中的每个位置按 4.4 取值，用完整的 `CombatSetup` 写回，不再含 `team_id`。
2. 来源写入 `parameter_sources`，键为参数路径，值为 `combat_team/plan/主队` 这样的文本。记名称而不是 ID，队伍之后改名或删除，历史仍然可读。
3. 引用的队伍不存在时直接报错，运行不入队，与设置方案缺失的处理一致。

`PuloniaTaskBuilder` 在一次准备中只读一次目录；进入被引用计划时，把 `目标计划.CombatTeamId ?? 外层结果` 传下去。运行预览与实际运行走同一条路径。

快照结构不变：具体的值已经在任务参数里，之后修改战斗队伍不影响已排队或正在运行的任务。

计划格式版本从 5 升到 6。按 roadmap 的规则，开发期不写升级代码，旧计划需要重建或重新导入。

## 6. 执行层

### 6.1 统一生成战斗参数

新增 `GameTask/Common/Combat/AutoFightParamFactory.cs`，只有一个方法：

```csharp
/// <summary>由战斗设置生成自动战斗参数；其余项取全局自动战斗配置，不修改任何传入对象。</summary>
/// <param name="setup">本次挑战的队伍、策略和打法。</param>
/// <param name="config">提供结束检测、识别等与队伍无关的设置。</param>
/// <param name="finish">战斗由谁判定结束。</param>
/// <param name="timeoutSeconds">战斗超时，单位秒。</param>
public static AutoFightParam Create(CombatSetup setup, AutoFightConfig config, CombatFinishMode finish, int timeoutSeconds)
```

| `CombatFinishMode` | 使用者 | 效果 |
| --- | --- | --- |
| `SelfDetect` | 首领 | 用自动战斗自带的结束检测，关闭战后拾取 |
| `External` | 秘境、危战、地脉花 | 任务识别到结束后取消战斗，关闭自带检测和战后拾取 |

### 6.2 各任务的改动

| 任务 | 改动 |
| --- | --- |
| 首领 | `BuildAutoFightParamForBoss` 和 `StartEntryFight` 都改用工厂方法，JSON、键鼠与 txt 取值一致（问题 1） |
| 秘境、危战 | JSON、键鼠分支改用工厂方法。txt 分支保留自己的出招循环，队伍识别后调用现有的 `CombatScenes.UpdateActionSchedulerByCd` 写入冷却秒数 |
| 地脉花 | 删除 `UseLeyLineAutoFightConfigScope`、`BuildLeyLineAutoFightConfig` 和复制全局配置的逻辑（问题 3、4），超时只读 `timeout` |
| 自动连招 | 索敌开关和结束检测改读传入的 `AutoFightParam`（问题 2）。独立运行时参数本来就由全局配置生成，行为不变；地图追踪传入的共享设置从此生效 |
| JSON 策略 | 队伍识别后同样调用 `UpdateActionSchedulerByCd`，不再依赖全局配置 |

切换队伍的操作各任务不同：危战在活动界面选预设队伍，其余在主界面切换。保持各自实现，只统一读取 `Combat.PartyName`。

入口校验 `CombatSetup.Validate(capability)`：策略类型不支持时返回 `InvalidParameter`；策略不存在沿用 `StrategyNotFound`。地脉花配了好感队却没有战斗队伍名时，沿用现有报错。

### 6.3 JS 与独立任务页兼容

旧属性改为 `[JsonIgnore]` 的兼容属性，读写 `Combat`，名称和用法不变：

| 参数类 | 兼容属性 |
| --- | --- |
| `AutoDomainParam` | `PartyName`、`CombatStrategyPath` |
| `AutoBossParam` | `TeamName`、`StrategyName`、`CombatStrategyPath`、`SetCombatStrategyPath()`、`FightConfig` |
| `AutoStygianOnslaughtParam` | `FightTeamName`、`StrategyName`、`CombatScriptBagPath` |
| `AutoLeyLineOutcropParam` | `Team`、`FightConfig` |

- 无参构造仍从全局配置取默认值，盾奶位等打法取全局自动战斗配置；地脉花取自己的战斗配置，策略为空时取自动战斗配置。独立任务页、旧一条龙和 JS 因此不受影响，它们不使用战斗队伍目录。
- 首领和危战各有“策略名称”和“策略路径”两个属性，保持现有规则：显式设置过非空路径时以路径为准，否则以名称为准，结果写入 `Combat.Strategy`。两个属性的先后写入顺序不影响结果。
- `FightConfig` 在 JS 第一次读取或赋值时才建立，内容取自当前的 `Combat`。建立过的，任务入口以它为准：首领取其中的打法和其余战斗设置，地脉花取策略、打法和寻敌等专用项。计划参数不经过它。
- 只有 JSON 合同不兼容：直接传 JSON 的调用方要改用 `combat`。

## 7. 界面

新一条龙右侧设置区和任务计划的节点设置弹窗共用 `View/Pages/SoloTaskSettings` 下的同一套视图，改一处两边都生效。

### 7.1 任务卡片

四个任务原来的“队伍”和“战斗策略”两张卡片换成一张：

```text
┌──────────────────────────────────────────────────────┐
│ 战斗队伍                          [ 默认（主队） ▾ ]  │
│ 队伍：主力 · 策略：根据队伍自动选择                      │
└──────────────────────────────────────────────────────┘

下拉内容：
  默认（主队）
  ─────────
  主队
  雷抗队
  连招队            自动首领讨伐不支持自动连招（置灰）
  ─────────
  单独设置…
  管理战斗队伍…
```

- 第二行总是显示实际生效的设置，不需要打开就能核对。
- 选“单独设置…”打开编辑弹窗，初始内容是当前生效的设置。确定后卡片显示“单独设置”，旁边出现“编辑”按钮。弹窗里有“另存为战斗队伍”。
- 默认队伍的策略不受支持、策略文件不存在、地脉花配了好感队但战斗队伍没有队伍名时，在卡片内用警示色说明原因。

### 7.2 默认战斗队伍

- **新一条龙**：任务列表上方，与“运行于”同一区域，增加一行“默认战斗队伍 [ 主队 ▾ ]”。
- **任务计划**：计划工具栏，排在“运行账户”旁边。计划里没有战斗任务、也没有计划引用时不显示，避免采集类计划多出一项无关设置。
- 下拉第一项是“全局默认（主队）”，其后是各战斗队伍，最后是“管理战斗队伍…”。

### 7.3 管理窗口

`PuloniaCombatTeamManagerWindow`，布局沿用“设置方案”窗口：左侧列表，右侧编辑。

```text
┌ 战斗队伍 ───────────────────────────────────────── ✕ ┐
│ 主队      全局默认 │ 名称            [ 主队            ] │
│ 雷抗队             │ 游戏内队伍名     [ 主力            ] │
│ 连招队             │   留空时不切换队伍，使用当前队伍        │
│                    │ 战斗策略        [ 根据队伍自动选择 ▾ ] │
│                    │ ▸ 打法（可选）                       │
│                    │   盾奶位、按 CD 跳过出招               │
│ [新建][复制][删除]  │                                     │
│ [设为全局默认]      │ 使用此队伍的计划：一条龙、周末计划       │
├────────────────────┴─────────────────────────────────┤
│                              [保存] [放弃修改] [关闭]  │
└──────────────────────────────────────────────────────┘
```

- 打法展开后写明范围：“盾奶位只在首领讨伐和地脉花使用 txt 策略或自动选择时生效”。
- 单独设置的弹窗复用右侧编辑区，不含名称。
- 入口：任务卡片和默认战斗队伍的下拉、新一条龙和任务计划的菜单，紧挨“设置方案…”。

### 7.4 摘要与来源

| 位置 | 显示 |
| --- | --- |
| 任务列表、节点摘要 | “战斗队伍：雷抗队”；使用默认时“战斗队伍：主队（默认）”；单独设置时“战斗队伍：单独设置 · 主力” |
| 运行预览、高级设置的参数来源 | “主队，来自计划默认” |
| 运行日志 | 任务开始时输出队伍名、策略和来源 |

### 7.5 设置页分组

四个任务统一为同样的顺序，用户换一个任务也知道去哪里找：

| 分组 | 秘境 | 首领 | 幽境危战 | 地脉花 |
| --- | --- | --- | --- | --- |
| 打什么 | 秘境来源、秘境、周日奖励、培养计划 | 首领 | 首领序号 | **类型、国家** |
| 谁去打 | 战斗队伍 | 战斗队伍 | 战斗队伍 | 战斗队伍、**好感队** |
| 花多少 | 树脂使用 | 树脂使用、累计上限 | 树脂使用 | 树脂使用 |
| 打完做什么 | 分解圣遗物、奖励识别 | 返回神像、奖励识别 | 分解圣遗物 | **拾取掉落** |
| 更多（折叠） | 复活重试、自动吃药、材料目标 | 复活重试、战斗超时、材料目标 | 危战勋望目标 | 跳过准备流程、战斗超时、寻敌、材料目标 |

加粗的项现在只出现在地脉花的“更多任务设置”里，改为直接显示。

小步伐、步行到钥匙、左右移动次数、战斗结束延时属于“适配这台电脑”，从一条龙右侧移到节点的“高级设置”。没有单独设置时使用全局配置，并改为每次运行准备时读取，不再只在启动时读一次（问题 6 的其余部分）。

## 8. 从旧一条龙导入

旧一条龙的四个战斗任务各有队伍和策略。如果原样导成“单独设置”，用户导入后仍要维护四份，所以导入时直接整理成战斗队伍：

1. 每个战斗任务得到一份 `CombatSetup`。首领取自动战斗配置中的打法；地脉花取它自己战斗配置中的打法，策略为空时取自动战斗配置。
2. 内容相同的合并。目录里已有相同内容的队伍就直接引用，没有才新建；名称取游戏内队伍名，为空时取“当前队伍”，重名加序号。
3. 用得最多的一支设为该计划的默认战斗队伍，对应任务不再单独指定；其余任务引用各自的队伍。
4. 差异报告列出新建了哪些战斗队伍。首领的结束检测、识别设置和地脉花的游泳检测不再导入，同样写入报告。

转换器仍只返回结果、不写文件；`PuloniaTaskImportResult` 增加待新建的战斗队伍，由导入流程先保存它们，再保存计划。

## 9. 与体力计划的衔接

体力计划正在修改，截至 2026-12-19 有未提交的改动。本设计按它当前的形态写，实施前再核对一次。

**互不影响的部分**：`ResinPlanOptions`、`ResinPlanSchedule`、`ResinPlanBudget` 和预览只决定体力用在哪里，不涉及队伍与策略。战斗队伍不改变排程，排程也不需要知道战斗队伍。

**接入点**：

| 位置 | 接入方式 |
| --- | --- |
| `ResinPlanParam` | 不加字段。四个子任务参数里的 `combat` 随任务参数自动出现，未填时用计划默认 |
| 子任务参数构建（`BuildTrainingDomainParam` 等） | 不改。参数是整份复制的，`Combat` 会带过去 |
| `ResinPlanSubTaskSpec` | 删除 `StrategyField`、`StrategyMirrorField`、`ClearMirror` 及对应处理，它们只为两个策略字段的同步而存在；`SummaryFields` 改为显示战斗队伍 |
| 子任务“队伍与战斗”弹窗 | 队伍和策略字段换成同一张“战斗队伍”卡片 |

子任务弹窗现在直接编辑 JSON，不经过强类型转换。接入时要保持这一点，否则“使用默认”会被写成一份空的单独设置。

**结果**：体力计划通常不需要设置队伍，四个子任务都用计划默认；只给首领换队时，在首领子任务里选“雷抗队”即可。

**避免冲突**：下列文件同时在体力计划的改动中，第 2 步起才会涉及，必须等它合入后再改：

- `App.xaml.cs`
- `View/Pages/PuloniaOneDragonPage.xaml`、`ViewModel/Pages/PuloniaOneDragonViewModel.cs`
- `ViewModel/Pages/Pulonia/PuloniaTaskPlanDocumentViewModel.OneDragon.cs`
- `ViewModel/SoloTaskSettings/ResinPlan*.cs`
- `Docs/design/pulonia/roadmap.md`
- `Test/BetterGenshinImpact.UnitTest/Pulonia/PuloniaSoloTestDefinitions.cs`

## 10. 文件清单

| 层 | 新增 | 修改 |
| --- | --- | --- |
| GameTask | `Common/Combat/` 下的 `CombatSetup`、`CombatSetupCapability`、`CombatSetupText`（摘要文案）、`CombatFinishMode`、`AutoFightParamFactory` | 四个任务及其参数类、`AutoComboRunTask`、`AutoFightJsonTask` |
| Pulonia | `Models/PuloniaCombatTeam.cs`（队伍与目录）、`Services/PuloniaTaskStore.CombatTeams.cs`、`Services/PuloniaCombatTeamResolver.cs` | `PuloniaId`、`PuloniaTaskPlan`、`PuloniaTaskDefinition`、`PuloniaSoloTaskSchema`、`PuloniaSoloTaskExecutor`、`PuloniaTaskBuilder`、`PuloniaTaskValidator`、`PuloniaTaskFieldNames`、`PuloniaSettingCatalog`（删除 `team_names`）、`PuloniaTaskLegacyImporter`、`PuloniaTaskImportResult` |
| ViewModel | `Combat/CombatTeamEntryViewModel`（卡片）、`Combat/CombatSetupEditorViewModel`、`Windows/Pulonia/PuloniaCombatTeamManagerViewModel`、`Combat/ICombatTeamDialogs` | 四个 `*SettingsViewModel`、`PuloniaPlanEditingSession`、两个页面的 ViewModel |
| View | `Windows/Pulonia/PuloniaCombatTeamManagerWindow`、`Windows/Pulonia/CombatSetupDialog`、卡片模板 | 四个 `*SettingsView.xaml`、两个页面、共享设置编辑器 |

界面模板放在 `SoloTaskSettings` 的公共资源字典里，保证子视图独立构造时也能解析。

## 11. 分步实施

| 步骤 | 内容 | 能否与体力计划并行 | 用户能看到的变化 |
| --- | --- | --- | --- |
| 1 执行层 | `CombatSetup`、工厂方法，四个任务和自动连招改用。参数 JSON 和界面不变，由任务入口从旧字段得到 `CombatSetup` | 可以，不涉及它的文件 | 问题 1–4 修复 |
| 2 合同与存储 | 参数改为 `combat`，战斗队伍目录、展开、计划默认，计划格式升到 6，体力计划接入 | 等它合入 | 与第 3 步一起交付 |
| 3 界面与导入 | 任务卡片、默认战斗队伍、管理窗口、单独设置、摘要与来源、旧一条龙导入 | 等它合入 | 新一条龙、任务计划、体力计划都用上战斗队伍 |
| 4 整理 | 设置页分组、适配类设置移到高级、共享设置“从战斗队伍填入”、删除 `fight.team_names` | 等它合入 | 设置页变短，问题 5、6 修复 |

第 2 步单独合入会让设置页找不到队伍字段，所以第 2、3 步同一批提交。体力计划本次也会改动计划参数，如果两边时间接近，只升一次格式版本，用户只需要重建一次计划。

### 11.1 自动化测试

- **工厂方法**：四种策略类型与两种结束方式的参数；传入的全局配置不被修改。
- **兼容属性**：每个旧属性读写后的 `Combat`；`FightConfig` 的并入规则。
- **取值规则**：四层优先级、计划引用、整份使用不合并、队伍缺失时报错、体力计划的嵌套位置。
- **能力定义**：扫描得到的位置正确，默认参数中不含 `combat`。
- **目录**：首次建立、修订冲突、重名、删除被引用的队伍、删除默认队伍。
- **导入**：相同设置合并为一支，重复导入不产生重复队伍。
- **视图**：四个设置视图和管理窗口能实例化并完成布局。

每步用 AGENTS.md 规定的命令编译。程序不能由开发侧启动，以下由用户在游戏内验收。

### 11.2 游戏内验收

1. 只改“默认队伍”的队伍名，一条龙里四个战斗任务都切到它。
2. 首领选另一支队伍，打完首领后，下一个任务换回默认队伍。
3. 首领、地脉花的盾奶位生效；地脉花运行后，独立任务页的自动战斗设置没有变化。
4. 体力计划不单独设置时使用计划默认；给首领子任务换队后只影响首领。
5. 两个账号的一条龙各选默认战斗队伍，依次运行，互不影响。
6. 导入一份旧一条龙，核对生成的战斗队伍。
7. 现有 JS 脚本调用秘境、首领、地脉花的行为不变。

## 12. 决策记录

| 决策 | 选择 | 原因 |
| --- | --- | --- |
| 是否把所有参数合成一张大表 | 否，只统一“谁去打” | 各任务的目标本来就不同，硬合并只会让每个任务都显示一堆不适用的项 |
| 战斗队伍能否并入设置方案 | 否 | 见 4.5 |
| 不同层能否逐项合并 | 否，整份使用 | 打法与队伍绑定，混用两支队伍的设置没有意义，也说不清来源 |
| 分组能否指定战斗队伍 | 否 | 多一层继承会更难看懂；计划默认加任务选择已能覆盖需求 |
| 队伍 ID 放在哪里 | 节点参数的 `combat.team_id`，由 Pulonia 展开 | 体力计划的嵌套子任务也能引用，`GameTask` 不依赖 Pulonia |
| 没有战斗队伍时怎么办 | 始终有一支“默认队伍” | 少一种空状态，与账户目录的“我的账户”一致 |
| 战斗超时放哪里 | 任务里 | 同一支队伍在不同任务里需要的上限不同 |
| 强制指定队伍角色 | 不保留 | 独立任务页的入口已停用，共享设置中的一项从未生效 |

## 13. 需要确认

1. **旧计划需要重建。** 格式升到 6 后，现有的新一条龙和任务计划不能读取，要重建或从旧一条龙重新导入。这是 roadmap 已定的开发期规则。如果你手上的计划不想重建，可以为这次写一次性转换，但要另加工作。
2. **导入时自动生成战斗队伍**（第 8 节）。另一种做法是导成“单独设置”，实现更简单，但用户导入后仍是四份设置。建议自动生成。
3. **首领不再单独设置结束检测、敌人识别和游泳检测，地脉花不再单独设置游泳检测**（5.3），统一用全局自动战斗配置。如果你认为首领需要自己的结束检测，要保留一个入口。

确认后同步更新：`CONTEXT.md` 增加术语“战斗队伍”；[requirements](pulonia/requirements.md) 增加用户故事“队伍与打法只设置一次”；[roadmap](pulonia/roadmap.md) 增加实施步骤，等体力计划合入后再改。
