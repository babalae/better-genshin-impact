using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.Core.Script.Repositories;
using BetterGenshinImpact.Pulonia.Models;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>
/// 集中展开引用和目录、解析参数的运行准备，不触碰游戏环境。
/// 准备阶段只列出目录清单，不读取脚本和路线正文；执行到该节点时才读取当前内容，资源缺失只让该节点失败。
/// </summary>
public sealed class PuloniaTaskBuilder
{
    /// <summary>
    /// 读取引用计划和设置方案的同一存储入口。
    /// </summary>
    private readonly PuloniaTaskStore _store;

    /// <summary>列出仓库目录引用使用的仓库存储。</summary>
    private readonly ScriptRepositoryStore _repositories;

    /// <summary>
    /// 使用存储建立准备入口。
    /// </summary>
    public PuloniaTaskBuilder(PuloniaTaskStore store, ScriptRepositoryStore? repositories = null)
    {
        _store = store;
        _repositories = repositories ?? ScriptRepositoryStore.Shared;
    }

    /// <summary>
    /// 先固定编辑模型和准备选项，再在后台生成只读树。
    /// </summary>
    public Task<PuloniaTaskSnapshot> BuildAsync(PuloniaTaskPlan plan, PuloniaTaskBuildOptions options, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(options);
        if (options.Definitions is null || string.IsNullOrWhiteSpace(options.BaseDirectory))
            throw new PuloniaTaskValidationException(plan.Id, "准备选项的集合或资源基础目录不能为空。");
        var fixedPlan = PuloniaTaskJson.ClonePlan(plan);
        var fixedOptions = PuloniaTaskJson.Read<PuloniaTaskBuildOptions>(PuloniaTaskJson.Write(options));
        if (fixedOptions.TargetTaskId is { } targetId)
        {
            // 禁用范围外的兄弟节点，保留祖先策略、稳定地址和完整配置快照。
            if (!RestrictToTarget(fixedPlan.RootTask, targetId))
                throw new PuloniaTaskValidationException(targetId, "触发器的目标节点不存在。");
        }
        if (fixedOptions.MaxDepth is <= 0 or > PuloniaTaskValidator.MaxTreeDepth
            || fixedOptions.MaxNodes is <= 0 or > PuloniaTaskValidator.MaxTreeNodes)
            throw new PuloniaTaskValidationException(plan.Id, "准备深度或数量限制超出支持范围。");

        // 目录扫描在后台进行；输入副本在返回 Task 前已固定，不受后续编辑影响。
        return Task.Run(async () =>
        {
            var context = new BuildContext(fixedOptions, ct);
            // 能力说明来自执行器代码，合法性由 PuloniaTaskValidator.ValidateDefinitions 在单元测试（或注册时）保证，
            // 不在每次准备时复验全部说明。
            // 计划指定了账户时先固定账户资料：账户必须存在且填写了 UID，因为切换和核验都按 UID 找到目标。
            var account = await ResolveSpecifiedAccountAsync(fixedPlan, ct).ConfigureAwait(false);
            var planGraph = await PuloniaTaskValidator.ValidatePlanReferencesAsync(fixedPlan,
                _store.LoadPlanAsync, ct).ConfigureAwait(false);
            foreach (var referencedPlan in planGraph.Values)
                RegisterPlan(context, referencedPlan);
            var root = await BuildTaskAsync(context, fixedPlan, fixedPlan.RootTask, fixedPlan.Id,
                true, new PuloniaTaskPolicy(), [], fixedPlan.CombatTeamId, new HashSet<string> { fixedPlan.Id }, 0).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            return new PuloniaTaskSnapshot(fixedPlan, account, root, context.PlanJson, context.ProfileJson);
        }, ct);
    }

