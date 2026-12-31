using BetterGenshinImpact.GameTask.QuestVoice.Core.Continuous;
using BetterGenshinImpact.GameTask.QuestVoice.Core.Ocr;
using BetterGenshinImpact.GameTask.QuestVoice.Core.Routing;
using BetterGenshinImpact.GameTask.QuestVoice.Features.Diagnostics;
using BetterGenshinImpact.GameTask.QuestVoice.Features.Continuous;
using Serilog;
using Serilog.Core;
using Serilog.Events;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.QuestVoiceTests;

/// <summary>悬浮摘要身份、顺序和结构化日志分流回归。</summary>
public sealed class QuestVoiceOverlayTests
{
    /// <summary>详细证据保留文件，摘要与其他模块通知进入悬浮，独立于全局日志等级。</summary>
    [Fact]
    public void Structured_routing_keeps_diagnostics_in_file_and_other_modules_visible()
    {
        var path = Path.Combine(Path.GetTempPath(), "qv-log-" + Guid.NewGuid().ToString("N") + ".log");
        var overlay = new Events();
        try
        {
            using (var logger = new LoggerConfiguration().MinimumLevel.Debug()
                .WriteTo.Logger(file => file.Filter.ByExcluding(QuestVoiceLog.IsSummary).WriteTo.File(path))
                .WriteTo.Logger(ui => ui.Filter.ByIncludingOnly(QuestVoiceLog.IsOverlayVisible).WriteTo.Sink(overlay))
                .CreateLogger())
            {
                QuestVoiceLog.ForDiagnostic(logger).Debug("SceneSelected {@Evidence}", new { Roi = 123, Sha256 = "proof" });
                QuestVoiceLog.ForDiagnostic(logger).Information("Voice {@Work}", new { Revision = 9, Epoch = 2 });
                logger.ForContext(QuestVoiceLog.KindProperty, QuestVoiceLog.SummaryKind).Information("OCR · 派蒙：你好");
                logger.ForContext("SourceContext", "BetterGenshinImpact.Service.QuestVoiceService")
                    .Warning(new InvalidOperationException("private detail"), "详细异常");
                logger.ForContext("SourceContext", "BetterGenshinImpact.GameTask.AutoPick.AutoPickTrigger").Information("拾取完成");
            }
            var file = File.ReadAllText(path);
            Assert.Contains("proof", file);
            Assert.Contains("Revision", file);
            Assert.Contains("private detail", file);
            Assert.DoesNotContain("OCR ·", file);
            Assert.Equal(2, overlay.Items.Count);
            Assert.Contains(overlay.Items, item => item.RenderMessage().Contains("OCR · 派蒙：你好"));
            Assert.Contains(overlay.Items, item => item.RenderMessage().Contains("拾取完成"));
        }
        finally { File.Delete(path); }
    }

    /// <summary>真正语义失效后，旧来源即使仍在同一周期也不能恢复为当前阶段。</summary>
    [Fact]
    public void Semantic_invalidation_rejects_late_voice_without_mixing_visual_versions()
    {
        var (presenter, output) = Create();
        presenter.OnFrame(Frame(2, ContinuousFrameEventKind.CandidateAccepted, text: "旧句") with { SemanticGeneration = 1 });
        presenter.OnVoice(Voice(1, ContinuousVoiceEventKind.SynthesisStarted, generation: 1));
        presenter.OnFrame(Frame(3, ContinuousFrameEventKind.Invalidated, revision: 20) with { SemanticGeneration = 2 });
        var count = output.Count;
        presenter.OnVoice(Voice(2, ContinuousVoiceEventKind.PlaybackStarted, generation: 1));
        Assert.Equal(count, output.Count);
        presenter.OnFrame(Frame(4, ContinuousFrameEventKind.CandidateAccepted, revision: 20, source: 30, text: "新句")
            with { SemanticGeneration = 3 });
        presenter.OnVoice(Voice(3, ContinuousVoiceEventKind.PlaybackStarted, revision: 20, source: 30, generation: 3));
        Assert.Equal("正在播放语音", output.Last().Text);
    }

    /// <summary>纯视觉重检保留有效语音；新候选接受后才拒绝旧语音来源。</summary>
    [Fact]
    public void Late_voice_and_frame_events_cannot_roll_back_new_dialogue()
    {
        var (presenter, output) = Create();
        presenter.OnFrame(Frame(2, ContinuousFrameEventKind.CandidateAccepted, text: "旧句"));
        presenter.OnVoice(Voice(1, ContinuousVoiceEventKind.SynthesisStarted));
        presenter.OnFrame(Frame(3, ContinuousFrameEventKind.Invalidated, revision: 2));
        presenter.OnFrame(Frame(4, ContinuousFrameEventKind.OcrStarted, revision: 2));
        var count = output.Count;
        presenter.OnVoice(Voice(2, ContinuousVoiceEventKind.SynthesisStarted));
        presenter.OnVoice(Voice(3, ContinuousVoiceEventKind.PlaybackStarted));
        presenter.OnFrame(Frame(2, ContinuousFrameEventKind.CandidateAccepted, text: "旧句"));
        Assert.Equal("正在播放语音", output.Last().Text);
        presenter.OnFrame(Frame(5, ContinuousFrameEventKind.CandidateAccepted, revision: 2, source: 20, text: "新句"));
        presenter.OnVoice(Voice(4, ContinuousVoiceEventKind.SynthesisStarted, revision: 2, source: 20));
        presenter.OnVoice(Voice(5, ContinuousVoiceEventKind.PlaybackStarted, revision: 2, source: 20));
        Assert.Equal("正在播放语音", output.Last().Text);
        count = output.Count;
        presenter.OnVoice(Voice(6, ContinuousVoiceEventKind.PlaybackStarted));
        Assert.Equal(count, output.Count);
    }

