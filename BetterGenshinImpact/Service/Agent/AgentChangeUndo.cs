using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.Agent.Model;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>
/// 撤销助手的修改：执行前记下原来的内容，撤销时写回；之后又被改过的不覆盖。支持设置、在哪里玩、任务计划和战斗队伍。
/// </summary>
/// <param name="getOperations">取得执行对外操作的入口，用来读写设置。</param>
/// <param name="store">账号、任务计划和战斗队伍的存储。</param>
/// <param name="logger">日志。</param>
public sealed class AgentChangeUndo(Func<ExternalOperationDispatcher> getOperations, PuloniaTaskStore store, ILogger<AgentChangeUndo> logger)
{
    /// <summary>修改任务计划的操作。</summary>
    private const string UpdatePlanId = "plans.update";

    /// <summary>修改战斗队伍的操作。</summary>
    private const string UpdateCombatTeamsId = "combatTeams.update";

    /// <summary>可以撤销的操作。</summary>
    public static IReadOnlySet<string> SupportedOperations { get; } = new HashSet<string>
    {
        AgentApprovalDescriber.UpdateSettingsId, AgentApprovalDescriber.SetPlaceId, UpdatePlanId, UpdateCombatTeamsId
    };

    /// <summary>执行前记下原来的内容；操作不能撤销或参数不正确时返回 null。</summary>
    /// <param name="operationId">操作 ID。</param>
    /// <param name="arguments">操作的参数；针对账号的操作已经写明账号 ID。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task<AgentChangeBackup?> BackupAsync(string operationId, JsonObject arguments, CancellationToken ct)
    {
        try
        {
            var (target, names) = operationId switch
            {
                AgentApprovalDescriber.UpdateSettingsId => ((string)arguments["section"]!, arguments["values"]!.AsObject().Select(item => item.Key).ToArray()),
                UpdatePlanId => ((string)arguments["planId"]!, []),
                _ => (string.Empty, Array.Empty<string>())
            };
            var account = (string?)arguments[ExternalOperationDispatcher.AccountArgument];
            return await ReadAsync(operationId, target, account, names, ct).ConfigureAwait(false) is { } before
                ? new AgentChangeBackup(target, before, null, account)
                : null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // 执行时会报告同样的错误，这里只影响撤销
            return null;
        }
    }

    /// <summary>执行后记下现在的内容，撤销时用来判断之后有没有被再次修改；读取失败时返回 null，表示不能撤销。</summary>
    /// <param name="operationId">操作 ID。</param>
    /// <param name="backup">执行前记下的内容。</param>
    public async Task<AgentChangeBackup?> CompleteAsync(string operationId, AgentChangeBackup backup)
    {
        try
        {
            return backup with { After = await ReadAsync(operationId, backup, CancellationToken.None).ConfigureAwait(false) };
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "记录修改结果失败，不能撤销");
            return null;
        }
    }

    /// <summary>写回原来的内容。</summary>
    /// <param name="operationId">操作 ID。</param>
    /// <param name="backup">修改前后的内容。</param>
    /// <returns>是否已经写回；之后又被改过时不覆盖，返回 false。</returns>
    public async Task<bool> RestoreAsync(string operationId, AgentChangeBackup backup)
    {
        if (backup.After is null || !JsonNode.DeepEquals(await ReadAsync(operationId, backup, CancellationToken.None).ConfigureAwait(false), backup.After))
        {
            return false;
        }

        // 计划和队伍直接写入存储，不经过对外操作：对外操作不允许写入 Shell 任务，而这里写回的是软件自己保存过的内容
        switch (operationId)
        {
            case UpdatePlanId:
                await store.SavePlanAsync(PuloniaTaskJson.ReadPlan(CreateContent(backup))).ConfigureAwait(false);
                break;
            case UpdateCombatTeamsId:
                await store.SaveCombatTeamsAsync(PuloniaTaskJson.Read<PuloniaCombatTeamSettings>(CreateContent(backup)), accountId: backup.Account).ConfigureAwait(false);
                break;
            case AgentApprovalDescriber.SetPlaceId:
                var request = backup.Before.DeepClone().AsObject();
                request[ExternalOperationDispatcher.AccountArgument] = backup.Account;
                await InvokeAsync(operationId, request, CancellationToken.None).ConfigureAwait(false);
                break;
            default:
                await InvokeAsync(operationId, new JsonObject
                {
                    ["section"] = backup.Target, ["values"] = backup.Before.DeepClone(), [ExternalOperationDispatcher.AccountArgument] = backup.Account
                }, CancellationToken.None).ConfigureAwait(false);
                break;
        }

        return true;
    }

    /// <summary>读取已备份的内容现在的样子。</summary>
    private Task<JsonObject?> ReadAsync(string operationId, AgentChangeBackup backup, CancellationToken ct)
        => ReadAsync(operationId, backup.Target, backup.Account, backup.Before.Select(item => item.Key), ct);

    /// <summary>读取内容；不存在时返回 null。</summary>
    /// <param name="operationId">操作 ID。</param>
    /// <param name="target">设置分类或计划 ID。</param>
    /// <param name="account">账号 ID；计划与账号无关，为 null。</param>
    /// <param name="names">设置名称，只读取这些设置；计划和队伍读取全部内容，不使用。</param>
    /// <param name="ct">取消令牌。</param>
    private async Task<JsonObject?> ReadAsync(string operationId, string target, string? account, IEnumerable<string> names, CancellationToken ct)
    {
        switch (operationId)
        {
            case AgentApprovalDescriber.UpdateSettingsId:
                var values = (JsonObject)(await InvokeAsync("settings.get",
                    new JsonObject { ["section"] = target, [ExternalOperationDispatcher.AccountArgument] = account }, ct).ConfigureAwait(false))!;
                return new JsonObject(names.Where(values.ContainsKey).Select(name => KeyValuePair.Create(name, values[name]?.DeepClone())));
            case UpdatePlanId:
                return await store.LoadPlanAsync(target, ct).ConfigureAwait(false) is { } plan ? Parse(PuloniaTaskJson.WritePlan(plan)) : null;
            case UpdateCombatTeamsId:
                return Parse(PuloniaTaskJson.Write(await store.LoadCombatTeamsAsync(ct, account).ConfigureAwait(false)));
            case AgentApprovalDescriber.SetPlaceId:
                // 对外操作给出的是游戏现在开着的地方，这里要的是账号所选的地方
                var profile = (await store.LoadAccountSettingsAsync(ct).ConfigureAwait(false)).Accounts.Find(item => item.Id == account);
                return profile is null ? null : new JsonObject { ["place"] = JsonNamingPolicy.CamelCase.ConvertName(profile.Place.ToString()) };
            default:
                return null;
        }
    }

    /// <summary>要写回的内容：修订号换成现在的，其余与修改前相同。</summary>
    private static string CreateContent(AgentChangeBackup backup)
    {
        var content = backup.Before.DeepClone().AsObject();
        content["revision"] = backup.After!["revision"]!.DeepClone();
        return content.ToJsonString();
    }

    /// <summary>解析为 JSON 对象。</summary>
    private static JsonObject Parse(string json) => JsonNode.Parse(json)!.AsObject();

    /// <summary>执行一个对外操作；放到后台，不影响界面。</summary>
    private Task<object?> InvokeAsync(string operationId, JsonObject arguments, CancellationToken ct)
        => Task.Run(() => getOperations().InvokeAsync(operationId, arguments, ct), ct);
}