    /// <summary>
    /// 读取计划指定的账户资料并复制一份，排队期间修改账户目录或计划不影响本次运行；没有指定账户时返回 null。
    /// 账户图片每次采集或导入都新建、不覆盖，快照记录图片路径即可固定内容。
    /// </summary>
    /// <param name="plan">已固定的计划副本</param>
    /// <param name="ct">取消令牌</param>
    /// <returns>账户资料副本；没有指定账户时为 null</returns>
    /// <exception cref="PuloniaTaskValidationException">指定的账户不存在或没有 UID</exception>
    private async Task<PuloniaGenshinAccountProfile?> ResolveSpecifiedAccountAsync(PuloniaTaskPlan plan, CancellationToken ct)
    {
        if (plan.AccountId is not { } accountId)
            return null;
        var accounts = await _store.LoadAccountSettingsAsync(ct).ConfigureAwait(false);
        var account = accounts.Accounts.SingleOrDefault(item => item.Id == accountId)
                      ?? throw new PuloniaTaskValidationException(plan.Id + "/account_id", "计划指定的账户不存在，请重新选择运行账户。");
        if (string.IsNullOrEmpty(account.Uid))
            throw new PuloniaTaskValidationException(plan.Id + "/account_id",
                $"计划指定的账户“{account.Name}”没有填写 UID，不能按 UID 切换和核验；请先填写 UID，或改为“游戏里登录的账户”。");
        return PuloniaTaskJson.Read<PuloniaGenshinAccountProfile>(PuloniaTaskJson.Write(account));
    }

    /// <summary>只允许目标子树及其祖先参与准备；范围外节点保留但不会读取资源。</summary>
    private static bool RestrictToTarget(PuloniaTask task, string targetId)
    {
        if (task.Id == targetId)
            return true;
        var found = false;
        foreach (var child in task.Children)
        {
            var contains = RestrictToTarget(child, targetId);
            if (!contains) child.IsEnabled = false;
            found |= contains;
        }
        return found;
    }

