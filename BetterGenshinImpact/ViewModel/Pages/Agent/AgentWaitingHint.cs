using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.Agent;
using BetterGenshinImpact.Service.Agent.Model;
using BetterGenshinImpact.Service.GameHosting;
using BetterGenshinImpact.Service.I18n;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows.Threading;

namespace BetterGenshinImpact.ViewModel.Pages.Agent;

/// <summary>
/// 等待助手回复时，显示在转圈旁边的一句话。文案和场景都在 <see cref="AgentWaitingTexts"/> 中，这里只负责挑选和更换。
/// 做法是定时查看对话进行到哪一步，不需要对话服务通知。
/// </summary>
public sealed partial class AgentWaitingHint : ObservableObject
{
    /// <summary>隔多久查看一次对话。</summary>
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>同一个场景中，一句话显示多久。</summary>
    private static readonly TimeSpan SentenceDuration = TimeSpan.FromSeconds(8);

    /// <summary>一步等了多久后显示时间，让用户知道没有卡住。</summary>
    private static readonly TimeSpan ElapsedDelay = TimeSpan.FromSeconds(10);

    /// <summary>想了多久算有点久。</summary>
    private static readonly TimeSpan LongWait = TimeSpan.FromSeconds(20);

    /// <summary>想了多久算很久。</summary>
    private static readonly TimeSpan VeryLongWait = TimeSpan.FromSeconds(60);

    /// <summary>平均几句“思考中”里有一句与时段或节日有关。</summary>
    private const int OccasionOdds = 8;

    /// <summary>要显示的文字；为空时只显示转圈。</summary>
    [ObservableProperty]
    private string _text = string.Empty;

    /// <summary>对话服务。</summary>
    private readonly AgentService _service;

    /// <summary>各账号的游戏，用来判断操作键鼠时是否占用用户的鼠标。</summary>
    private readonly Lazy<AccountGameService> _games;

    /// <summary>定时查看对话，只在回复期间运行。</summary>
    private readonly DispatcherTimer _timer;

    /// <summary>当前这一步用了多久。</summary>
    private readonly Stopwatch _stepTime = new();

    /// <summary>当前这句话显示了多久。</summary>
    private readonly Stopwatch _sentenceTime = new();

    /// <summary>已经用过的文案，一个场景的全部用过一遍后才重复。</summary>
    private readonly HashSet<string> _used = [];

    /// <summary>当前这一步的操作；还没有执行操作时为 null。</summary>
    private Activity? _activity;

    /// <summary>当前场景的文案；刚开始回复时为 null。</summary>
    private string[]? _choices;

    /// <summary>当前这句话。</summary>
    private string _sentence = string.Empty;

    /// <summary>这次回复是否因为用户插话而重新开始。</summary>
    private bool _isRedirected;

    /// <summary>助手执行的一个操作。</summary>
    /// <param name="CallId">调用标识。</param>
    /// <param name="OperationId">操作 ID。</param>
    /// <param name="IsRunning">是否还在执行。</param>
    /// <param name="AccountId">操作针对的账号；与账号无关时为 null。</param>
    /// <param name="Category">操作类别；直接执行的步骤不区分，为 null。</param>
    private sealed record Activity(string CallId, string OperationId, bool IsRunning, string? AccountId = null, AgentOperationCategory? Category = null);

