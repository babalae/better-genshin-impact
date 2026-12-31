using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.GameTask.AutoCombo.ComboBuild.FishRelief;
using System;

namespace BetterGenshinImpact.GameTask.AutoCombo.ComboBuild;

/// <summary>
/// 自动连招所用服务地址的解析与校验。
///
/// 建树客户端与模型列表拉取共用同一份判定，避免两处对「地址能不能用」给出不同结论。
/// </summary>
public static class AutoComboLlmEndpoint
{
    /// <summary>
    /// 解析并校验服务地址。
    /// 发鱼站始终使用内置网关地址（忽略配置中可能残留的地址，含历史本机联调地址）；
    /// OpenAI 兼容端点必填；Anthropic 允许留空（返回 null，表示使用官方地址）。
    /// 地址非 HTTPS 且不是本机回环时直接报错：密钥会随每个请求明文发出；发鱼站不携带客户端密钥，因此内置地址不受此限制。
    /// </summary>
    public static Uri? Resolve(string endpointText, string provider, out bool isLoopback)
    {
        if (provider == AutoComboLlmProvider.FishRelief)
        {
            // 发鱼站由客户端内置地址，用户无需填写；配置里的旧值保留但不再生效
            return LlmEndpoint.Parse(FishReliefGateway.DefaultEndpoint, out isLoopback, allowsInsecure: true);
        }

        if (string.IsNullOrWhiteSpace(endpointText))
        {
            if (provider == AutoComboLlmProvider.OpenAiCompatible)
            {
                throw new Exception("请先在任务设置页的“自动连招”卡片中配置 LLM 服务地址");
            }

            isLoopback = false;
            return null;
        }

        return LlmEndpoint.Parse(endpointText, out isLoopback);
    }

    /// <summary>
    /// 是否需要配置密钥：发鱼站由网关统一鉴权，客户端密钥可留空；本机回环地址同样豁免（本地中转/本地模型）。
    /// </summary>
    public static bool RequiresApiKey(string provider, bool isLoopback)
    {
        return provider != AutoComboLlmProvider.FishRelief && !isLoopback;
    }
}
