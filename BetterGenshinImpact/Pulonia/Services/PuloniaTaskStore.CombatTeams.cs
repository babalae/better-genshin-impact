using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>各账号战斗队伍目录的读取与保存，复用计划存储的写锁、修订校验与原子替换。</summary>
public sealed partial class PuloniaTaskStore
{
    /// <summary>战斗队伍目录文件名，相对于账号的数据目录。</summary>
    internal const string CombatTeamSettingsFileName = "teams.json";

    /// <summary>队伍改为随账号保存之前的文件名，位于根目录；各账号第一次读取时从它复制，计划中的引用保持有效。</summary>
    private const string SharedCombatTeamSettingsFileName = "combat-teams.json";

    /// <summary>本进程保存了某个账号的战斗队伍目录。在写入的线程上触发，此时已经可以读到新内容。</summary>
    public event Action? CombatTeamsChanged;

    /// <summary>
    /// 读取一个账号的战斗队伍目录。文件尚不存在时（首次使用）在写锁内建立只含“默认队伍”的目录并落盘，
    /// 保证各实例首次读取时引用的是同一支已保存的队伍。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <param name="accountId">账号 ID；为空时为当前账号。</param>
    /// <returns>目录的独立副本。</returns>
    public async Task<PuloniaCombatTeamSettings> LoadCombatTeamsAsync(CancellationToken ct = default, string? accountId = null)
    {
        var path = Path.Combine(await ResolveAccountDirectoryAsync(accountId, ct).ConfigureAwait(false), CombatTeamSettingsFileName);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (await ReadCombatTeamsAsync(path, ct).ConfigureAwait(false) is { } existing)
                return existing;
            using var writerLock = await AcquireWriterLockAsync(ct).ConfigureAwait(false);
            // 等待写锁期间其他进程可能已经建立目录，拿到写锁后重新检查
            if (await ReadCombatTeamsAsync(path, ct).ConfigureAwait(false) is { } created)
                return created;
            var initial = await ReadCombatTeamsAsync(Path.Combine(RootDirectory, SharedCombatTeamSettingsFileName), ct).ConfigureAwait(false)
                          ?? PuloniaCombatTeamSettings.CreateInitial();
            await WriteAtomicallyAsync(path, PuloniaTaskJson.Write(initial), ct).ConfigureAwait(false);
            return initial;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// 校验后保存一个账号的整个战斗队伍目录；移除的队伍仍被已保存的计划使用时拒绝保存，并列出使用位置。
    /// </summary>
    /// <param name="settings">要保存的目录草稿，调用方对象不会被修改。</param>
    /// <param name="ct">取消令牌。</param>
    /// <param name="accountId">账号 ID；为空时为当前账号。</param>
    /// <returns>保存后的新修订副本。</returns>
    /// <exception cref="InvalidOperationException">目录不合法、已被其他编辑修改，或移除的队伍仍在使用。</exception>
    public async Task<PuloniaCombatTeamSettings> SaveCombatTeamsAsync(PuloniaCombatTeamSettings settings,
        CancellationToken ct = default, string? accountId = null)
    {
        var directory = await ResolveAccountDirectoryAsync(accountId, ct).ConfigureAwait(false);
        var path = Path.Combine(directory, CombatTeamSettingsFileName);
        var candidate = PuloniaTaskJson.Read<PuloniaCombatTeamSettings>(PuloniaTaskJson.Write(settings));
        ValidateCombatTeams(candidate);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var writerLock = await AcquireWriterLockAsync(ct).ConfigureAwait(false);
            var current = await ReadCombatTeamsAsync(path, ct).ConfigureAwait(false);
            if (candidate.Revision != (current?.Revision ?? 0))
                throw new InvalidOperationException("战斗队伍已在别处修改，请重新打开后再编辑。");

            // 检查和保存共用写锁，避免其他实例在检查后新增引用
            foreach (var removed in current?.Teams.Where(team => candidate.Find(team.Id) is null) ?? [])
            {
                var users = await ListCombatTeamUsersAsync(removed.Id, directory, ct).ConfigureAwait(false);
                if (users.Count > 0)
                    throw new InvalidOperationException(
                        $"{string.Join("、", users)} 仍在使用战斗队伍“{removed.Name}”，请先改掉后再删除。");
            }
            candidate.Revision = checked(candidate.Revision + 1);
            await WriteAtomicallyAsync(path, PuloniaTaskJson.Write(candidate), ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }

        CombatTeamsChanged?.Invoke();
        return candidate;
    }

    /// <summary>
    /// 把一个账号的战斗队伍目录复制给另一个账号，队伍 ID 不变，因此计划中的选择对两个账号都有效。
    /// 覆盖已有目录前在目标账号的 backup 目录另存一份。
    /// </summary>
    /// <param name="sourceId">来源账号。</param>
    /// <param name="targetId">目标账号。</param>
    /// <param name="overwrite">目标账号已有目录时是否覆盖；为 false 时保持不变。</param>
    /// <param name="ct">取消令牌。</param>
    internal async Task CopyCombatTeamsAsync(string sourceId, string targetId, bool overwrite, CancellationToken ct = default)
    {
        var directory = GetAccountDirectory(targetId);
        var path = Path.Combine(directory, CombatTeamSettingsFileName);
        if (!overwrite && File.Exists(path))
            return;
        var copy = await LoadCombatTeamsAsync(ct, sourceId).ConfigureAwait(false);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var writerLock = await AcquireWriterLockAsync(ct).ConfigureAwait(false);
            if (await ReadIfExistsAsync(path, ct).ConfigureAwait(false) is { } existing)
            {
                if (!overwrite)
                    return;
                await WriteAtomicallyAsync(Path.Combine(directory, "backup",
                    $"teams_before_copy_{DateTime.Now:yyyyMMdd_HHmmss_fff}.json"), existing, ct).ConfigureAwait(false);
            }
            // 换一个更大的修订号，仍打开着的旧编辑副本不能再覆盖它；目标文件可能已损坏，因此不读取它的修订号
            copy.Revision = Math.Max(copy.Revision, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
            await WriteAtomicallyAsync(path, PuloniaTaskJson.Write(copy), ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }

        CombatTeamsChanged?.Invoke();
    }

    /// <summary>读取并校验目录文件；文件不存在时返回 null，损坏时明确报错，不能偷偷换成新目录。</summary>
    private async Task<PuloniaCombatTeamSettings?> ReadCombatTeamsAsync(string path, CancellationToken ct)
    {
        if (await ReadIfExistsAsync(path, ct).ConfigureAwait(false) is not { } json)
            return null;
        var settings = PuloniaTaskJson.Read<PuloniaCombatTeamSettings>(json);
        ValidateCombatTeams(settings);
        return settings;
    }

    /// <summary>列出使用指定战斗队伍的已保存计划和该账号的快速运行；读不出的文件无法确认引用，直接报错。</summary>
    private async Task<IReadOnlyList<string>> ListCombatTeamUsersAsync(string teamId, string accountDirectory, CancellationToken ct)
    {
        var users = new List<string>();
        foreach (var path in EnumerateJsonFiles("plans"))
        {
            var plan = await ReadPlanAsync(path, Path.GetFileNameWithoutExtension(path), ct).ConfigureAwait(false);
            if (plan is not null && PuloniaCombatTeamResolver.UsesTeam(plan, teamId))
                users.Add("计划“" + plan.Name + "”");
        }
        // 快速运行按用途选择的队伍被删除后会重新询问，不阻止删除；只有单独为某一条写进参数的引用无法自动处理
        var quickRun = await ReadQuickRunAsync(Path.Combine(accountDirectory, QuickRunSettingsFileName), ct).ConfigureAwait(false);
        users.AddRange(quickRun.Entries.Where(item => item.Value.Parameters is { } parameters
                && (string?)parameters.SelectToken("combat." + PuloniaCombatTeamResolver.TeamIdField) == teamId)
            .Select(item => "快速运行“" + (item.Value.Name ?? item.Key) + "”"));
        return users;
    }

    /// <summary>列出根目录下某个子目录中的 JSON 文件；目录不存在时为空。</summary>
    private IEnumerable<string> EnumerateJsonFiles(string name)
    {
        var directory = Path.Combine(RootDirectory, name);
        return Directory.Exists(directory) ? Directory.EnumerateFiles(directory, "*.json") : [];
    }

    /// <summary>
    /// 校验目录结构：格式版本、至少一支队伍、ID 与名称不重复、名称非空、默认队伍存在、盾奶位有效。
    /// 策略文件不存在不阻止保存，因为文件可能稍后才放进来，由界面提示、运行入口检查。
    /// </summary>
    /// <param name="settings">待校验的目录。</param>
    /// <exception cref="InvalidOperationException">目录不合法，消息可直接展示给用户。</exception>
    internal static void ValidateCombatTeams(PuloniaCombatTeamSettings settings)
    {
        if (settings.SchemaVersion != PuloniaCombatTeamSettings.CurrentSchemaVersion)
            throw new InvalidOperationException($"不支持战斗队伍格式版本 {settings.SchemaVersion}。");
        if (settings.Revision < 0 || settings.Teams is null || settings.Teams.Any(team => team?.Setup is null))
            throw new InvalidOperationException("战斗队伍格式无效。");
        if (settings.Teams.Count == 0)
            throw new InvalidOperationException("至少需要一支战斗队伍。");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var team in settings.Teams)
        {
            PuloniaTaskValidator.ValidateId(team.Id, "combat_team/id");
            if (!ids.Add(team.Id))
                throw new InvalidOperationException("战斗队伍身份不能重复。");
            if (string.IsNullOrWhiteSpace(team.Name))
                throw new InvalidOperationException("战斗队伍名称不能为空。");
            if (!names.Add(team.Name.Trim()))
                throw new InvalidOperationException($"战斗队伍名称“{team.Name.Trim()}”重复，请起不同的名称。");
            if (!CombatSetup.IsValidGuardianAvatar(team.Setup.GuardianAvatar))
                throw new InvalidOperationException($"战斗队伍“{team.Name}”的盾奶位只能为空或 1—4。");
        }
        if (settings.Find(settings.DefaultTeamId) is null)
            throw new InvalidOperationException("请选择一支战斗队伍作为全局默认。");
    }
}
