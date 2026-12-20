using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.Pulonia.Models;

namespace BetterGenshinImpact.Pulonia.Services;

/// <summary>战斗队伍目录的读取与保存，复用计划存储的写锁、修订校验与原子替换。</summary>
public sealed partial class PuloniaTaskStore
{
    /// <summary>战斗队伍目录文件名，相对于 User/Pulonia。</summary>
    private const string CombatTeamSettingsFileName = "combat-teams.json";

    /// <summary>战斗队伍目录文件的完整路径。</summary>
    private string CombatTeamSettingsPath => Path.Combine(RootDirectory, CombatTeamSettingsFileName);

    /// <summary>
    /// 读取战斗队伍目录。文件尚不存在时（首次使用）在写锁内建立只含“默认队伍”的目录并落盘，
    /// 保证各实例首次读取时引用的是同一支已保存的队伍。
    /// </summary>
    /// <param name="ct">取消令牌。</param>
    /// <returns>目录的独立副本。</returns>
    public async Task<PuloniaCombatTeamSettings> LoadCombatTeamsAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (await ReadCombatTeamsAsync(ct).ConfigureAwait(false) is { } existing)
                return existing;
            using var writerLock = await AcquireWriterLockAsync(ct).ConfigureAwait(false);
            // 等待写锁期间其他进程可能已经建立目录，拿到写锁后重新检查
            if (await ReadCombatTeamsAsync(ct).ConfigureAwait(false) is { } created)
                return created;
            var initial = PuloniaCombatTeamSettings.CreateInitial();
            await WriteAtomicallyAsync(CombatTeamSettingsPath, PuloniaTaskJson.Write(initial), ct).ConfigureAwait(false);
            return initial;
        }
        finally { _gate.Release(); }
    }

    /// <summary>
    /// 校验后保存整个战斗队伍目录；移除的队伍仍被已保存的计划或设置方案使用时拒绝保存，并列出使用位置。
    /// </summary>
    /// <param name="settings">要保存的目录草稿，调用方对象不会被修改。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>保存后的新修订副本。</returns>
    /// <exception cref="InvalidOperationException">目录不合法、已被其他编辑修改，或移除的队伍仍在使用。</exception>
    public async Task<PuloniaCombatTeamSettings> SaveCombatTeamsAsync(PuloniaCombatTeamSettings settings,
        CancellationToken ct = default)
    {
        var candidate = PuloniaTaskJson.Read<PuloniaCombatTeamSettings>(PuloniaTaskJson.Write(settings));
        ValidateCombatTeams(candidate);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            using var writerLock = await AcquireWriterLockAsync(ct).ConfigureAwait(false);
            var current = await ReadCombatTeamsAsync(ct).ConfigureAwait(false);
            if (candidate.Revision != (current?.Revision ?? 0))
                throw new InvalidOperationException("战斗队伍已被其他窗口或实例修改，请重新打开后再编辑。");

            // 检查和保存共用写锁，避免其他实例在检查后新增引用
            foreach (var removed in current?.Teams.Where(team => candidate.Find(team.Id) is null) ?? [])
            {
                var users = await ListCombatTeamUsersAsync(removed.Id, ct).ConfigureAwait(false);
                if (users.Count > 0)
                    throw new InvalidOperationException(
                        $"{string.Join("、", users)} 仍在使用战斗队伍“{removed.Name}”，请先改掉后再删除。");
            }
            candidate.Revision = checked(candidate.Revision + 1);
            await WriteAtomicallyAsync(CombatTeamSettingsPath, PuloniaTaskJson.Write(candidate), ct).ConfigureAwait(false);
            return candidate;
        }
        finally { _gate.Release(); }
    }

    /// <summary>读取并校验目录文件；文件不存在时返回 null，损坏时明确报错，不能偷偷换成新目录。</summary>
    private async Task<PuloniaCombatTeamSettings?> ReadCombatTeamsAsync(CancellationToken ct)
    {
        if (await ReadIfExistsAsync(CombatTeamSettingsPath, ct).ConfigureAwait(false) is not { } json)
            return null;
        var settings = PuloniaTaskJson.Read<PuloniaCombatTeamSettings>(json);
        ValidateCombatTeams(settings);
        return settings;
    }

    /// <summary>列出使用指定战斗队伍的已保存计划和设置方案；读不出的文件无法确认引用，直接报错。</summary>
    private async Task<IReadOnlyList<string>> ListCombatTeamUsersAsync(string teamId, CancellationToken ct)
    {
        var users = new List<string>();
        foreach (var path in EnumerateJsonFiles("plans"))
        {
            var plan = await ReadPlanAsync(path, Path.GetFileNameWithoutExtension(path), ct).ConfigureAwait(false);
            if (plan is not null && PuloniaCombatTeamResolver.UsesTeam(plan, teamId))
                users.Add("计划“" + plan.Name + "”");
        }
        foreach (var path in EnumerateJsonFiles("profiles"))
        {
            var profile = await ReadProfileAsync(path, Path.GetFileNameWithoutExtension(path), ct).ConfigureAwait(false);
            if (profile is not null && PuloniaCombatTeamResolver.UsesTeam(profile.Settings, teamId))
                users.Add("设置方案“" + profile.Name + "”");
        }
        // 快速运行按用途选择的队伍被删除后会重新询问，不阻止删除；只有单独为某一条写进参数的引用无法自动处理
        var quickRun = await ReadQuickRunAsync(ct).ConfigureAwait(false);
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