    /// <summary>停止立即屏蔽旧事件，重新启动允许相同身份的真实新会话。</summary>
    [Fact]
    public void Stop_and_restart_do_not_leak_old_events_or_permanently_deduplicate()
    {
        var (presenter, output) = Create();
        presenter.OnFrame(Frame(2, ContinuousFrameEventKind.CandidateAccepted, text: "你好"));
        presenter.StopRequested();
        var count = output.Count;
        presenter.OnVoice(Voice(2, ContinuousVoiceEventKind.PlaybackStarted));
        presenter.OnFrame(Frame(3, ContinuousFrameEventKind.CandidateAccepted, text: "迟到"));
        Assert.Equal(count, output.Count);
        presenter.Stopped(); presenter.Stopped();
        Assert.Single(output.Where(item => item.Text == "自动配音已停止"));
        presenter.BeginSession();
        presenter.OnFrame(Frame(1, ContinuousFrameEventKind.Started, revision: 0));
        presenter.OnFrame(Frame(2, ContinuousFrameEventKind.CandidateAccepted, text: "你好"));
        Assert.Equal(2, output.Count(item => item.Text.Contains("OCR ·")));
    }

    /// <summary>换行、XML特殊字符和Unicode长文本安全限长，不破坏原始业务OCR结果。</summary>
    [Fact]
    public void Dialogue_display_is_sanitized_and_bounded_without_mutating_source()
    {
        var (presenter, output) = Create();
        var raw = "<旅行者>&\"\r\n\0\ufffe\uffff" + string.Concat(Enumerable.Repeat("😀", 1000));
        var value = Frame(2, ContinuousFrameEventKind.CandidateAccepted, text: raw);
        presenter.OnFrame(value);
        var display = output.Single(item => item.Text.StartsWith("OCR ·")).Text;
        Assert.Contains("<旅行者>&\"", display);
        Assert.DoesNotContain('\0', display);
        Assert.DoesNotContain('\n', display);
        Assert.DoesNotContain('\ufffe', display);
        Assert.DoesNotContain('\uffff', display);
        Assert.EndsWith("…", display);
        Assert.True(display.EnumerateRunes().Count() < 900);
        Assert.Equal(raw, value.Ocr!.Dialogue);
    }

    /// <summary>真实OCR泵错误的异常对象和堆栈仍进入诊断通道，不止一段展示字符串。</summary>
    [Fact]
    public async Task Ocr_failure_retains_original_exception_in_diagnostic_log()
    {
        var captured = new Events();
        using var logger = new LoggerConfiguration().MinimumLevel.Debug().WriteTo.Sink(captured).CreateLogger();
        await using var fixture = new ContinuousFrameFixture();
        await using var session = new ContinuousFrameSession(ContinuousFrameGateTests.Settings, fixture.Inspect, fixture.Ocr,
            logger: QuestVoiceLog.ForDiagnostic(logger));
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        session.Event += value => { if (value.Kind == ContinuousFrameEventKind.Failed) failed.TrySetResult(); };
        await session.StartAsync();
        for (var i = 1; i <= 3; i++) await session.ObserveAsync(i, TimeSpan.FromMilliseconds(i * 200), new byte[] { 1 });
        var work = await fixture.Ocr.NextAsync();
        var error = new OcrException(OcrErrorCode.Inference, "controlled inference failure");
        work.Result.TrySetException(error);
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains(captured.Items, item => ReferenceEquals(item.Exception, error) && !QuestVoiceLog.IsOverlayVisible(item));
        Assert.False(string.IsNullOrEmpty(error.StackTrace));
    }

    /// <summary>创建已真实开始的单轮适配器。</summary>
    private static (QuestVoiceOverlayPresenter, List<(LogEventLevel Level, string Text)>) Create()
    {
        var output = new List<(LogEventLevel Level, string Text)>();
        var presenter = new QuestVoiceOverlayPresenter((level, text) => output.Add((level, text)));
        presenter.BeginSession(); presenter.OnFrame(Frame(1, ContinuousFrameEventKind.Started, revision: 0));
        return (presenter, output);
    }

    /// <summary>构造真实契约事件而非解析日志字符串。</summary>
    private static ContinuousFrameEvent Frame(long sequence, ContinuousFrameEventKind kind, long revision = 1,
        long epoch = 0, long source = 10, string? text = null)
        => new(sequence, TimeSpan.Zero, kind, revision, epoch, source, TimeSpan.Zero, "hash",
            Ocr: text is null ? null : new ImageOcrResult(1, 1, new(1, 1, []), [], "派蒙", text,
                new("model", "CPU"), DateTimeOffset.Now, DateTimeOffset.Now));

    /// <summary>配音事件携带正式候选身份和只应进入文件的详细故障。</summary>
    private static ContinuousVoiceEvent Voice(long sequence, ContinuousVoiceEventKind kind, long revision = 1,
        long epoch = 0, long source = 10, long? generation = null)
        => new(sequence, TimeSpan.Zero, kind, generation ?? revision, epoch, source,
            new(new(revision, epoch, source, TimeSpan.Zero, "hash", "layout", "派蒙", SpeakerNameStatus.Accepted, "正文", generation)),
            "secret token or stack");

    /// <summary>测试用接收端，仅收集实际Serilog事件，不替代WPF行为测试。</summary>
    private sealed class Events : ILogEventSink
    {
        /// <summary>保存实际收到的事件供断言。</summary>
        public List<LogEvent> Items { get; } = [];
        /// <summary>正常Serilog投递边界。</summary>
        public void Emit(LogEvent logEvent) => Items.Add(logEvent);
    }
}
