using BetterGenshinImpact.Service.Agent.Model;
using System;
using System.Diagnostics;
using System.Windows.Threading;

namespace BetterGenshinImpact.ViewModel.Pages.Agent;

/// <summary>
/// 让助手的回复一个个字地显示。模型服务常常一次发来一大段，短的回复甚至一次到齐，收到就显示会一段段跳出来，看不出正在输出。
/// 只影响显示，不改变回复的内容，也不拖慢对话。
/// </summary>
public sealed class AgentReplyTyping
{
    /// <summary>隔多久显示一次新的文字。</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(30);

    /// <summary>最慢每秒显示多少字。</summary>
    private const double MinSpeed = 50;

    /// <summary>还没有显示的文字按多少秒显示完来决定速度，长的回复也最多落后这么久。</summary>
    private const double CatchUpSeconds = 3;

    /// <summary>一次最多按多少秒计算。界面卡顿时间隔会很长，不限制就会一下子补出一大段。</summary>
    private const double MaxStepSeconds = 0.06;

    /// <summary>定时显示新的文字，只在有回复要显示时运行。</summary>
    private readonly DispatcherTimer _timer;

    /// <summary>距离上一次显示多久；定时器的间隔不准，按实际时间计算才能保持匀速。</summary>
    private readonly Stopwatch _clock = new();

    /// <summary>正在显示的回复；没有时为 null。</summary>
    private AgentReply? _reply;

    /// <summary>显示到第几个字；每次增加的往往不是整数，所以保留小数。</summary>
    private double _position;

    /// <summary>现在每秒显示多少字；只加快不减慢，赶上后才恢复，避免忽快忽慢。</summary>
    private double _speed;

    /// <summary>建立定时器。</summary>
    public AgentReplyTyping()
    {
        // 默认的优先级很低，界面忙时轮不到
        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = Interval };
        _timer.Tick += (_, _) => Type();
    }

    /// <summary>开始显示一段新的回复，直到它生成完毕并且全部显示出来。</summary>
    /// <param name="reply">刚开始生成的回复。</param>
    public void Start(AgentReply reply)
    {
        Finish();
        _reply = reply;
        _position = 0;
        _speed = MinSpeed;
        reply.IsTyping = true;
        _clock.Restart();
        _timer.Start();
    }

    /// <summary>不再逐字显示，立即显示完整的回复。</summary>
    public void Finish()
    {
        _timer.Stop();
        if (_reply is { } reply)
        {
            reply.TypedText = reply.Text;
            reply.IsTyping = false;
            _reply = null;
        }
    }

    /// <summary>显示这段时间里应该出现的文字。</summary>
    private void Type()
    {
        // 1. 按积压的多少决定速度
        var text = _reply!.Text;
        _speed = Math.Max(_speed, (text.Length - _position) / CatchUpSeconds);
        _position += _speed * Math.Min(_clock.Elapsed.TotalSeconds, MaxStepSeconds);
        _clock.Restart();
        if (_position >= text.Length)
        {
            _position = text.Length;
            _speed = MinSpeed;
        }

        // 2. 表情由两个字符组成，不从中间断开
        var length = (int)_position;
        if (length > 0 && length < text.Length && char.IsHighSurrogate(text[length - 1]))
        {
            length--;
        }

        _reply.TypedText = text[..length];

        // 3. 生成完毕，并且已经全部显示
        if (!_reply.IsStreaming && length == text.Length)
        {
            Finish();
        }
    }
}