    /// <summary>
    /// 递归构建节点；每一步都受取消、深度和总节点数限制。
    /// </summary>
    /// <param name="chain">祖先的设置链，由外到内，不含本节点。</param>
    /// <param name="combatTeamId">本计划生效的默认战斗队伍：计划自己的设置，没有时为外层计划的；都没有时为 null。</param>
    /// <param name="referenceLevel">
    /// 仅在构建被引用计划的根时传入：引用节点的设置层，排在被引用计划根之后、内部节点之前，
    /// 使引用节点上的设置替换被引用计划的计划级设置，而内部节点的设置始终保留。
    /// </param>
    private async Task<PuloniaTaskPreparedTask> BuildTaskAsync(BuildContext context, PuloniaTaskPlan plan,
        PuloniaTask task, string parentAddress, bool parentEnabled, PuloniaTaskPolicy inheritedPolicy,
        IReadOnlyList<PuloniaSettingLevel> chain, string? combatTeamId, HashSet<string> planStack, int depth, string? sourceTaskId = null,
        PuloniaSettingLevel? referenceLevel = null)
    {
        context.Cancellation.ThrowIfCancellationRequested();
        var address = parentAddress + "/" + task.Id;
        if (depth > context.Options.MaxDepth || ++context.NodeCount > context.Options.MaxNodes)
            throw new PuloniaTaskValidationException(address, "引用、目录或分组重复展开超过深度/数量限制。");
        var enabled = parentEnabled && task.IsEnabled;
        var policy = MergePolicy(inheritedPolicy, task.Policy);
        var children = new List<PuloniaTaskPreparedTask>();
        var parameters = new JObject();
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        var settingSources = new Dictionary<string, string>(StringComparer.Ordinal);
        string? path = task.Path;

        if (!enabled)
        {
            // 保留禁用结构和有效开关，不读取资源/方案，也不展开已校验过的引用计划。
            parameters = (JObject)task.Parameters.DeepClone();
            foreach (var child in task.Children)
                children.Add(await BuildTaskAsync(context, plan, child, address, false, policy,
                    chain, combatTeamId, planStack, depth + 1).ConfigureAwait(false));
        }
        else if (task.TaskType == "group" && task.Source is { Kind: "plan" } planSource)
        {
            var targetId = planSource.PlanId!;
            if (planStack.Contains(targetId))
                throw new PuloniaTaskValidationException(address, $"计划引用形成循环：{targetId}。");
            var target = context.Plans[targetId];
            var nextStack = new HashSet<string>(planStack, StringComparer.Ordinal) { targetId };

            // 共享设置跨越引用继续传播：外部祖先 → 被引用计划根 → 引用节点 → 被引用计划内部节点。
            var referenceSettings = await CreateLevelAsync(context, task, address).ConfigureAwait(false);
            var repeatCount = task.RepeatCount ?? 1;
            for (var iteration = 1; iteration <= repeatCount; iteration++)
            {
                var iterationAddress = GetGroupIterationAddress(address, repeatCount, iteration);
                children.Add(await BuildTaskAsync(context, target, target.RootTask,
                    iterationAddress + "/@" + targetId, true,
                    MergePolicy(new PuloniaTaskPolicy(), task.Policy), chain, target.CombatTeamId ?? combatTeamId,
                    nextStack, depth + 1, referenceLevel: referenceSettings).ConfigureAwait(false));
            }
        }
        else if (task.TaskType == "group")
        {
            var repeatCount = task.RepeatCount ?? 1;
            // 本组设置作为最内一层追加；被引用计划的根之后紧跟引用节点的设置层。
            var ownLevel = await CreateLevelAsync(context, task, address).ConfigureAwait(false);
            IReadOnlyList<PuloniaSettingLevel> nestedChain = referenceLevel is null
                ? [.. chain, ownLevel]
                : [.. chain, ownLevel, referenceLevel];
            if (task.Source is { Kind: "directory" } directory)
            {
                // 目录内资源统一表示为相对路径：仓库资源按本机仓库当前内容列出，本地资源扫描磁盘。
                IReadOnlyList<(string Relative, string? File)> entries;
                if (directory.Resource is { } directoryResource)
                {
                    entries = (await ListRepositoryDirectoryAsync(context, directoryResource, directory.Recursive, address)
                        .ConfigureAwait(false)).Select(relative => (relative, (string?)null)).ToArray();
                }
                else
                {
                    path = ResolvePath(context, directory.Path!);
                    var directoryPath = path;
                    entries = EnumerateFiles(context, directoryPath, "*.json", directory.Recursive, address)
                        .Select(file => (Path.GetRelativePath(directoryPath, file).Replace('\\', '/'), (string?)file)).ToArray();
                }
                if (entries.Count == 0)
                    throw new PuloniaTaskValidationException(address, "引用目录中没有可执行的 JSON 资源。");
                // ID 来自相对资源位置，与文件内容、数组顺序和组名无关；只差大小写的两个文件会得到同一 ID，明确报错。
                var generatedIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in entries)
                {
                    if (!generatedIds.Add(PuloniaId.FromResourcePath(entry.Relative)))
                        throw new PuloniaTaskValidationException(address, $"目录中的资源 {entry.Relative} 与其他资源生成了相同的节点 ID。");
                }
                for (var iteration = 1; iteration <= repeatCount; iteration++)
                {
                    var iterationAddress = GetGroupIterationAddress(address, repeatCount, iteration);
                    foreach (var (relative, file) in entries)
                    {
                        var generatedTask = new PuloniaTask
                        {
                            Id = PuloniaId.FromResourcePath(relative),
                            Name = Path.GetFileNameWithoutExtension(relative),
                            TaskType = directory.TaskType!,
                            Path = file,
                            Resource = directory.Resource?.WithPath(directory.Resource.RelativePath + "/" + relative)
                        };
                        children.Add(await BuildTaskAsync(context, plan, generatedTask, iterationAddress, true, policy,
                            nestedChain, combatTeamId, planStack, depth + 1, task.Id).ConfigureAwait(false));
                    }
                }
            }
            else
            {
                for (var iteration = 1; iteration <= repeatCount; iteration++)
                {
                    var iterationAddress = GetGroupIterationAddress(address, repeatCount, iteration);
                    foreach (var child in task.Children)
                        children.Add(await BuildTaskAsync(context, plan, child, iterationAddress, true, policy,
                            nestedChain, combatTeamId, planStack, depth + 1).ConfigureAwait(false));
                }
            }
        }
        else
        {
            var definition = PuloniaParameterResolver.FindDefinition(context.Options.Definitions, task)
                             ?? throw new PuloniaTaskValidationException(address, $"未注册能力或资源 {task.TaskType}/{task.Path}。");

            // 1. 设置链加上任务自身一层；方案在本次准备内只读取一次，缺失时已在建立层级时报错
            var ownLevel = await CreateLevelAsync(context, task, address).ConfigureAwait(false);
            IReadOnlyList<PuloniaSettingLevel> leafChain = [.. chain, ownLevel];

            // 2. 与界面预览共用同一套层级解析，再按运行准备的要求把共享设置冲突报为错误
            var resolution = PuloniaParameterResolver.Resolve(task, definition, leafChain);
            if (resolution.ConflictingParameters.Count > 0)
                throw new PuloniaTaskValidationException(address,
                    $"任务参数 {string.Join("、", resolution.ConflictingParameters)} 属于共享设置，请在共享设置中修改。");
            if (resolution.UnusedLeafSettings.Count > 0)
                throw new PuloniaTaskValidationException(address,
                    $"任务类型 {task.TaskType} 不使用共享设置 {string.Join("、", resolution.UnusedLeafSettings)}。");

            // 3. 来源文本随运行快照持久化
            parameters = resolution.Parameters;
            foreach (var (name, layer) in resolution.Sources)
                sources[name] = DescribeSource(layer, task, address);
            foreach (var key in resolution.BoundSettingKeys)
                settingSources[key] = DescribeSettingSource(resolution.Settings.Sources[key]);

            // 4. 战斗队伍展开为具体的队伍、策略和打法，之后修改战斗队伍不影响本次运行
            if (definition.CombatSetupPaths.Count > 0)
            {
                context.CombatTeams ??= await _store.LoadCombatTeamsAsync(context.Cancellation).ConfigureAwait(false);
                foreach (var (combatPath, source) in PuloniaCombatTeamResolver.Expand(parameters, definition.CombatSetupPaths,
                             combatTeamId, context.CombatTeams, address))
                    sources[combatPath] = source;
            }
            // 地图追踪和 JS 的共享设置也可以使用战斗队伍，同样换成具体值
            if (PuloniaCombatTeamResolver.UsesHostTeam(parameters))
            {
                context.CombatTeams ??= await _store.LoadCombatTeamsAsync(context.Cancellation).ConfigureAwait(false);
                sources["party_name"] = PuloniaCombatTeamResolver.ExpandHostSettings(parameters, combatTeamId,
                    context.CombatTeams, address)!;
            }
            PuloniaTaskValidator.ValidateParameters(parameters, definition.ParameterSchema, address + "/parameters");
            // 5. 只解析本地资源的绝对路径；仓库资源没有本机路径，由执行器按 resource 读取
            if (task.TaskType is "javascript" or "pathing" or "keymouse" && task.Resource is null)
                path = ResolvePath(context, task.Path!, definition.ResourceBaseDirectory);
        }