    /// <summary>开始监听对话服务。</summary>
    public AgentWaitingHint(AgentService service, Lazy<AccountGameService> games)
    {
        _service = service;
        _games = games;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = CheckInterval };
        _timer.Tick += (_, _) => Update();
        service.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName != nameof(AgentService.IsBusy))
            {
                return;
            }

            if (service.IsBusy)
            {
                Start();
            }
            else
            {
                Stop();
            }
        };
    }

    /// <summary>开始回复。</summary>
    private void Start()
    {
        _activity = null;
        _choices = null;
        _stepTime.Restart();
        Update();
        _timer.Start();
    }

    /// <summary>回复结束。</summary>
    private void Stop()
    {
        _timer.Stop();
        Text = string.Empty;
        // 用户插话时，先停下当前回复，再处理还没有交给模型的话
        _isRedirected = _service.Conversation.Items.LastOrDefault() is AgentUserMessage { IsPending: true };
    }

    /// <summary>按对话现在的进展更新文字。</summary>
    private void Update()
    {
        // 1. 正在输出文字，不需要再说明
        if (_service.Conversation.Items.LastOrDefault() is AgentReply { IsStreaming: true })
        {
            Text = string.Empty;
            return;
        }

        // 2. 进行到下一步时重新计时
        var activity = FindActivity();
        if (activity != _activity)
        {
            _activity = activity;
            _stepTime.Restart();
        }

        // 3. 场景变了，或一句话显示得够久，才换一句
        var choices = FindChoices(activity);
        if (choices != _choices || _sentenceTime.Elapsed >= SentenceDuration)
        {
            _choices = choices;
            _sentence = Pick(choices);
            _sentenceTime.Restart();
        }

        // 4. 等得久时加上时间
        var text = Localize(_sentence);
        Text = text.Length > 0 && _stepTime.Elapsed >= ElapsedDelay ? $"{text} · {PuloniaTaskHistoryText.Duration(_stepTime.Elapsed)}" : text;
    }

    /// <summary>找到这次回复中正在执行的操作；都已完成时为最近一个。</summary>
    private Activity? FindActivity()
    {
        // 从新到旧，到用户的话或“已停止”等提示为止
        var activities = _service.Conversation.Items.Reverse()
            .TakeWhile(item => item is not (AgentUserMessage or AgentNotice))
            .SelectMany(item => item switch
            {
                AgentStepGroup group => group.Steps.Reverse().Select(step => new Activity(step.CallId, step.OperationId, step.Status == AgentStepStatus.Running)),
                AgentApproval { Status: not AgentApprovalStatus.Rejected } approval =>
                    [new Activity(approval.CallId, approval.OperationId, approval.Status == AgentApprovalStatus.Approved, approval.AccountId, approval.Category)],
                _ => Enumerable.Empty<Activity>()
            }).ToArray();
        return activities.LastOrDefault(item => item.IsRunning) ?? activities.FirstOrDefault();
    }

    /// <summary>选择现在的场景。</summary>
    /// <returns>这个场景的文案；为空时不显示。</returns>
    private string[] FindChoices(Activity? activity)
    {
        // 1. 删除、关闭游戏和退出软件时不开玩笑
        if (activity?.Category == AgentOperationCategory.Destructive)
        {
            return [];
        }

        // 2. 想得太久；操作本身需要时间，还在执行时不算
        if (activity is not { IsRunning: true } && _stepTime.Elapsed >= LongWait)
        {
            return _stepTime.Elapsed >= VeryLongWait ? AgentWaitingTexts.VeryLongWait : AgentWaitingTexts.LongWait;
        }

        // 3. 执行了操作
        if (activity is not null)
        {
            var texts = AgentWaitingTexts.Operations.FirstOrDefault(item => item.Operations.Any(id => activity.OperationId.StartsWith(id, StringComparison.Ordinal)));
            if (texts is null || (texts.OnlyWhileRunning && !activity.IsRunning))
            {
                return AgentWaitingTexts.Thinking;
            }

            return activity is { OperationId: AgentApprovalDescriber.PerformInputId, AccountId: { } accountId } && IsRemote(accountId)
                ? AgentWaitingTexts.RemoteInput : texts.Texts;
        }

        // 4. 还没有执行操作
        return _isRedirected ? AgentWaitingTexts.Redirected
            : _service.Conversation.Items.LastOrDefault() is AgentNotice ? AgentWaitingTexts.Continued
            : AgentWaitingTexts.Thinking;
    }

    /// <summary>账号是否在桌面分身或云原神里玩。</summary>
    private bool IsRemote(string accountId) => _games.Value.Find(accountId) is { Place: not GamePlace.Local };

    /// <summary>从场景的文案中随机挑一句。</summary>
    private string Pick(string[] choices)
    {
        if (choices.Length == 0)
        {
            return string.Empty;
        }

        // 1. 思考时偶尔说一句与时段或节日有关的
        if (choices == AgentWaitingTexts.Thinking && Random.Shared.Next(OccasionOdds) == 0)
        {
            var now = DateTime.Now;
            var occasions = AgentWaitingTexts.Occasions.Where(item => item.IsNow(now)).Select(item => item.Text).ToArray();
            if (occasions.Length > 0)
            {
                return occasions[Random.Shared.Next(occasions.Length)];
            }
        }

        // 2. 平时从没用过的里面挑，全部用过后重新开始
        var unused = choices.Except(_used).ToArray();
        if (unused.Length == 0)
        {
            _used.ExceptWith(choices);
            unused = choices;
        }

        var sentence = unused[Random.Shared.Next(unused.Length)];
        _used.Add(sentence);
        return sentence;
    }

    /// <summary>转换为界面语言。这些说法很难翻译，中文以外的界面统一显示“思考中”。</summary>
    private static string Localize(string sentence)
    {
        if (sentence.Length == 0)
        {
            return sentence;
        }

        var i18n = I18nService.Instance;
        return i18n.EffectiveLanguage.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? i18n.Translate(sentence) : i18n.Translate("思考中");
    }
}
