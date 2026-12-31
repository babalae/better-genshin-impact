using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Llm;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Llm;

/// <summary>
/// 统一管理供应商和模型：添加、删除、获取列表和测试，见 Docs/design/ai-agent.md 第 8 节。只在界面线程使用。
/// 修改后立即保存和生效，使用模型的功能通过 <see cref="Changed"/> 更新自己的选择。
/// </summary>
public sealed class LlmModelCatalog(AllConfig config)
{
    /// <summary>同时测试的模型数量；一次加入很多模型时，避免超出服务的频率限制。</summary>
    private readonly SemaphoreSlim _testSlots = new(3);

    /// <summary>供应商和模型。</summary>
    public LlmConfig Config => config.LlmConfig;

    /// <summary>增加或删除了供应商或模型。</summary>
    public event Action? Changed;

    /// <summary>添加供应商；同一个可以添加多次，以便使用不同的密钥。</summary>
    /// <param name="preset">预置供应商。</param>
    /// <param name="name">名称，重复时加上序号。</param>
    public LlmProvider AddProvider(LlmProviderPreset preset, string name)
    {
        var names = Config.Providers.Select(item => item.Name).ToHashSet();
        var provider = new LlmProvider
        {
            PresetId = preset.Id,
            Api = preset.Api,
            Endpoint = preset.Endpoint,
            Name = names.Contains(name) ? Enumerable.Range(2, names.Count).Select(index => $"{name} {index}").First(item => !names.Contains(item)) : name
        };
        Config.Providers.Add(provider);
        Changed?.Invoke();
        return provider;
    }

    /// <summary>删除供应商和它的密钥；正在使用其中模型的功能改用剩下的第一个模型。</summary>
    public void RemoveProvider(LlmProvider provider)
    {
        Config.Providers.Remove(provider);
        LlmApiKeyStore.Delete(provider.Id);
        Changed?.Invoke();
    }

    /// <summary>加入一个模型并立即测试；已经有同名模型时不重复加入。</summary>
    public void AddModel(LlmProvider provider, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || provider.Models.Any(model => model.Name == name))
        {
            return;
        }

        var model = new LlmModel { Name = name };
        provider.Models.Add(model);
        Changed?.Invoke();
        _ = TestAsync(provider, model);
    }

    /// <summary>删除一个模型。</summary>
    public void RemoveModel(LlmProvider provider, LlmModel model)
    {
        provider.Models.Remove(model);
        Changed?.Invoke();
    }

    /// <summary>取得供应商提供的全部模型；填写的地址不对时改正。</summary>
    /// <exception cref="Exception">没有取到，说明可以直接展示。</exception>
    public async Task<IReadOnlyList<string>> FetchModelsAsync(LlmProvider provider, CancellationToken ct)
    {
        var connection = new LlmConnection(provider.Api, provider.Endpoint, LlmApiKeyStore.Read(provider.Id), string.Empty);
        // 预置的地址是准确的，失败时不尝试其他写法，这样才能看到真正的原因
        var (models, correctedEndpoint) = await LlmModelListFetcher.FetchAsync(provider.Api, connection.ResolveEndpoint(), connection.ApiKey,
            triesAlternatives: provider.Endpoint != provider.Preset.Endpoint, ct);
        provider.Endpoint = correctedEndpoint ?? provider.Endpoint;
        return models;
    }

    /// <summary>测试一个模型，结果写在模型上。发鱼站会重建提示词，测试没有意义，直接跳过。</summary>
    public async Task TestAsync(LlmProvider provider, LlmModel model)
    {
        if (model.IsTesting || provider.Api == LlmApi.FishRelief)
        {
            return;
        }

        model.IsTesting = true;
        model.TestError = null;
        await _testSlots.WaitAsync();
        try
        {
            // 排队期间可能已经删除
            if (Config.Providers.Contains(provider) && provider.Models.Contains(model))
            {
                var test = await LlmModelTester.TestAsync(new LlmModelSelection(provider, model).Connect(), CancellationToken.None);
                (model.SupportsTools, model.SupportsImages, model.ReturnsReasoning) = (test.SupportsTools, test.SupportsImages, test.ReturnsReasoning);
            }
        }
        catch (Exception exception)
        {
            model.TestError = LlmErrors.Describe(exception);
        }
        finally
        {
            _testSlots.Release();
            model.IsTesting = false;
        }
    }
}
