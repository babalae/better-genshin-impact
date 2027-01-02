using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.Service.Logging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Serilog.Events;

namespace BetterGenshinImpact.ViewModel.Games;

/// <summary>
/// 一个账号在桌面分身或网页版云原神中的日志，内容与遮罩上的相同。遮罩在游戏失去焦点或收起时看不到，因此在主窗口里也显示一份。
/// 只显示这次打开游戏以来的日志，游戏关闭后清空。方法都在 UI 线程上调用
/// </summary>
/// <param name="logHub">全部进程的日志</param>
/// <param name="config">记住是否展开</param>
/// <param name="ask">向 AI 助手提问</param>
public sealed partial class GameLogViewModel : ObservableObject
{
    /// <summary>
    /// 最多显示的条数，超过后去掉最旧的。
    /// </summary>
    private const int MaxCount = 1000;

    /// <summary>
    /// 每次最多取出的条数。
    /// </summary>
    private const int BatchSize = 100;

    private readonly LogHub _logHub;
    private readonly Func<string, Task> _ask;
    private readonly List<(string Time, string RawText, LogEventLevel Level)> _rawItems = [];

    /// <summary>
    /// 正在接收的日志；没有显示时为 null。
    /// </summary>
    private LogSubscription? _subscription;

    /// <summary>
    /// 显示的账号；没有显示时为 null。
    /// </summary>
    private string? _accountId;

    /// <summary>
    /// 只显示这个时间之后的日志，即这次打开游戏的时间。
    /// </summary>
    private DateTimeOffset _since;

    /// <summary>
    /// 日志，从旧到新。
    /// </summary>
    [ObservableProperty] private ObservableCollection<GameLogItem> _items = [];

    /// <summary>
    /// 是否有日志可以显示。
    /// </summary>
    [ObservableProperty] private bool _hasItems;

    /// <summary>
    /// 软件设置，其中有是否展开日志。
    /// </summary>
    public CommonConfig Config { get; }

    public GameLogViewModel(LogHub logHub, CommonConfig config, Func<string, Task> ask)
    {
        _logHub = logHub;
        Config = config;
        _ask = ask;
        PropertyChangedEventManager.AddHandler(I18nService.Instance, OnI18nPropertyChanged, nameof(I18nService.Revision));
    }

    /// <summary>
    /// 显示这次打开游戏以来的日志，已经在显示时不做任何事。
    /// </summary>
    /// <param name="game">在桌面分身或网页版云原神中打开着的游戏；没有时为 null，清空日志</param>
    public void Show(AccountGame? game)
    {
        var accountId = game?.AccountId;
        var since = game?.OpenedAt ?? default;
        if (_accountId == accountId && _since == since && (accountId is null || _subscription is not null))
        {
            return;
        }

        Stop();
        _accountId = accountId;
        _since = since;
        _rawItems.Clear();
        var items = new ObservableCollection<GameLogItem>();
        Items = items;
        HasItems = false;
        if (accountId is not null)
        {
            _subscription = _logHub.Subscribe(new LogFilter(LogEventLevel.Information, accountId, UserVisibleOnly: true));
            Append(items, _subscription.Snapshot);
            HasItems = items.Count > 0;
            _ = ReceiveAsync(_subscription);
        }
    }

    /// <summary>
    /// 不再接收新日志，已有的内容保留。
    /// </summary>
    public void Stop()
    {
        if (_subscription is { } subscription)
        {
            _subscription = null;
            _logHub.Unsubscribe(subscription.Id);
        }
    }

    /// <summary>
    /// 持续接收新日志，直到换成别的账号或停止。
    /// </summary>
    private async Task ReceiveAsync(LogSubscription subscription)
    {
        while (true)
        {
            // 没有 ConfigureAwait(false)，回到 UI 线程修改列表
            var batch = await subscription.ReadBatchAsync(BatchSize, CancellationToken.None);
            if (subscription != _subscription)
            {
                return;
            }

            Append(Items, batch);
            HasItems = Items.Count > 0;
        }
    }

    /// <summary>
    /// 加入新日志，跳过以前打开时留下的。
    /// </summary>
    private void Append(ObservableCollection<GameLogItem> items, IReadOnlyList<ExternalLogEvent> logs)
    {
        foreach (var log in logs)
        {
            if (log.TimestampUtc < _since)
            {
                continue;
            }

            while (items.Count >= MaxCount)
            {
                items.RemoveAt(0);
            }

            while (_rawItems.Count >= MaxCount)
            {
                _rawItems.RemoveAt(0);
            }

            var time = log.TimestampUtc.ToLocalTime().ToString("HH:mm:ss");
            var rawText = log.Exception is { } exception ? $"{log.Message}\n{exception.Split('\n', 2)[0].TrimEnd()}" : log.Message;
            _rawItems.Add((time, rawText, log.LevelValue));
            var text = I18nService.Instance.ConvertDisplayText(rawText);
            items.Add(new GameLogItem(time, text, log.LevelValue));
        }
    }

    /// <summary>
    /// 界面语言变化时按原文重新生成已有日志的显示文本。
    /// </summary>
    private void OnI18nPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        void Refresh()
        {
            if (_rawItems.Count == 0)
            {
                return;
            }

            var refreshed = new ObservableCollection<GameLogItem>();
            foreach (var (time, rawText, level) in _rawItems)
            {
                refreshed.Add(new GameLogItem(time, I18nService.Instance.ConvertDisplayText(rawText), level));
            }

            Items = refreshed;
            HasItems = refreshed.Count > 0;
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Refresh();
        }
        else
        {
            dispatcher.BeginInvoke(Refresh);
        }
    }

    /// <summary>
    /// 让 AI 助手解释一段日志。
    /// </summary>
    /// <param name="text">选中的日志</param>
    [RelayCommand(CanExecute = nameof(CanAskAgent))]
    private Task AskAgentAsync(string? text)
        => _ask(I18nService.Instance.Translate("这段日志是怎么回事？需要处理的话告诉我怎么做。") + "\n\n" + text);

    /// <summary>
    /// 有选中的日志时才能提问。
    /// </summary>
    private static bool CanAskAgent(string? text) => !string.IsNullOrWhiteSpace(text);

    /// <summary>
    /// 打开日志目录。
    /// </summary>
    [RelayCommand]
    private void OpenLogFolder()
    {
        var path = Global.Absolute("log");
        Directory.CreateDirectory(path);
        Process.Start("explorer.exe", path)?.Dispose();
    }
}
