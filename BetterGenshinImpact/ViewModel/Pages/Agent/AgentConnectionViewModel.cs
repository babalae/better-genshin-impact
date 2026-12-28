using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.Service.Agent;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.ViewModel.Pages.Agent;

/// <summary>连接模型的表单。测试通过后才能保存，保存后通知页面回到对话。</summary>
public sealed partial class AgentConnectionViewModel(AgentConnectionService connections) : ObservableObject
{
    /// <summary>是否使用 Anthropic；否则为 OpenAI 兼容服务。</summary>
    [ObservableProperty]
    private bool _isAnthropic;

    /// <summary>服务地址。</summary>
    [ObservableProperty]
    private string _endpoint = string.Empty;

    /// <summary>密钥。</summary>
    [ObservableProperty]
    private string _apiKey = string.Empty;

    /// <summary>模型名称。</summary>
    [ObservableProperty]
    private string _model = string.Empty;

    /// <summary>服务提供的模型，供选择。</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _models = [];

    /// <summary>是否正在测试或获取列表。</summary>
    [ObservableProperty]
    private bool _isWorking;

    /// <summary>出错的说明；没有时为 null。</summary>
    [ObservableProperty]
    private string? _error;

    /// <summary>测试结果；还没有测试或修改过内容时为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReplyText))]
    private AgentConnectionTest? _test;

    /// <summary>能否使用自动连招的连接。</summary>
    [ObservableProperty]
    private bool _canUseAutoCombo;

    /// <summary>回复测试的说明。</summary>
    public string ReplyText => Test is null ? string.Empty
        : string.Format(I18nService.Instance.Translate("{0} 秒开始回复"), Test.ReplyDelay.TotalSeconds.ToString("0.0"));

    /// <summary>连接已保存。</summary>
    public event EventHandler? Saved;

    /// <summary>停止正在进行的测试。</summary>
    private CancellationTokenSource? _cancellation;

    /// <summary>显示已保存的连接。</summary>
    public void Load()
    {
        Fill(connections.Load());
        CanUseAutoCombo = connections.FindAutoComboConnection() is not null;
    }

    /// <summary>离开表单时停止测试，不再保留填写的密钥。</summary>
    public void Close()
    {
        _cancellation?.Cancel();
        ApiKey = string.Empty;
    }

    /// <summary>填入自动连招正在使用的连接。</summary>
    [RelayCommand]
    private void UseAutoCombo()
    {
        if (connections.FindAutoComboConnection() is { } connection)
        {
            Fill(connection);
        }
    }

    /// <summary>获取可用的模型。</summary>
    [RelayCommand]
    private Task FetchModelsAsync() => WorkAsync(async ct =>
    {
        var (models, correctedEndpoint) = await connections.FetchModelsAsync(Read(), ct);
        Models = models;
        Endpoint = correctedEndpoint ?? Endpoint;
    });

    /// <summary>实际调用一次模型。</summary>
    [RelayCommand]
    private Task TestConnectionAsync() => WorkAsync(async ct =>
    {
        Test = null;
        Test = await connections.TestAsync(Read(), ct);
    });

    /// <summary>保存并开始使用。</summary>
    [RelayCommand]
    private void Save()
    {
        if (Test is not { } test)
        {
            return;
        }

        try
        {
            connections.Save(Read(), test.SupportsTools);
        }
        catch (Exception exception)
        {
            Error = string.Format(I18nService.Instance.Translate("密钥没有保存：{0}"), exception.Message);
            return;
        }

        Saved?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>执行一次网络请求，显示进度和错误。</summary>
    private async Task WorkAsync(Func<CancellationToken, Task> action)
    {
        if (IsWorking)
        {
            return;
        }

        using var cancellation = _cancellation = new CancellationTokenSource();
        IsWorking = true;
        Error = null;
        try
        {
            await action(cancellation.Token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // 用户离开了表单
        }
        catch (Exception exception)
        {
            Error = LlmErrors.Describe(exception);
        }
        finally
        {
            _cancellation = null;
            IsWorking = false;
        }
    }

    /// <summary>读取填写的内容。</summary>
    private LlmConnection Read() => new(IsAnthropic ? LlmProvider.Anthropic : LlmProvider.OpenAiCompatible, Endpoint, ApiKey, Model);

    /// <summary>填写表单。</summary>
    private void Fill(LlmConnection connection)
    {
        IsAnthropic = connection.Provider == LlmProvider.Anthropic;
        Endpoint = connection.Endpoint;
        ApiKey = connection.ApiKey;
        Model = connection.Model;
        Models = [];
        Error = null;
    }

    /// <summary>修改内容后，之前的测试结果不再有效。</summary>
    partial void OnIsAnthropicChanged(bool value)
    {
        Test = null;
        Models = [];
    }

    /// <summary>修改内容后，之前的测试结果不再有效。</summary>
    partial void OnEndpointChanged(string value) => Test = null;

    /// <summary>修改内容后，之前的测试结果不再有效。</summary>
    partial void OnApiKeyChanged(string value) => Test = null;

    /// <summary>修改内容后，之前的测试结果不再有效。</summary>
    partial void OnModelChanged(string value) => Test = null;
}
