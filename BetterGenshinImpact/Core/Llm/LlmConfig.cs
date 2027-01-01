using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace BetterGenshinImpact.Core.Llm;

/// <summary>供应商和模型，AI 助手和自动连招共用。各功能只保存自己选了哪个模型（<see cref="LlmModelReference"/>）。</summary>
[Serializable]
public partial class LlmConfig : ObservableObject
{
    /// <summary>用户添加的供应商。</summary>
    public ObservableCollection<LlmProvider> Providers { get; set; } = [];

    /// <summary>列出一项功能可以使用的模型。</summary>
    /// <param name="allowsFishRelief">是否包括发鱼站；它只能用于自动连招。</param>
    public IEnumerable<LlmModelSelection> List(bool allowsFishRelief = false)
        => from provider in Providers
            where allowsFishRelief || provider.Api != LlmApi.FishRelief
            from model in provider.Models
            select new LlmModelSelection(provider, model);

    /// <summary>取得一项功能实际使用的模型：没有选择，或选择的模型已经删除时，使用第一个。</summary>
    /// <param name="reference">这项功能保存的选择。</param>
    /// <param name="allowsFishRelief">是否包括发鱼站。</param>
    /// <returns>还没有可用的模型时为 null。</returns>
    public LlmModelSelection? Find(LlmModelReference? reference, bool allowsFishRelief = false)
    {
        var models = List(allowsFishRelief).ToArray();
        return models.FirstOrDefault(item => item.Reference == reference) ?? models.FirstOrDefault();
    }
}

/// <summary>保存在各功能设置中的选择。</summary>
/// <param name="ProviderId">供应商的标识。</param>
/// <param name="Model">模型名称。</param>
public sealed record LlmModelReference(string ProviderId, string Model);

/// <summary>可以使用的一个模型和它的供应商。</summary>
/// <param name="Provider">供应商。</param>
/// <param name="Model">模型。</param>
public sealed record LlmModelSelection(LlmProvider Provider, LlmModel Model)
{
    /// <summary>写入功能设置的内容。</summary>
    public LlmModelReference Reference => new(Provider.Id, Model.Name);

    /// <summary>取得连接，此时读取密钥。</summary>
    public LlmConnection Connect()
        => new(Provider.Api, Provider.Endpoint, LlmApiKeyStore.Read(Provider.Id), Model.Name) { ReturnsReasoning = Model.ReturnsReasoning };
}
