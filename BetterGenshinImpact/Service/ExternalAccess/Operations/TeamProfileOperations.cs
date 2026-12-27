using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>保存战斗队伍的参数。</summary>
/// <param name="Document">全部战斗队伍。</param>
public sealed record UpdateCombatTeamsRequest(
    [property: Description("修改后的全部战斗队伍，格式与 combatTeams.get 相同，修订号必须是读取时的修订号")] JsonObject Document);

/// <summary>保存设置方案的参数。</summary>
/// <param name="ProfileId">方案 ID。</param>
/// <param name="Document">方案内容。</param>
public sealed record SaveProfileRequest([property: Description("方案 ID；不存在时新建")] string ProfileId,
    [property: Description("方案内容，格式与 profiles.list 相同；新建时修订号为 0，修改时为读取时的修订号")] JsonObject Document);

/// <summary>删除设置方案的参数。</summary>
/// <param name="ProfileId">方案 ID。</param>
/// <param name="Revision">读取时的修订号。</param>
public sealed record DeleteProfileRequest([property: Description("方案 ID")] string ProfileId,
    [property: Description("读取时的修订号")] long Revision);

/// <summary>任务计划使用的战斗队伍和设置方案，内容格式与软件保存的文件一致。</summary>
public sealed class TeamProfileOperations(PuloniaTaskStore store) : IExternalOperations
{
    /// <summary>取得全部战斗队伍。</summary>
    [ExternalOperation("combatTeams.get", ExternalAccessLevel.Read, "取得全部战斗队伍和默认队伍")]
    public async Task<JsonNode?> GetCombatTeamsAsync(CancellationToken ct)
        => ToNode(await store.LoadCombatTeamsAsync(ct).ConfigureAwait(false));

    /// <summary>保存全部战斗队伍。</summary>
    [ExternalOperation("combatTeams.update", ExternalAccessLevel.Manage, "用完整内容替换全部战斗队伍；仍在使用的队伍不能移除")]
    public async Task<JsonNode?> UpdateCombatTeamsAsync(UpdateCombatTeamsRequest request, CancellationToken ct)
    {
        var settings = PuloniaTaskJson.Read<PuloniaCombatTeamSettings>(request.Document.ToJsonString());
        if (settings.Revision != (await store.LoadCombatTeamsAsync(ct).ConfigureAwait(false)).Revision)
        {
            throw new ExternalAccessException(ExternalErrorCodes.RevisionConflict, "战斗队伍已被修改，请重新读取后再保存。");
        }

        return ToNode(await store.SaveCombatTeamsAsync(settings, ct).ConfigureAwait(false));
    }

    /// <summary>列出设置方案。</summary>
    [ExternalOperation("profiles.list", ExternalAccessLevel.Read, "列出任务计划可以引用的设置方案")]
    public async Task<IReadOnlyList<JsonNode?>> ListProfilesAsync(CancellationToken ct)
        => (await store.ListProfilesAsync(ct).ConfigureAwait(false)).Items.Select(ToNode).ToArray();

    /// <summary>新建或修改设置方案。</summary>
    [ExternalOperation("profiles.save", ExternalAccessLevel.Manage, "新建或修改一个设置方案")]
    public async Task<JsonNode?> SaveProfileAsync(SaveProfileRequest request, CancellationToken ct)
    {
        var document = ExternalAccessJson.ToJObject(request.Document);
        document["id"] = request.ProfileId;
        return ToNode(await store.SaveProfileAsync(PuloniaTaskJson.ReadProfile(document.ToString()), ct).ConfigureAwait(false));
    }

    /// <summary>删除设置方案。</summary>
    [ExternalOperation("profiles.delete", ExternalAccessLevel.Manage, "删除一个设置方案；仍被计划引用时拒绝")]
    public async Task DeleteProfileAsync(DeleteProfileRequest request, CancellationToken ct)
    {
        if (await store.LoadProfileAsync(request.ProfileId, ct).ConfigureAwait(false) is null)
        {
            throw new KeyNotFoundException($"没有设置方案 {request.ProfileId}。");
        }

        await store.DeleteProfileAsync(request.ProfileId, request.Revision, ct).ConfigureAwait(false);
    }

    /// <summary>按文件格式输出。</summary>
    private static JsonNode? ToNode(object value) => JsonNode.Parse(PuloniaTaskJson.Write(value));
}
