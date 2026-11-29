using BetterGenshinImpact.GameTask.AutoCombo.ComboBuild;
using BetterGenshinImpact.GameTask.AutoCombo.ComboPersist;
using BetterGenshinImpact.GameTask.AutoFight.Model;
using CsTrees.Blackboard;
using CsTrees.Display;
using Microsoft.Extensions.Logging.Abstractions;
using System;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Xunit.Abstractions;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoComboTests;

/// <summary>
/// S3 手工联调：真实 LLM 建树 → 落盘 → 读盘 → 回放。
/// <para>
/// 需要外部模型服务，默认不参与 CI：未设置 <c>BGI_LLM_ENDPOINT</c> 时直接返回（视为跳过）。
/// 运行方式见 <c>bettergi-cuda/AUTOCOMBO-PERSISTENCE-PLAN.md</c> 的「S3 验收」。
/// </para>
/// </summary>
[Trait("Category", "LlmManual")]
public class ComboTreeLlmIntegrationTests : ComboPersistTestBase
{
    private const string EndpointVar = "BGI_LLM_ENDPOINT";
    private const string ApiKeyVar = "BGI_LLM_API_KEY";
    private const string ModelVar = "BGI_LLM_MODEL";

    private static readonly string[] Team = ["雷电将军", "行秋", "香菱", "班尼特"];

    private readonly ITestOutputHelper _output;

    public ComboTreeLlmIntegrationTests(ITestOutputHelper output) => _output = output;

    private static Avatar CreateAvatar(string name)
    {
        // 建树全程只读取 Name，不触碰运行时句柄，因此跳过依赖 GameRuntime 的构造函数
        var avatar = (Avatar)RuntimeHelpers.GetUninitializedObject(typeof(Avatar));
        avatar.Name = name;
        avatar.ManualSkillCd = -1;
        return avatar;
    }

    [Fact]
    public async Task RealLlm_BuildsTree_ThatRoundTripsThroughDisk()
    {
        var endpoint = Environment.GetEnvironmentVariable(EndpointVar);
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            // 未配置模型服务：跳过（CI 不跑网络用例）
            return;
        }

        var config = new AutoComboBuildConfig
        {
            Provider = AutoComboLlmProvider.OpenAiCompatible,
            PlanningLlmEndpoint = endpoint,
            ApiKey = Environment.GetEnvironmentVariable(ApiKeyVar) ?? "",
            ModelName = Environment.GetEnvironmentVariable(ModelVar) ?? "deepseek-v4.1-flash",
        };

        var avatars = Team.Select(CreateAvatar).ToArray();

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(12));
        var session = await AutoComboBuildTask.BuildComboTreeAsync(avatars, config, NullLogger.Instance, cts.Token);

        // 1. 提取成功：能生成可落盘的文档
        Assert.NotNull(session.Document);
        var document = session.Document!;
        Assert.Equal(Team, document.AvatarNames);
        Assert.True(document.Main.CountNodes() > 1, "主树至少应有根节点与一个动作节点");

        var liveAscii = Display.AsciiTree(session.Builder.Build());
        _output.WriteLine($"模型：{config.ModelName}");
        _output.WriteLine($"主树节点数：{document.Main.CountNodes()}，兜底：{(document.Fallback is null ? "无" : document.Fallback.CountNodes().ToString())}");
        _output.WriteLine("—— 现场建树 ——");
        _output.WriteLine(liveAscii);
        _output.WriteLine("—— 落盘 JSON ——");
        _output.WriteLine(JsonSerializer.Serialize(document, ComboTreeStore.JsonOptions));

        // 2. 文档回放与现场建树完全一致
        var fromDocument = ComboTreeReplayer.ReplayMain(document.Main, avatars, new Blackboard());
        Assert.Equal(liveAscii, Display.AsciiTree(fromDocument.Build()));

        // 3. 落盘 → 读盘 → 回放仍然一致（这是「退出程序后行为树不丢」的完整链路）
        document.Id = "llm-e2e";
        document.Name = "LLM 联调";
        var store = CreateStore();
        store.Save(document);

        var loaded = store.Load("llm-e2e");
        Assert.NotNull(loaded);

        var (replayedMain, replayedFallback) = ComboTreeReplayer.ReplayDocument(loaded!, avatars, new Blackboard());
        Assert.Equal(liveAscii, Display.AsciiTree(replayedMain.Build()));
        Assert.NotNull(replayedFallback.Build());
    }
}