        return new PuloniaTaskPreparedTask(plan.Id, task.Id, sourceTaskId ?? task.Id, address, task.Name,
            task.TaskType, enabled, path, parameters, sources, policy, children, task.Resource ?? task.Source?.Resource,
            task.TaskType == "pathing" && enabled
                ? PuloniaRouteCooldown.Resolve(path, task.Resource, parameters) : null, settingSources);
    }

    /// <summary>
    /// 仅在分组执行多轮时追加轮次地址，保持普通分组原有任务地址不变。
    /// </summary>
    private static string GetGroupIterationAddress(string address, int repeatCount, int iteration)
        => repeatCount > 1 ? address + "/#" + iteration : address;

    /// <summary>
    /// 编辑树节点在运行快照中的地址，规则与准备时展开相同；位于多轮分组内时取第一轮。
    /// </summary>
    /// <param name="plan">当前计划。</param>
    /// <param name="taskId">编辑树节点 ID。</param>
    /// <returns>完整地址；节点不在计划中时为 null。</returns>
    public static string? FindTaskAddress(PuloniaTaskPlan plan, string taskId)
    {
        return Find(plan.RootTask, plan.Id);

        string? Find(PuloniaTask task, string parentAddress)
        {
            var address = parentAddress + "/" + task.Id;
            if (task.Id == taskId)
                return address;
            var childParent = GetGroupIterationAddress(address, task.RepeatCount ?? 1, 1);
            return task.Children.Select(child => Find(child, childParent)).FirstOrDefault(found => found is not null);
        }
    }

    /// <summary>
    /// 建立节点的设置层并固定其方案；同一方案在本次准备内只读取一次，缺失时直接报错，请求不入队。
    /// </summary>
    private async Task<PuloniaSettingLevel> CreateLevelAsync(BuildContext context, PuloniaTask task, string address)
    {
        if (task.ProfileId is not { } profileId)
            return new PuloniaSettingLevel(task, address, null);
        if (!context.Profiles.TryGetValue(profileId, out var profile))
        {
            profile = await _store.LoadProfileAsync(profileId, context.Cancellation).ConfigureAwait(false)
                      ?? throw new PuloniaTaskValidationException(address, $"设置方案 {profileId} 不存在。");
            context.Profiles.Add(profileId, profile);
            context.ProfileJson.Add(profileId, PuloniaTaskJson.WriteProfile(profile));
        }
        return new PuloniaSettingLevel(task, address, profile);
    }

    /// <summary>
    /// 生成写入运行快照的顶层参数来源文本：默认值带类型，共享设置记为 settings，节点参数指向运行地址。
    /// </summary>
    private static string DescribeSource(PuloniaParameterLayer layer, PuloniaTask task, string address) => layer switch
    {
        PuloniaParameterLayer.Default => "default/" + task.TaskType,
        PuloniaParameterLayer.Settings => "settings",
        PuloniaParameterLayer.Node => address,
        _ => throw new ArgumentOutOfRangeException(nameof(layer), layer, "未知的参数来源层级。")
    };

    /// <summary>
    /// 生成写入运行快照的共享设置来源文本：default、node/&lt;地址&gt; 或 profile/&lt;方案 ID&gt;@&lt;地址&gt;。
    /// </summary>
    private static string DescribeSettingSource(PuloniaSettingSource source) => source.Kind switch
    {
        PuloniaSettingSourceKind.Default => "default",
        PuloniaSettingSourceKind.Node => "node/" + source.Level!.Location,
        PuloniaSettingSourceKind.Profile => "profile/" + source.Level!.Node.ProfileId + "@" + source.Level.Location,
        _ => throw new ArgumentOutOfRangeException(nameof(source), source.Kind, "未知的共享设置来源。")
    };

    /// <summary>
    /// 合并策略的每个可继承字段，0 不被当成未填写。
    /// </summary>
    private static PuloniaTaskPolicy MergePolicy(PuloniaTaskPolicy inherited, PuloniaTaskPolicy current) => new()
    {
        TimeoutSeconds = current.TimeoutSeconds ?? inherited.TimeoutSeconds,
        FailureBehavior = current.FailureBehavior ?? inherited.FailureBehavior ?? "stop_plan",
        MaxRetries = current.MaxRetries ?? inherited.MaxRetries ?? 0,
        RetryDelaySeconds = current.RetryDelaySeconds ?? inherited.RetryDelaySeconds ?? 0
    };

    /// <summary>
    /// 缓存每份计划及其参数来源，重复引用始终使用同一修订。
    /// 计划已由 <see cref="PuloniaTaskValidator.ValidatePlanReferencesAsync"/> 校验，这里直接输出，不再重复校验。
    /// </summary>
    private static void RegisterPlan(BuildContext context, PuloniaTaskPlan plan)
    {
        context.Plans.Add(plan.Id, plan);
        context.PlanJson.Add(plan.Id, PuloniaTaskJson.Write(plan));
    }

    /// <summary>
    /// 把本地资源路径解析为绝对路径；相对路径以能力的资源目录为基准，没有时使用准备选项的资源基础目录。
    /// </summary>
    private static string ResolvePath(BuildContext context, string path, string? baseDirectory = null)
        => Path.GetFullPath(path, Path.GetFullPath(baseDirectory ?? context.Options.BaseDirectory));

    /// <summary>
    /// 有限扫描目录，跳过重解析点并稳定排序；访问失败不能生成空占位。
    /// </summary>
    private static string[] EnumerateFiles(BuildContext context, string path, string pattern, bool recursive, string address)
    {
        var key = (path, pattern, recursive);
        if (context.DirectoryFiles.TryGetValue(key, out var cached))
            return cached;
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new PuloniaTaskValidationException(address, "目录引用不能直接指向重解析点。");
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = false,
                AttributesToSkip = FileAttributes.ReparsePoint
            };
            var pending = new Stack<(string Directory, int Depth)>();
            pending.Push((path, 0));
            var directoryCount = 1;
            var files = new List<string>();
            while (pending.TryPop(out var current))
            {
                context.Cancellation.ThrowIfCancellationRequested();
                foreach (var file in Directory.EnumerateFiles(current.Directory, pattern, options))
                {
                    context.Cancellation.ThrowIfCancellationRequested();
                    if (files.Count >= context.Options.MaxNodes)
                        throw new PuloniaTaskValidationException(address, "资源目录超过扫描数量限制。");
                    files.Add(file);
                }
                if (!recursive)
                    continue;
                foreach (var directory in Directory.EnumerateDirectories(current.Directory, "*", options))
                {
                    context.Cancellation.ThrowIfCancellationRequested();
                    if (current.Depth >= context.Options.MaxDepth || ++directoryCount > context.Options.MaxNodes)
                        throw new PuloniaTaskValidationException(address, "目录层级或数量超过限制，不能只展开部分内容。");
                    pending.Push((directory, current.Depth + 1));
                }
            }
            files.Sort(StringComparer.OrdinalIgnoreCase);
            var result = files.ToArray();
            context.DirectoryFiles.Add(key, result);
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PuloniaTaskValidationException(address, $"无法读取引用目录 {path}：{ex.Message}", ex);
        }
    }

    /// <summary>
    /// 按本机仓库的当前内容列出目录引用中的 JSON 资源；同一目录在本次准备中只列一次。
    /// 每次列出后立即释放来源，不同时占用多个仓库，避免与其他实例的准备互相等待。
    /// </summary>
    /// <exception cref="PuloniaTaskValidationException">仓库未同步、目录不存在或文件过多</exception>
    private async Task<IReadOnlyList<string>> ListRepositoryDirectoryAsync(BuildContext context,
        ScriptResourceReference reference, bool recursive, string address)
    {
        var key = (reference.ScopeKey, recursive);
        if (context.RepositoryDirectories.TryGetValue(key, out var cached))
            return cached;
        try
        {
            using var snapshot = await _repositories.OpenCurrentAsync(reference.RepositoryId, context.Cancellation)
                .ConfigureAwait(false);
            var files = ScriptRepositoryStore.ListDirectoryResources(snapshot, reference.RelativePath, recursive);
            if (files.Count > context.Options.MaxNodes)
                throw new PuloniaTaskValidationException(address, "资源目录超过扫描数量限制。");
            context.RepositoryDirectories.Add(key, files);
            return files;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new PuloniaTaskValidationException(address, $"无法读取引用目录 {reference.RelativePath}：{ex.Message}", ex);
        }
    }

    /// <summary>
    /// 仅属于一次准备的缓存与预算，不跨运行共享可变状态。
    /// </summary>
    private sealed class BuildContext
    {
        /// <summary>
        /// 已固定的本次选项。
        /// </summary>
        public PuloniaTaskBuildOptions Options { get; }
        /// <summary>
        /// 本次取消令牌。
        /// </summary>
        public CancellationToken Cancellation { get; }
        /// <summary>
        /// 已展开节点数量。
        /// </summary>
        public int NodeCount { get; set; }
        /// <summary>
        /// 本次固定的计划。
        /// </summary>
        public Dictionary<string, PuloniaTaskPlan> Plans { get; } = new(StringComparer.Ordinal);
        /// <summary>
        /// 序列化的计划副本。
        /// </summary>
        public Dictionary<string, string> PlanJson { get; } = new(StringComparer.Ordinal);
        /// <summary>
        /// 本次固定的设置方案。
        /// </summary>
        public Dictionary<string, PuloniaSettingsProfile> Profiles { get; } = new(StringComparer.Ordinal);
        /// <summary>
        /// 序列化的设置方案副本。
        /// </summary>
        public Dictionary<string, string> ProfileJson { get; } = new(StringComparer.Ordinal);
        /// <summary>
        /// 本次固定的战斗队伍目录；没有战斗任务时不读取。
        /// </summary>
        public PuloniaCombatTeamSettings? CombatTeams { get; set; }
        /// <summary>
        /// 本次列出的仓库目录清单，按仓库、目录和是否包含子目录索引。
        /// </summary>
        public Dictionary<(string Scope, bool Recursive), IReadOnlyList<string>> RepositoryDirectories { get; } = new();
        /// <summary>
        /// 本次扫描的本地目录清单，重复引用不重新枚举。
        /// </summary>
        public Dictionary<(string Path, string Pattern, bool Recursive), string[]> DirectoryFiles { get; } = new();

        /// <summary>
        /// 建立独立准备上下文。
        /// </summary>
        public BuildContext(PuloniaTaskBuildOptions options, CancellationToken cancellation)
        {
            Options = options;
            Cancellation = cancellation;
        }
    }
}
