using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using BetterGenshinImpact.GameTask.AutoFight.Config;
using Microsoft.Extensions.Logging;

namespace BetterGenshinImpact.GameTask.AutoFight.Script;

/// <summary>共享 E 冷却时间。实测按施放关联，策略和 HUD 的估算只对各自的查询生效。</summary>
public static class ESkillCdTracker
{
    public enum FallbackType
    {
        None = 0,
        SetFull = 1,
        MinRemaining = 2
    }

    public static readonly Dictionary<string, FallbackType> CdFallbackMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["莉奈娅"] = FallbackType.SetFull,
        ["玛薇卡"] = FallbackType.MinRemaining,
        ["法尔伽"] = FallbackType.MinRemaining,
    };

    // 只在短暂读写记录时持有 Sync。识别按单次施放串行，不占用其他角色或查询的锁。
    private static readonly object Sync = new();
    private static readonly Dictionary<string, Attempt> Attempts = new(StringComparer.OrdinalIgnoreCase);
    private static CancellationTokenSource? _debounceCts;

    internal sealed class Attempt(string name, DateTime startedAt)
    {
        internal string Name { get; } = name;
        internal DateTime StartedAt { get; } = startedAt;
        internal readonly object RecognitionLock = new();
        internal DateTime SampledAt;
        internal DateTime MeasuredDeadline;
        internal DateTime ScriptDeadline;
        internal DateTime HudDeadline;
        internal bool SawCooldown;
        internal bool AppliedFallback;
        internal bool BackgroundReading;

        internal DateTime MeasuredUntil { get { lock (Sync) return MeasuredDeadline; } }
        internal bool ConfirmedCooldown { get { lock (Sync) return SawCooldown; } }
    }

    internal static Attempt Current(string name)
    {
        lock (Sync)
        {
            if (!Attempts.TryGetValue(name, out var attempt))
                Attempts[name] = attempt = new Attempt(name, default);
            return attempt;
        }
    }

    internal static Attempt BeginAttempt(string name, DateTime? startedAt = null)
    {
        lock (Sync)
        {
            var attempt = new Attempt(name, startedAt ?? DateTime.UtcNow);
            if (Attempts.TryGetValue(name, out var previous))
            {
                // 延续旧的倒计时供现有策略/HUD 展示；它不能确认这次输入成功。
                attempt.ScriptDeadline = Deadline(previous, false);
                attempt.HudDeadline = Deadline(previous, true);
            }
            return Attempts[name] = attempt;
        }
    }

    internal static Attempt BeginHudAttempt(string name, DateTime previousPoll, DateTime pressedAt)
    {
        lock (Sync)
        {
            if (Attempts.TryGetValue(name, out var attempt) && attempt.StartedAt != default)
            {
                // 延迟处理的旧按键不可替换后一次施放。
                if (attempt.StartedAt > pressedAt) return new Attempt(name, pressedAt);
                if (attempt.StartedAt > previousPoll) return attempt;
            }
            return BeginAttempt(name, pressedAt);
        }
    }

    internal static bool IsCurrent(Attempt attempt)
    {
        lock (Sync) return Attempts.TryGetValue(attempt.Name, out var current) && current == attempt;
    }

    private static bool Accepts(Attempt attempt, DateTime sampledAt) =>
        IsCurrent(attempt) && sampledAt >= attempt.StartedAt && sampledAt >= attempt.SampledAt;

    private static double Remaining(DateTime deadline) => Math.Max(0, (deadline - DateTime.UtcNow).TotalSeconds);

    private static DateTime Deadline(Attempt attempt, bool hud) => hud ? attempt.HudDeadline : attempt.ScriptDeadline;

    // 实测成为两个消费方共同的时间；之后各入口显式设置的估算仅更新对应的视图。
    private static void SetMeasurement(Attempt attempt, DateTime sampledAt, DateTime deadline)
    {
        attempt.SampledAt = sampledAt;
        attempt.MeasuredDeadline = deadline;
        attempt.ScriptDeadline = deadline;
        attempt.HudDeadline = deadline;
    }

    internal static bool NeedsMeasurement(Attempt attempt, DateTime sampledAt)
    {
        lock (Sync)
            return Accepts(attempt, sampledAt) && attempt.MeasuredDeadline == default && !attempt.BackgroundReading;
    }

    /// <summary>切人补测只取一次。前台正在识别时放弃，截图和纯查询均无需等待后台推理。</summary>
    internal static void TryObserveInBackground(Attempt attempt, DateTime sampledAt, Func<double?> read, CancellationToken ct)
    {
        if (!Monitor.TryEnter(attempt.RecognitionLock)) return;
        try
        {
            lock (Sync)
            {
                if (ct.IsCancellationRequested || !NeedsMeasurement(attempt, sampledAt)) return;
                attempt.BackgroundReading = true;
            }
            var cd = read();
            lock (Sync)
            {
                if (!ct.IsCancellationRequested && Accepts(attempt, sampledAt) && attempt.MeasuredDeadline == default)
                    RecordSeconds(attempt, sampledAt, cd);
            }
        }
        finally
        {
            lock (Sync) attempt.BackgroundReading = false;
            Monitor.Exit(attempt.RecognitionLock);
        }
    }

    private static double? RecordSeconds(Attempt attempt, DateTime sampledAt, double? cd)
    {
        if (cd is not > 0 || !double.IsFinite(cd.Value)) return null;
        SetMeasurement(attempt, sampledAt, sampledAt.AddSeconds(cd.Value));
        attempt.SawCooldown = true;
        return Remaining(attempt.MeasuredDeadline);
    }

    /// <summary>同次施放可复用仍有效的实测数字。没读到数字时，原入口可以继续用下一帧重试。</summary>
    internal static double? ObserveSeconds(Attempt attempt, DateTime sampledAt, Func<double?> read, bool reuse = true)
    {
        lock (attempt.RecognitionLock)
        {
            lock (Sync)
            {
                if (!IsCurrent(attempt) || sampledAt < attempt.StartedAt) return null;
                double remaining = Remaining(attempt.MeasuredDeadline);
                if (reuse && attempt.StartedAt != default && remaining > 0) return remaining;
                if (sampledAt < attempt.SampledAt) return null;
            }

            var cd = read();
            lock (Sync)
            {
                if (!Accepts(attempt, sampledAt)) return null;
                return RecordSeconds(attempt, sampledAt, cd) ?? (cd == 0 ? 0 : null);
            }
        }
    }

    internal static void RecordReady(Attempt attempt, DateTime sampledAt)
    {
        lock (Sync)
        {
            if (!Accepts(attempt, sampledAt)) return;
            SetMeasurement(attempt, sampledAt, sampledAt);
        }
    }

    internal static void ConfirmCooldown(Attempt attempt, DateTime sampledAt)
    {
        lock (Sync)
        {
            if (Accepts(attempt, sampledAt)) attempt.SawCooldown = true;
        }
    }

    public static double Record(string characterName, double cdSeconds)
    {
        if (string.IsNullOrEmpty(characterName) || !(cdSeconds > 0) || !double.IsFinite(cdSeconds)) return 0;
        return ObserveSeconds(Current(characterName), DateTime.UtcNow, () => cdSeconds, reuse: false) != null ? cdSeconds : 0;
    }

    internal static double RecordEstimate(Attempt attempt, double seconds)
    {
        lock (Sync)
        {
            if (!IsCurrent(attempt) || !(seconds > 0) || !double.IsFinite(seconds)) return 0;
            if (Remaining(attempt.MeasuredDeadline) > 0) return Remaining(attempt.MeasuredDeadline);
            attempt.ScriptDeadline = DateTime.UtcNow.AddSeconds(seconds);
            return seconds;
        }
    }

    internal static void RecordHudEstimate(Attempt attempt, double seconds)
    {
        lock (Sync)
        {
            if (IsCurrent(attempt) && Remaining(attempt.MeasuredDeadline) == 0)
                attempt.HudDeadline = seconds > 0 && double.IsFinite(seconds) ? DateTime.UtcNow.AddSeconds(seconds) : default;
        }
    }

    internal static double ApplyFallback(Attempt attempt, bool log = true)
    {
        if (!CdFallbackMap.TryGetValue(attempt.Name, out var type) || type == FallbackType.None ||
            !DefaultAutoFightConfig.CombatAvatarMap.TryGetValue(attempt.Name, out var cfg)) return 0;
        double full = cfg.SkillCd > 0 ? cfg.SkillCd : cfg.SkillHoldCd;
        if (full <= 0) return 0;
        double seconds;
        lock (Sync)
        {
            if (!IsCurrent(attempt)) return 0;
            if (attempt.MeasuredDeadline != default && Remaining(attempt.MeasuredDeadline) > 0)
                return Remaining(attempt.MeasuredDeadline);
            if (attempt.AppliedFallback) return Remaining(attempt.ScriptDeadline);
            var remaining = Remaining(attempt.ScriptDeadline);
            seconds = type == FallbackType.MinRemaining && remaining > 0 ? Math.Min(remaining, full) : full;
            attempt.AppliedFallback = true;
            attempt.ScriptDeadline = DateTime.UtcNow.AddSeconds(seconds);
        }
        if (log)
            App.GetLogger<ConditionEvaluator>().LogInformation("{Name} 点按元素战技，cd:{Cd}秒（兜底设置）", attempt.Name, Math.Round(seconds, 2));
        return seconds;
    }

    /// <summary>防抖 200ms 后执行既有识别。回调与写入始终绑定触发时的施放。</summary>
    public static void TriggerECheck(Func<double> ocrFunc, string characterName, CancellationToken ct)
    {
        var attempt = BeginAttempt(characterName);
        TriggerECheck(() => ObserveSeconds(attempt, DateTime.UtcNow, () => ocrFunc()) ?? 0, attempt, ct);
    }

    internal static void TriggerECheck(Func<double?> ocrFunc, Attempt attempt, CancellationToken ct)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (Sync)
        {
            _debounceCts?.Cancel();
            _debounceCts = source;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(200, source.Token);
                if (!IsCurrent(attempt)) return;
                var cd = ocrFunc();
                if (cd == null || source.IsCancellationRequested || !IsCurrent(attempt)) return;
                if (cd <= 0) cd = ApplyFallback(attempt);
                var logger = App.GetLogger<ConditionEvaluator>();
                if (cd > 0) logger.LogInformation("{Name} 元素战技，cd:{Cooldown} 秒", attempt.Name, Math.Round(cd.Value, 2));
                else logger.LogWarning("{Name} 战技cd未更新", attempt.Name);
            }
            catch (OperationCanceledException) when (source.IsCancellationRequested || ct.IsCancellationRequested) { }
            finally
            {
                lock (Sync)
                {
                    if (_debounceCts == source) _debounceCts = null;
                    source.Dispose();
                }
            }
        });
    }

    public static double GetRemainingCd(string characterName) => GetRemaining(characterName, false);
    internal static double GetHudRemainingCd(string name) => GetRemaining(name, true);
    private static double GetRemaining(string name, bool hud)
    {
        lock (Sync)
            return !string.IsNullOrEmpty(name) && Attempts.TryGetValue(name, out var attempt) ? Remaining(Deadline(attempt, hud)) : 0;
    }

    public static bool IsReady(string characterName) => GetRemainingCd(characterName) <= 0;

    internal static void ClearHudEstimates()
    {
        lock (Sync)
            foreach (var attempt in Attempts.Values) attempt.HudDeadline = attempt.MeasuredDeadline;
    }

    internal static void Reset(string name)
    {
        lock (Sync) Attempts.Remove(name);
    }

    public static void Clear()
    {
        lock (Sync) Attempts.Clear();
    }
}
