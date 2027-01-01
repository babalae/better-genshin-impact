# 补丁插件：让插件修改 BetterGI 的任意代码

状态：第 2 版，已实现，待真实启动验收。分支 `feat/private-runtime-publish`，进度见[第 15 节](#15-实施步骤)。  
相关文档：[插件系统](plugin-system.md)（清单、加载、生命周期） · [插件商店](plugin-store.md)（索引、安装）

## 1. 目标

现有插件只能替换主程序预先抽出接口的能力（OCR、传送等）。想改一个没有接口的地方，只能等主程序先抽接口。

补丁插件像游戏 mod 一样，在运行时改写 BetterGI 自己的方法，包括私有方法，不需要主程序预留接口。它是现有插件的一种，沿用同一套清单、安装、商店和插件页。

不包含：

- 修改游戏进程。补丁只作用于 BetterGI 自身；
- 不重启就启用或停用补丁（原因见[第 8 节](#8-启用停用升级)）；
- 沙箱。补丁插件与现有插件一样，以 BetterGI 的管理员权限运行。

已经有可插拔接口的能力，仍然应该写成普通插件：接口有兼容承诺，补丁没有。

## 2. 主要决定

| 问题 | 决定 |
| --- | --- |
| 用什么改代码 | Harmony，由主程序自带唯一一份 |
| Harmony 版本 | `3.0.0-rc.11`，由主程序锁定（见 [3.2](#32-harmony-版本)） |
| 分发 | 官方商店只收录源码在 `bettergi-plugins` 中的补丁插件；自定义商店源、本地文件也可以安装（见 [11.2](#112-商店)） |
| 发布形式 | 单文件 exe + 程序目录自带的 `dotnet\` 运行时 |
| 与现有插件的关系 | 清单加一个字段 `"patch": true`，其余不变。一个插件可以既打补丁，又提供实现和设置界面 |
| 加载时机 | 启动最早期：实例协调之后、读取配置之前 |
| 启用、停用 | 都在重启后生效 |
| 补丁应用失败 | 整个插件撤销，其他插件和主程序照常启动 |
| 启动崩溃 | 下次启动自动进入安全模式，不加载任何补丁插件 |

## 3. 选型

### 3.1 改代码的方式

| 方式 | 能否改任意方法 | 多个插件改同一处 | 结论 |
| --- | --- | --- | --- |
| Harmony | 能，含私有方法、异步方法 | 按优先级依次执行 | 采用。游戏 mod 领域的通行方案，资料多 |
| 直接使用 MonoMod.RuntimeDetour | 能 | 能，但要自己处理顺序 | 不采用。Harmony 底层就是它，接口更底层 |
| 替换 `BetterGI.dll` | 能 | 不能，后装的覆盖先装的 | 不采用。发布包里也没有这个文件 |
| CLR Profiler（ReJIT） | 能 | 要自己实现 | 不采用。需要原生组件和环境变量 |
| 继续增加可插拔接口 | 只能改有接口的地方 | 选择其中一个 | 保留，作为首选方式；补丁用于没有接口的地方 |

### 3.2 Harmony 版本

对 `BetterGI.dll` 的 41334 个方法（有方法体、非泛型，不含构造函数）逐个试打补丁：

| | 2.4.3（正式版） | 3.0.0-rc.11（预览版） |
| --- | --- | --- |
| 成功 | 40961 | 41312 |
| 失败 | 373（0.9%） | 22（0.05%） |
| 失败原因 | 凡是含 `catch … when` 的方法全部失败 | 少数 `catch … when`；读取某些引用类型的 `volatile` 字段 |
| 只改方法内部的某一次调用 | 要手写 IL（Transpiler） | Infix，写法与普通补丁相同 |

选 3.0 的理由：

- 0.9% 看起来不多，但 `catch … when` 集中在页面和窗口的 ViewModel、Pulonia 和各个任务中，正是最想改的地方。
- BetterGI 的任务方法很长，常见需求是“只改里面某一次调用的参数”，Infix 正好对应。

代价是它还不是正式版。应对：主程序锁定版本，插件不自带 Harmony，升级 Harmony 时重跑一遍上面的扫描。用 2.4.3 编译的插件在 3.0 宿主上可以正常运行，因此以后从预览版换到正式版，预计不需要插件重新编译。

3.0 打不上的 22 个方法中，`TaskTriggerDispatcher.Start`、`I18nService.Translate`、`GameTextService.Get` 较常用。它们会在打补丁时直接报错，不会改坏原方法；需要时改为补丁它们的调用方。

## 4. 前置条件：发布形式

Harmony 依赖独立的 `clrjit.dll`。原来的自包含单文件发布把它静态链接进了 exe，两个版本的 Harmony 都会报 `Could not locate clrjit library`。

| 发布形式 | Harmony | 说明 |
| --- | --- | --- |
| 自包含单文件（原来） | 不可用 | |
| 自包含多文件 | 可用 | 根目录会有 200 多个运行时文件 |
| 单文件 + 使用系统安装的 .NET | 可用 | 用户要自己装 .NET |
| **单文件 + 自带 `dotnet\` 目录** | 可用 | 采用。根目录保持干净，用户不用装 .NET |

体积变化（按 CI 清理规则统计，不含 CI 另外加入的网页资源和更新程序）：解压后 881.5 → 889.5 MB。7z 压缩包 487.9 → 490.2 MB，这一项是在目录改名之前测的。加上 Harmony 约再增加 2 MB。

**覆盖升级时的旧文件。** 旧版根目录有 6 个文件，新版不再需要：`wpfgfx_cor3.dll`、`PresentationNative_cor3.dll`、`PenImc_cor3.dll`、`D3DCompiler_47_cor3.dll`、`vcruntime140_cor3.dll`、`aspnetcorev2_inprocess.dll`。如果残留，程序会优先加载根目录的旧 WPF 库，等 .NET 升级后就会版本不一致。

由现有的 `LegacyDataCleaner` 处理，不依赖更新工具，直接用压缩包覆盖也有效：启动后发现残留就移到 `Data/Temp`，下次启动即改用 `dotnet\` 中的版本。用移动而不是删除，是因为此时旧文件已被加载，删不掉。只在 `dotnet\` 目录存在时处理，自行打包的自包含版本不受影响。升级后的第一次启动仍会使用旧文件。

## 5. 总体流程

```mermaid
flowchart TD
    A["App.CreateHost<br/>完整性检查、提权、实例协调"] --> B{"有启用的补丁插件？"}
    B -- 没有 --> G["读取配置、注册服务"]
    B -- 有 --> C{"安全模式？"}
    C -- 是 --> G
    C -- 否 --> D["写入启动标记"]
    D --> E["PatchPluginLoader<br/>逐个加载程序集并应用补丁"]
    E -- 某个插件失败 --> F["撤销该插件的全部补丁，记录原因"]
    F --> E
    E -- 全部处理完 --> R["重新生成一遍被修改的方法"]
    R --> G
    G --> H["PluginManager.Initialize<br/>复用已加载的程序集，登记实现、设置界面、语言"]
    H --> I["主窗口加载完成 10 秒后<br/>删除启动标记"]
```

没有启用补丁插件时不会加载 Harmony，对启动没有影响。

## 6. 编写补丁插件

### 6.1 清单

`plugin.json` 新增一个可选字段：

| 字段 | 必填 | 规则 |
| --- | --- | --- |
| `patch` | 否 | 默认 `false`。为 `true` 时在启动早期加载，并应用程序集中的 Harmony 补丁 |

`manifest_version` 不变。旧版 BetterGI 不认识这个字段，但 `sdk_version` 高于旧版本，会显示“需要 BetterGI x.y.z 或更高版本”，不会当成普通插件加载。

### 6.2 工程

在 `bettergi-plugins` 中新增属性 `BgiPatchPlugin`，插件作者只需要写：

```xml
<PropertyGroup>
  <BgiPluginId>leyline_tweaks</BgiPluginId>
  <BgiPluginName>地脉花调整</BgiPluginName>
  <BgiPatchPlugin>true</BgiPatchPlugin>
</PropertyGroup>
```

`Directory.Build.targets` 为这类工程完成：

1. `Lib.Harmony` 随主程序工程传递，不用引用，版本始终与主程序一致，也不会复制到插件目录；
2. 引用 `Krafs.Publicizer` 并公开 `BetterGI` 的成员，私有成员可以直接写，不用反射。虚方法和编译器生成的成员除外，前者在 `[HarmonyPatch]` 中用字符串写方法名；
3. 设置 `CompileUsingReferenceAssemblies=false`。默认的引用程序集不含私有成员，不加这一项会编译失败；
4. 设置 `AllowUnsafeBlocks=true`；
5. 清单写入 `"patch": true`。

完整的例子见 `bettergi-plugins` 中的 `src/BetterGI.Plugin.LeylineTweaks`。第三方作者先按现有方式引用主程序源码开发。以后实现 `BetterGI.PluginSdk` 时，补丁插件需要的是完整的 `BetterGI.dll`（23 MB），不能是 [plugin-system.md 9.4](plugin-system.md#94-开发包-bettergipluginsdk) 设计的引用程序集。

### 6.3 示例

改一个私有方法的返回值：

```csharp
/// <summary>地脉花：让战斗判断也识别 defeat。</summary>
[HarmonyPatch(typeof(AutoLeyLineOutcropTask), nameof(AutoLeyLineOutcropTask.ContainsFightText))]
internal static class FightTextPatch
{
    private static void Postfix(string text, ref bool __result)
        => __result = __result || text.Contains("defeat", StringComparison.OrdinalIgnoreCase);
}
```

只改异步方法里的某一次调用。原代码是 `await NavigateTowardReward(60000)`，改为最多等 120 秒：

```csharp
/// <summary>地脉花：前往领奖点的超时改为 120 秒。</summary>
[HarmonyPatch(typeof(AutoLeyLineOutcropTask), nameof(AutoLeyLineOutcropTask.AutoNavigateToReward))]
internal static class RewardTimeoutPatch
{
    [HarmonyPrefix]
    [HarmonyInfix(typeof(AutoLeyLineOutcropTask), nameof(AutoLeyLineOutcropTask.NavigateTowardReward), typeof(int),
        OuterBody = InfixOuterBody.Auto)]
    private static void LongerTimeout(ref int timeoutMs) => timeoutMs = 120_000;
}
```

`OuterBody = InfixOuterBody.Auto` 不能省：异步方法的代码实际在编译器生成的状态机里，不写会提示找不到目标。

### 6.4 选择补丁类型

| 需求 | 用法 |
| --- | --- |
| 改参数，或者整个替换方法 | Prefix，返回 `false` 时跳过原方法 |
| 改返回值，或者在方法之后做事 | Postfix |
| 处理方法抛出的异常 | Finalizer |
| 改方法内部的某一次调用、字段读写、常量 | Infix |
| 以上都做不到 | Transpiler，直接改 IL，最容易随版本失效 |

异步方法上的 Prefix、Postfix 在“调用时”和“返回 `Task` 时”执行，不是在任务完成后。需要等任务完成时，在 Postfix 中用 `ref Task __result` 换成自己的异步方法。

### 6.5 可选的入口

只有补丁类的插件不需要入口。需要日志、设置，或者要用代码决定打哪些补丁时，实现 `IPatchPlugin`，程序集中最多一个：

```csharp
/// <summary>补丁插件的可选入口。</summary>
public interface IPatchPlugin
{
    /// <summary>
    /// 在应用 [HarmonyPatch] 补丁之前调用。此时配置和依赖注入容器都还没有创建，只能使用参数提供的内容。
    /// </summary>
    /// <param name="context">插件上下文：目录、日志、设置。</param>
    /// <param name="harmony">该插件专用的 Harmony 实例，用来手动打补丁。</param>
    void OnPatching(IPluginContext context, Harmony harmony);
}
```

补丁方法是静态的，通常在 `OnPatching` 里把 `context` 存到静态字段，供补丁方法使用。`IPluginContext` 就是现有接口，设置照常存放在 `User/PluginData/<插件标识>/settings.json`，字段名为 camelCase。

要按设置决定是否应用某个补丁类时，给它加上 `[HarmonyPatchCategory("名称")]`。带这个特性的类不会自动应用，由插件在 `OnPatching` 中调用 `harmony.PatchCategory(程序集, "名称")`。

启动早期不要访问 `App.ServiceProvider`、`App.GetLogger` 或 `ConfigService.Config`：前者会抛异常，后两者返回空日志和 `null`。此时也还没有 WPF 的 `Application.Current`。补丁方法真正执行时主程序多半已经启动完成，在那里访问没有问题。

## 7. 加载

### 7.1 为什么要在最早期

.NET 会把频繁调用的小方法内联到调用方，之后再给它打补丁就不生效了。实测：

- 程序跑热后再打补丁，被内联的小方法没有变化；
- 先打补丁再运行，调用 2000 万次后补丁仍然有效。

因此补丁必须在业务代码运行前应用。这样还能修改启动过程本身，例如服务注册和配置读取。

补丁之间也有同样的问题，只靠提前加载解决不了。Harmony 为被修改的方法生成一份替换方法，并立即按完全优化编译。如果补丁 A 改了调用方，之后补丁 B 才改它调用的小方法，小方法的原代码可能已经内联进 A 的替换方法，B 在这里就不生效，而且没有任何报错。这在端到端验证中实际出现过。处理方法是全部插件应用完后，把被修改的方法重新生成一遍：打过补丁的方法不会再被内联，两个补丁都生效。

插件在启动完成后自己再打的补丁不受这个保护，因此补丁都应该在 `OnPatching` 或 `[HarmonyPatch]` 类中完成。

打补丁不会提前触发目标类的静态构造，所以像 `static readonly ILogger _logger = App.GetLogger<X>()` 这样的字段，仍会在主程序准备好以后才初始化。

### 7.2 位置

`App.CreateHost()` 中，紧跟在实例协调之后：

```csharp
Host.CreateDefaultBuilder()
    .CheckIntegration()
    .UseElevated()
    .UseInstanceIpc()
    .UsePatchPlugins()   // 新增
```

放在 `UseElevated`、`UseInstanceIpc` 之后，是因为前两步可能让当前进程直接退出（以管理员身份重启、转发给已有实例），不应该为此加载插件；并且要先知道当前是不是主实例。

### 7.3 步骤

`PatchPluginLoader.Run()`：

1. 用 `JsonDocument` 从 `User/config.json` 只读取 `pluginConfig.enabledPlugins`，不创建 `ConfigService`。启用列表仍然只有一份。文件不存在或无法解析时，本次不加载补丁插件；
2. 主实例应用 `Plugins/.pending/` 中的升级文件，只处理已启用的插件。这一步必须在加载之前，否则旧版本已被占用，升级永远无法完成。其余插件仍由 `PluginManager.Initialize()` 处理：已卸载又重新安装的插件要先清理旧文件，顺序不能颠倒；
3. 扫描插件目录，取出已启用、`patch` 为 `true` 且通过[兼容性检查](plugin-system.md#102-兼容性检查)的插件，按标识排序，保证每次启动顺序一致；
4. 判断安全模式（[第 9 节](#9-安全模式)）；
5. 逐个插件：用现有的 `PluginLoadContext` 加载程序集 → 调用 `IPatchPlugin.OnPatching` → 对每个带 `[HarmonyPatch]` 的类执行 `CreateClassProcessor(type).Patch()`；
6. 重新生成一遍被修改的方法（原因见 [7.1](#71-为什么要在最早期)）；
7. 记录结果：插件标识、版本、已修改的方法；多个插件修改了同一个方法时，单独记一条日志。

每个插件使用独立的 Harmony 标识 `plugin:<插件标识>`。

### 7.4 失败处理

第 5 步任何一处抛异常，就对该插件执行 `UnpatchAll("plugin:<插件标识>")`，把它标为加载失败，然后继续下一个。补丁要么全部生效，要么全部撤销，不会停在改了一半的状态。

这也是版本不兼容时的主要防线：目标方法改名、删除，或 Infix 找不到目标时，Harmony 会直接抛异常，插件页显示具体原因，包括补丁类和目标方法的名称。

补丁应用成功，但之后登记实现、设置界面或语言失败时，同样撤销全部补丁。

### 7.5 日志

加载时日志还没有创建。`DeferredLoggerFactory` 先把日志存在内存里，`Log.Logger` 创建后补写并转为直接输出。

### 7.6 与 PluginManager 的衔接

`PluginManager.Load()` 发现插件已被提前加载时，直接使用已有的程序集和 `PluginContext`，不再加载一次；然后照常登记可插拔实现、设置界面和语言。

提前加载失败的插件，程序集文件可能已被占用。`PluginEntry.IsLoaded` 要把这种情况也算作已加载，否则更新插件时会因为文件被占用而报错。

## 8. 启用、停用、升级

| 操作 | 生效 | 过程 |
| --- | --- | --- |
| 启用 | 重启后 | 只写入 `EnabledPlugins`，卡片显示“重启后启用” |
| 停用 | 重启后 | 只从 `EnabledPlugins` 移除，卡片显示“重启后停用”。补丁和它提供的实现都保留到重启 |
| 安装、升级、卸载 | 与现有规则相同 | 已加载时放入 `.pending` 或登记到下次启动删除 |

启用、停用后询问是否立即重启，使用现有的 `SystemControl.RestartApplication([], graceful: true)`。选择立即重启时会同时结束安全模式。

不做即时停用：撤销补丁本身可以做到，但补丁运行期间改过的数据、已经创建的对象不会还原，程序会处在两个版本之间的状态。统一为重启生效，行为更容易预期。

## 9. 安全模式

补丁插件可能让程序无法启动，用户也就进不了插件页去停用它，所以必须能自动恢复。

**自动进入：** 主实例应用补丁前，写入 `Data/patch-startup.json`：

```json
{ "state": "starting", "plugins": ["leyline_tweaks 1.0.0"], "started_at": "2026-12-24T20:30:00+08:00" }
```

- 主窗口加载完成 10 秒后，或主窗口加载完成后正常退出时，删除该文件。
- 下次启动时如果文件还在，说明上次没有启动成功：把 `state` 改为 `safe_mode`，本次不加载任何补丁插件。
- 这 10 秒内发生致命异常时，即使报告弹窗停留很久，也不会删除该文件。
- 启动过程中被用户强行结束，也会触发一次安全模式。这属于误判，但不会造成损失。

**手动进入：** 命令行参数 `--safe-mode`，只对本次启动有效。以管理员身份重启时参数会保留，由主实例启动的网页版等实例也会带上。

**进入之后：** 弹窗提示“上次启动没有完成，已进入安全模式，以下补丁插件没有加载”，列出名称和版本，提供两个操作：

- “重新加载并重启”：删除文件并重启；
- “停用这些插件”：从启用列表移除并删除文件。

用户选择稍后处理时，保持安全模式，插件页顶部一直显示同样的提示和两个按钮，卡片状态为“安全模式，本次没有加载”。由命令行启动任务时（一条龙、调度组等无人值守场景）不弹窗，只写日志并发送通知，任务照常执行。

## 10. 版本兼容

补丁依赖主程序的私有代码，BetterGI 每次更新都可能让它失效。这是补丁插件最主要的长期成本，应在商店说明和安装确认中讲清楚。

| 情况 | 表现 | 处理 |
| --- | --- | --- |
| 目标方法不存在、参数变化 | 应用补丁时抛异常 | 自动撤销，插件页显示原因 |
| 方法还在，但行为变了 | 补丁照常生效，结果可能不对 | 无法自动发现，靠下面的提示 |

- 沿用 `sdk_version` 和 `max_host_version`。`max_host_version` 仍为可选，建议使用 Transpiler、或 Infix 中指定了 `Positions` 的插件填写。
- 当前版本高于 `sdk_version` 时照常加载，插件页显示“基于 0.68.1 开发，尚未在当前版本验证”。不强制拦截：BetterGI 的测试版发布频繁，拦截会让大多数补丁插件每次更新后都不能用。

## 11. 界面、商店与问题排查

### 11.1 插件页

- 卡片和详情页增加“补丁”标记；
- 详情页列出正在修改的方法，以及同时修改这些方法的其他插件；
- 处于安全模式时，“已安装”顶部显示提示（见[第 9 节](#9-安全模式)）；
- 安装确认框增加说明：“这是补丁插件，会直接修改 BetterGI 的内部代码，可能导致功能异常或无法启动。BetterGI 更新后它可能失效。”

### 11.2 商店

- 索引的版本条目增加可选字段 `patch`，由 `store_index.py` 从 `plugin.json` 生成。放在版本而不是插件上，是因为同一个插件的旧版本可能还不是补丁插件。安装时与包内清单核对，不一致则取消安装，与现有的标识、版本核对方式相同；
- 官方商店只收录源码在 `bettergi-plugins` 中、由 CI 构建的补丁插件，保证代码可以审查；
- 自定义源和本地文件可以提供补丁插件，不限制来源。从自定义源安装时，确认框除补丁说明外，还会显示现有的“此插件来自第三方源，未经 BetterGI 审核”；从本地文件安装时只有补丁说明。

### 11.3 问题排查

- 启动日志写明本次加载了哪些补丁插件、修改了哪些方法；
- `App.HandleException` 记录异常时附上已加载的补丁插件；
- 缺陷反馈模板 `bug.yml` 增加一项：是否使用了补丁插件，用 `--safe-mode` 启动后是否仍能复现。

## 12. 多实例

- 每个实例各自加载补丁，启用列表来自共用的 `User/config.json`。
- 只有主实例读写启动标记、应用 `.pending`。
- 标记为 `safe_mode` 时，其他实例也不加载补丁；标记为 `starting` 时照常加载，主实例可能刚好还在启动。

## 13. 能改与不能改

| 对象 | 能否修改 |
| --- | --- |
| 普通方法、属性、构造函数，包括私有和内部成员 | 能 |
| 异步方法、迭代器 | 能，见 6.3、6.4 |
| 服务注册、配置读取、主窗口创建 | 能，都在补丁加载之后执行 |
| 界面 | 能，用代码在页面构造或加载后增删控件；编译好的 XAML 本身不能改 |
| 泛型方法 | 受限。所有引用类型共用同一份代码，改一个等于都改 |
| [3.2](#32-harmony-版本) 中打不上的少数方法 | 不能，改为补丁调用方 |
| `const` 常量、枚举值 | 不能，编译时已写入各处；可以用 Infix 改某个方法中的常量 |
| 给已有类增加字段、方法、接口，修改特性 | 不能；附加数据用 `ConditionalWeakTable` |
| 完整性检查、提权、实例协调 | 不能，它们在补丁加载之前执行 |
| .NET 自身和第三方库 | 不保证有效，可能已被内联 |
| 原生 DLL | 不能 |

## 14. 代码改动

| 位置 | 改动 |
| --- | --- |
| `BetterGenshinImpact.csproj` | 引用 `Lib.Harmony` |
| `Core/Plugins/IPatchPlugin.cs` | 新增，对插件公开的入口接口 |
| `Core/Plugins/PluginManifest.cs` | 新增 `Patch` |
| `Core/Plugins/Patching/PatchPluginLoader.cs` | 新增，加载流程：找到要加载的插件、判断安全模式、逐个加载（7.3） |
| `Core/Plugins/Patching/PatchApplier.cs`、`PatchPluginLoad.cs` | 新增，加载单个插件、应用与撤销补丁，以及它的结果。主程序中只有 `PatchApplier` 调用 Harmony |
| `Core/Plugins/Patching/PatchSession.cs` | 新增，本次启动的加载结果，确认启动成功（第 9 节） |
| `Core/Plugins/Patching/PatchStartupGuard.cs` | 新增，启动标记文件（第 9 节） |
| `Core/Plugins/Patching/DeferredLoggerFactory.cs` | 新增，延后输出的日志（7.5） |
| `Core/Plugins/Hosting/PluginDirectory.cs` | 新增，从 `PluginManager` 提出扫描目录、读取清单、应用 `.pending` 三个方法，供两处共用 |
| `Core/Plugins/Hosting/PluginManager.cs`、`PluginEntry.cs`、`PluginState.cs` | 复用已加载的程序集；补丁插件的启用、停用改为重启后生效；新增状态 `Suspended`（安全模式下没有加载） |
| `Core/Plugins/Store/PluginStoreIndex.cs` | 版本条目新增 `Patch` |
| `Infrastructure/Storage/LegacyDataCleaner.cs` | 移走旧版残留的运行库（第 4 节） |
| `Helpers/RuntimeHelper.cs`、`App.xaml.cs` | `UsePatchPlugins()`；日志创建后补写；异常日志附上补丁插件 |
| `Helpers/CommandLineOptions.cs`、`WebViewInstanceLauncher.cs`、`ChildSessionProcessLauncher.cs` | 解析 `--safe-mode`，并传给由主实例启动的其他实例 |
| `ViewModel/MainWindowViewModel.cs` | 启动成功后删除标记；安全模式提示 |
| `ViewModel/Pages/Plugins/PatchPluginsViewModel.cs` | 新增，安全模式的提示与处理、启用或停用后的重启询问 |
| `ViewModel/Pages/Plugins/` 其他文件、对应视图 | “补丁”标记、修改的方法、安全模式提示、安装确认 |
| `View/Windows/ThemedMessageBox.xaml.cs` | 新增 `ChooseAsync`，可以指定三个按钮的文字 |
| `.github/ISSUE_TEMPLATE/bug.yml` | 增加补丁插件一项 |
| `bettergi-plugins` | `BgiPatchPlugin`、清单字段、商店索引字段、一个示例插件 |
| `plugin-system.md`、`plugin-store.md` | 同步清单和索引字段；`plugin-system.md` 第 2、5.3、10.3 节仍写着“自包含单文件”，一并更新 |

`Core/Plugins/Patching/` 中，`PatchSession` 及其用到的类型因为要注入公开的 `PluginManager` 而是 `public`，其余都是 `internal`。它们都不是给插件用的接口。

## 15. 实施步骤

| 步骤 | 内容 | 状态 | 剩余验收 |
| --- | --- | --- | --- |
| 1. 发布形式 | 单文件 exe + `dotnet\` 目录，清理旧版残留的运行库 | 已实现 | 用真实旧版经更新工具升级；真实启动后主界面、截图、网页版实例正常 |
| 2. 加载 | 清单字段、`PatchPluginLoader`、与 `PluginManager` 衔接、`bettergi-plugins` 的工程支持 | 已实现 | 在真实启动的程序中启用示例插件，重启后生效 |
| 3. 安全模式 | 启动标记、`--safe-mode`、提示 | 已实现 | 用一个让启动崩溃的插件，第二次启动能进入主界面并停用它 |
| 4. 界面与商店 | 标记、方法列表、确认框、索引字段 | 已实现 | 在真实界面中安装、启用、停用；从自定义源安装 |

第 2、3 步要一起发布：没有安全模式时，一个有问题的补丁就会让用户无法打开程序。

## 16. 已验证的内容

环境：.NET 10.0.12，Harmony 3.0.0-rc.11，发布形式为第 4 节的最终方案。没有启动 `BetterGI.exe`：端到端检查由探针程序在发布包副本中完成，调用与主程序相同的 `UsePatchPlugins()` 和 `PluginManager.Initialize()`。

端到端（探针）：

| 内容 | 结果 |
| --- | --- |
| `bettergi-plugins` 编译出的示例插件 `leyline_tweaks`，经真实加载流程修改 `AutoLeyLineOutcropTask` 的异步私有方法 | 通过。执行真实的任务方法，被调用的方法收到插件设置中的 90 秒，而不是写死的 60 秒 |
| 插件的设置、日志，以及插件页列出的修改方法 | 通过 |
| 第一次启动没有确认成功，第二次启动 | 自动进入安全模式：补丁插件不加载，超时恢复为 60 秒，普通插件照常启用 |
| 正常启动后退出 | 启动标记已删除 |
| 现有插件、插件 XAML、ONNX（CPU、DirectML）、OpenCV、V8、ncnn、WebView2 加载库、ASP.NET Core | 通过 |
| 插件页、详情页、商店、安全模式弹窗的界面（离屏渲染，深色和浅色） | 通过 |
| 根目录残留旧运行库时启动两次 | 通过。第一次加载了旧文件并把它们移走，第二次从 `dotnet\` 加载 |

单元测试 `PatchPluginLoaderTests` 用临时生成的真实插件程序集，覆盖：多个插件改同一方法、失败时整体撤销、升级文件提前替换、非主实例、安全模式的进入与结束、配置文件损坏、互相调用的方法都被修改。

其他：

| 内容 | 结果 |
| --- | --- |
| 6.3 的第一个示例编译并应用到真实的 `BetterGI.dll` | 通过，调用后结果正确 |
| Infix 只影响目标方法内的那一次调用，其他调用方不变 | 通过（小工程） |
| 3.0.0-rc.11 给含 `catch … when` 的同步、异步方法打补丁后，行为与原来一致 | 通过（小工程） |
| 打补丁的耗时 | 首次约 0.2～0.5 秒（含 Harmony 初始化），之后平均每个方法 1～4 毫秒 |

## 17. 风险

| 风险 | 应对 |
| --- | --- |
| Harmony 3.0 仍是预览版 | 锁定版本；升级时重跑全方法扫描；补丁插件先标为实验功能 |
| 覆盖升级残留旧的 WPF 原生库 | 启动后自动移走（第 4 节）；升级后第一次启动仍会用到旧文件，因此首个采用新发布形式的版本最好不要同时升级 .NET |
| BetterGI 更新后补丁失效 | 整体撤销、安全模式、插件页提示（第 7、9、10 节） |
| 恶意插件 | 与现有插件相同：默认不启用、安装时确认、第三方源单独提示。官方商店只收录可审查源码的补丁插件；自定义源的内容由源的维护者负责 |
| 安全软件误报：运行时改写代码的行为与恶意软件相似 | 测试电脑上的 Windows Defender 没有拦截，其他安全软件未测；发布测试版时收集反馈 |
| 补丁导致的问题被当成 BetterGI 的缺陷反馈 | 日志写明已加载的补丁插件；反馈前先用安全模式复现 |
