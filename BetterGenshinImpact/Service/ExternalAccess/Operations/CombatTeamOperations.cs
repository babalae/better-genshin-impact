using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using System.ComponentModel;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>保存战斗队伍的参数。</summary>
/// <param name="Document">全部战斗队伍。</param>
public sealed record UpdateCombatTeamsRequest(
    [property: Description("修改后的全部战斗队伍，格式与 combatTeams.get 相同，修订号必须是读取时的修订号")] JsonObject Document);

/// <summary>任务使用的战斗队伍，内容格式与软件保存的文件一致。</summary>
public sealed class CombatTeamOperations(PuloniaTaskStore store) : IExternalOperations
{
    /// <summary>取得全部战斗队伍。</summary>
    [ExternalOperation("combatTeams.get", ExternalAccessLevel.Read, "取得账号的全部战斗队伍和默认队伍", Exposure = ExternalExposure.FirstParty)]
    public async Task<JsonNode?> GetCombatTeamsAsync(ExternalAccount account, CancellationToken ct)
        => ToNode(await store.LoadCombatTeamsAsync(ct, account.Id).ConfigureAwait(false));

    /// <summary>保存全部战斗队伍。</summary>
    [ExternalOperation("combatTeams.update", ExternalAccessLevel.Manage, "用完整内容替换账号的全部战斗队伍；仍在使用的队伍不能移除", Exposure = ExternalExposure.FirstParty)]
    public async Task<JsonNode?> UpdateCombatTeamsAsync(UpdateCombatTeamsRequest request, ExternalAccount account, CancellationToken ct)
    {
        var settings = PuloniaTaskJson.Read<PuloniaCombatTeamSettings>(request.Document.ToJsonString());
        if (settings.Revision != (await store.LoadCombatTeamsAsync(ct, account.Id).ConfigureAwait(false)).Revision)
        {
            throw new ExternalAccessException(ExternalErrorCodes.RevisionConflict, "战斗队伍已被修改，请重新读取后再保存。");
        }

        return ToNode(await store.SaveCombatTeamsAsync(settings, ct, account.Id).ConfigureAwait(false));
    }

    /// <summary>按文件格式输出。</summary>
    private static JsonNode? ToNode(object value) => JsonNode.Parse(PuloniaTaskJson.Write(value));
}
