using System;
using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoPathing;

/// <summary>每次站定转向独占一个实例，第一轮只观察，第二轮复核，不跨点沿用朝向。</summary>
internal sealed class TurnRecovery
{
    // 最近一次静态边缘与复核采样计数，仅在本次转向有效。
    private float _previousEdge = float.NaN;
    private int _observations;
    private int _usedEdge;
    private float _lastAngle = float.NaN;
    // 当前参照和上一次可信参照，均只保留亮度数组，不借用屏幕图像。
    private int[]? _reference, _other;
    // 指令计数、累计位移、最后一次发出指令的采样序号及位移。
    private int _commands, _totalDx, _lastSend, _lastDx;
    // 记录帧差可用性与本次测出的角度/像素，供限幅使用。
    private int _motionFrames, _lastMotion;
    private double _gain;
    // 低分时原版返回 GIA 角度。限制它只提供一次试转方向，不作为到位证据。
    private float _previousWeak = float.NaN;
    private bool _weakProbe;
    // 只把静态边界或帧差提供的确认带入随后一小段行进，单位为毫秒。
    private long _lastConfirmed;
    private int _tolerance;
    private float _target;
    private int _aligned;
    private int _confirmedAt;

    // 首轮偏差监测，以及交接和收尾等待的采样预算。
    private int _primaryDx, _samples, _inputs, _extraFrames, _skipped;
    private long _lastInputMs;
    private float _lastError;
    private bool _early, _reanchored;
    // 原版的首轮至多 52 次采样。保留近期读数，单个离群点不再影响整轮。
    private readonly float[] _errors = new float[52];
    private readonly long[] _times = new long[52];
    private readonly int[] _moves = new int[52];

    // 截图前的暂停版本、时间和计数。失焦或过期时，本帧不能参与到位确认和输入等待。
    private int _frameVersion;
    private long _captureMs;
    private int _beforeFrame;
    private bool _captureAllowed;

    /// <summary>暂停可能在两帧之间结束。延时内部也可能已等过一次窗口恢复。</summary>
    internal void BeginFrame(bool available, int version, long nowMs)
    {
        if (!available || version != _frameVersion || nowMs - _captureMs > 450)
            ResetTracking();
        _captureAllowed = available;
        _frameVersion = version;
        _captureMs = nowMs;
        _beforeFrame = _observations;
    }

    /// <summary>从截图到使用读数最多 100 毫秒。失效时撤销本次采样，保留已发指令与全轮预算。</summary>
    internal bool CheckFrame(bool available, int version, long nowMs)
    {
        if (_captureAllowed && available && version == _frameVersion && nowMs - _captureMs is >= 0 and <= 100)
            return true;

        _captureAllowed = false;
        _observations = Math.Max(_beforeFrame, _lastSend);
        ResetTracking();
        return false;
    }

    /// <summary>丢弃旧画面的参照、转角估计和连续确认，不补发已经用掉的试转。</summary>
    internal void ResetTracking()
    {
        _reference = _other = null;
        _motionFrames = _lastMotion = _totalDx = _lastDx = 0;
        _gain = 0;
        _reanchored = false;
        _previousEdge = _lastAngle = float.NaN;
        _lastConfirmed = 0;
        _aligned = _confirmedAt = _usedEdge = 0;
        _previousWeak = float.NaN;
        _weakProbe = false;
    }

    // 常规超时也可能有尚未显示的输入，不能让迟到的转角混进首张复核参照。
    internal bool Ready(long frameMs)
    {
        if (_inputs == 0 || frameMs - _lastInputMs >= 260) return true;
        _skipped = Math.Min(4, _skipped + 1);
        return false;
    }

    /// <summary>只在本轮真实走到输入调用后记录指令。</summary>
    internal void RecordPrimaryDx(int dx) => _primaryDx = dx;

    /// <summary>把一次观测与本帧对应的鼠标输入配对。</summary>
    internal bool ShouldRecover(float error, int tolerance, long nowMs)
    {
        int dx = _primaryDx;
        _primaryDx = 0;
        return ObservePrimary(error, tolerance, dx, nowMs);
    }

    /// <summary>记下连续的大偏差。无效读数和长时间暂停会断开观测窗口。</summary>
    internal bool ObservePrimary(float signedError, int tolerance, int sentDx, long nowMs)
    {
        _lastError = signedError;
        if (sentDx != 0)
        {
            _inputs++;
            _lastInputMs = nowMs;
        }
        float error = Math.Abs(signedError);
        if (!float.IsFinite(error) || error > 180 || error < Math.Max(15, tolerance * 3))
        {
            _samples = 0;
            return false;
        }
        if (_samples == _errors.Length || (_samples > 0 &&
            (nowMs <= _times[_samples-1] || nowMs - _times[_samples-1] > 450))) _samples = 0;

        _errors[_samples] = signedError;
        _times[_samples] = nowMs;
        _moves[_samples] = sentDx;
        _samples++;
        _early = Stalled(320, 5, true) || Stalled(800, 10, false);
        return _early;
    }

    /// <summary>短窗口检查稳定停滞，长窗口检查左右跳变。</summary>
    private bool Stalled(int duration, int minSamples, bool stable)
    {
        int end = _samples - 1;
        if (_samples < minSamples || _times[end] - _times[0] < duration) return false;
        int start = end - minSamples + 1;
        while (start > 0 && _times[end] - _times[start] < duration) start--;

        float low = 180, high = 0, first = Math.Abs(_errors[start]);
        float bestBefore = 180, bestAfter = 180;
        int inputs = 0;
        long movement = 0;
        for (int i = start; i <= end; i++)
        {
            float error = Math.Abs(_errors[i]);
            low = Math.Min(low, error);
            high = Math.Max(high, error);
            if (stable && (_errors[start] * _errors[i] < 0 || high - low > 6)) return false;
            if (!stable && error < 25) return false;
            if (i < (start + end + 1) / 2) bestBefore = Math.Min(bestBefore, error);
            else bestAfter = Math.Min(bestAfter, error);
            // 当前帧的指令还未反映到画面上，不能用来判定之前的输入无效。
            if (i < end && Math.Sign(_moves[i]) == -Math.Sign(_errors[i]))
            {
                inputs++;
                movement += Math.Abs((long)_moves[i]);
            }
        }
        if (inputs < 2 || movement < 80) return false;
        float last = Math.Abs(_errors[end]);
        // 即使数帧才动一次，近期仍在刷新最小偏差时也留给首轮继续转。
        if (bestBefore - bestAfter >= 0.25f) return false;
        return !stable || first - last < 0.5f;
    }

    /// <summary>保持原有初转和行进纠偏各自的到达阈值。</summary>
    internal void SetGoal(int degrees, float target)
    {
        _tolerance = degrees;
        _target = target;
    }

    /// <summary>仅在第一次转向失败后启用。用两帧独立的扇形边缘结果确认备用角。</summary>
    internal float Select(Mat frame, Rect area, float primary, ref float confidence)
    {
        ++_observations;
        float edge = Measure(frame, area, out bool textured, out int[]? sample);
        if (!textured || sample == null)
        {
            ResetTracking();
            return float.NaN;
        }
        float delta = Math.Abs(edge - _previousEdge);
        _previousEdge = edge;
        bool confirmed = float.IsFinite(delta) && Math.Min(delta, 360f - delta) <= 7f;
        bool reliable = float.IsFinite(primary) && float.IsFinite(confidence) && confidence >= 0.2f;
        float weakDiff = (float)Math.IEEERemainder(primary - _target, 360);
        bool weak = !float.IsFinite(edge) && confidence is >= 0 and < 0.2f &&
                    float.IsFinite(primary) && _inputs >= 2 && _commands == 0 &&
                    Math.Abs(weakDiff) >= 15 && weakDiff * _lastError > 0;
        _weakProbe = weak && Math.Abs(Math.IEEERemainder(primary - _previousWeak, 360)) <= 3;
        _previousWeak = weak ? primary : float.NaN;
        _lastConfirmed = 0;
        float change = ObserveChange(sample);
        if (float.IsFinite(change))
        {
            _motionFrames++;
            _lastMotion = _observations;
            _lastAngle = change;
            _lastConfirmed = Environment.TickCount64;
            confidence = 0.25f;
        }
        else if (confirmed)
        {
            ++_usedEdge;
            confidence = 0.25f;
            _lastAngle = edge;
            _lastConfirmed = Environment.TickCount64;
        }
        else if (_motionFrames != 0 && _observations - _lastMotion <= 3 &&
                 (!reliable || Math.Abs(Math.IEEERemainder(primary - _lastAngle, 360)) > 18))
            return float.NaN;
        else if (_weakProbe || (reliable && !float.IsFinite(edge)))
        {
            _lastAngle = primary;
        }
        else if (reliable && Math.Abs(Math.IEEERemainder(primary - edge, 360)) <= 7)
        {
            _lastAngle = primary;
        }
        else
        {
            // 不能把空白图上返回的默认角度当成成功，也不据此发送鼠标输入。
            return float.NaN;
        }
        if (_lastConfirmed != 0 && Math.Abs(Math.IEEERemainder(_target - _lastAngle,360)) < AimLimit())
        {
            _aligned = _confirmedAt == _observations-1 ? _aligned+1 : 1;
            _confirmedAt = _observations;
        }
        else _aligned=0;
        return _lastAngle;
    }

    // 固定北向小地图原地转动时，地形基本不变。视野一侧变暗，另一侧相隔 90° 的等宽区域变亮。
    // 距初始角过远就换参照，另留一张参照用于刚换帧或回转到原朝向的情况。
    private float ObserveChange(int[] sample)
    {
        if (_reference == null || _lastDx == 0)
        {
            // 丢失参照后，等之前的输入稳定，再以新试转前的画面为起点。
            if (_lastSend == 0 || _observations - _lastSend >= 4)
            {
                _reference = sample;
                _reanchored = _commands == 1;
            }
            return float.NaN;
        }
        int width;
        float angle = Difference(_reference, sample, out width);
        int expectedDx = _reanchored && _motionFrames == 0 ? _lastDx : _totalDx;
        if (float.IsFinite(angle) && (_motionFrames > 0 || Math.Sign(width) == Math.Sign(expectedDx)))
        {
            // 首次转动可能分多帧显示。留住起始画面，用等待后的完整转角估计本轮灵敏度。
            bool settled = _observations-_lastSend >= 4;
            if (settled && _commands == (_reanchored ? 2 : 1) && Math.Abs(_lastDx)>=24)
            {
                double estimate=(double)width/_lastDx;
                if (estimate is >=0.035 and <=0.55) _gain=estimate;
            }
            if (settled && (Math.Abs(width) >= 32 || (_other == null && Math.Abs(width)>=9)))
            {
                _other = _reference;
                _reference = sample;
            }
            return angle;
        }
        if (_other != null)
        {
            angle = Difference(_other, sample, out width);
            if (float.IsFinite(angle) && (_motionFrames > 0 || Math.Sign(width) == Math.Sign(_totalDx)))
                return angle;
        }
        // 首张图一直无法匹配时弃用它，只比较第二次试转前后。
        // 若跨越两次转动，超过 90° 的变化也可能配成一对较窄的亮暗带。
        if (_commands == 1 && _motionFrames == 0 && _observations - _lastSend >= 4)
        {
            _other = null;
            _reference = sample;
            _reanchored = true;
        }
        return float.NaN;
    }

    /// <summary>在圆周上寻找单个、方向一致的亮暗变化带。排除全屏变化、平移和孤立图标。</summary>
    private static float Difference(int[] before, int[] now, out int width)
    {
        width = 0;
        var signed = new int[360];
        int energy = 0;
        var strengthByRay = new int[360];
        for (int a = 0; a < 360; a++)
        {
            int votes = 0, power = 0;
            for (int p = a * 26; p < (a + 1) * 26; p++)
            {
                int diff = now[p] - before[p];
                if (Math.Abs(diff)<=108) power+=diff;
                if (Math.Abs(diff) is >= 4 and <= 108) votes += Math.Sign(diff);
            }
            strengthByRay[a] = power;
            signed[a] = votes;
            energy += Math.Max(0, Math.Abs(votes) - 3);
        }
        if (energy < 36) return float.NaN;
        var pair = new int[360];
        int first = -1, peak = 0;
        for (int a = 0; a < 360; a++)
        {
            int left = signed[a], right = signed[(a+90)%360];
            if (left * right >= 0) continue;
            int strength = Math.Min(Math.Abs(left), Math.Abs(right));
            pair[a] = strength * Math.Sign(right);
            if (strength > peak) { first = a; peak = strength; }
        }
        if (peak < 10) return float.NaN;
        int sign = Math.Sign(pair[first]), cutoff = Math.Max(6,peak/3);
        int start = first, end = first;
        while (first-start < 85 && sign * pair[(start+359)%360] >= cutoff) --start;
        while (end-first < 85 && sign * pair[(end+1)%360] >= cutoff) ++end;
        int count = end-start+1;
        if (count < 3 || count > 84) return float.NaN;
        int supported = 0;
        for (int a=start; a<=end; a++) supported += Math.Abs(pair[(a+360)%360]) - 3;
        if (supported * 4 < energy || supported < count * 6) return float.NaN;
        float low = Boundary(strengthByRay, start, sign, 1, count);
        float high = Boundary(strengthByRay, end, sign, -1, count);
        width = sign * Math.Max(1,(int)Math.Round(high-low));
        return (360f + 45f + (sign > 0 ? high : low)) % 360f;
    }

    // 用亮暗带的实际强度梯度确定亚像素边缘，避免模糊的外缘让闭环提前停转。
    private static float Boundary(int[] power,int edge,int side,int direction,int count)
    {
        double weight=0, moment=0;
        int previous=0;
        for(int j=-3;j<=Math.Min(4,(count-1)/2);j++)
        {
            int a=(edge+j*direction+360)%360;
            int level=Math.Max(0,Math.Min(-power[a]*side,power[(a+90)%360]*side));
            int step=Math.Max(0,level-previous);
            weight+=step;
            moment+=step*(j-0.5);
            previous=level;
        }
        return edge+direction*(weight>0?(float)(moment/weight):-0.5f);
    }

    // 提前切换时给角度估算的取整与边缘误差留出余量。
    private double AimLimit() => _early ? _tolerance-0.5 : _tolerance;

    // 上一轮已经失败，不能仅凭可能卡住的主识别值宣布对准。
    internal bool CanFinish() => _lastConfirmed != 0 && _aligned >= 2 &&
        _confirmedAt == _observations && (_lastSend == 0 || _observations - _lastSend >= 4);

    /// <summary>补回交接时让出的采样，并限制最后一次输入的只读确认次数。</summary>
    internal bool ContinueRecovery()
    {
        // 有画面反馈时，交接空等的几次不挤占原有的 52 次观测。
        if (_extraFrames == 0 && _skipped > 0 && (_motionFrames > 0 || _usedEdge > 0))
        {
            _skipped--;
            return true;
        }
        // 末次输入还未稳定或只差一次确认时，允许多读画面，但禁止续发指令。
        if (_extraFrames >= 5 || _lastSend == 0 ||
            (_observations - _lastSend >= 4 && (_confirmedAt != _observations || _aligned != 1))) return false;
        _extraFrames++;
        return true;
    }

    // 在有主角度、没有独立佐证时，至多两次小幅试转，等候画面反馈。
    internal bool NeedProbe() => _lastConfirmed != 0
        ? _early && Math.Abs(Math.IEEERemainder(_target-_lastAngle,360)) >= AimLimit()
        : _reference != null && _commands < 2 && _motionFrames == 0;

    /// <summary>第二次转向才限幅，等待输入生效，不让迟到的命令在转完后继续改变视角。</summary>
    internal int PickDx(int requested, float diff, double dpi)
    {
        if (_extraFrames > 0 || !float.IsFinite(diff) || (_lastSend != 0 && _observations - _lastSend < 4))
            return 0;
        if (!double.IsFinite(dpi) || dpi <= 0) return 0;
        if (_lastConfirmed != 0 && Math.Abs(diff)<AimLimit()) return 0;
        int cap = (int)Math.Clamp(150 * dpi, 90, 200);
        if (_lastConfirmed == 0)
        {
            if (!NeedProbe()) return 0;
            if (_weakProbe) cap = Math.Min(cap, 80);
            if (Math.Abs(requested)<80) requested=diff>0 ? -80 : 80;
        }
        if (_motionFrames > 0 && _lastMotion == _observations)
        {
            double gain = _gain>0 ? _gain : 0.16/dpi;
            // 有完整帧差估计后，低灵敏度允许用足原有 200 像素上限，仍以每步 22° 为限。
            cap = Math.Min(_gain > 0 ? 200 : cap, (int)Math.Round(22/gain));
            requested=(int)Math.Round(-diff*0.80/gain);
        }
        int amount = Math.Clamp(requested, -cap, cap);
        if (amount != 0)
        {
            _commands++;
            _lastSend = _observations;
            _totalDx += amount;
            _lastDx = amount;
        }
        return amount;
    }

    /// <summary>刚恢复移动时，短暂屏蔽与原地复核结果相矛盾的大幅转向。不在移动画面上做帧差。</summary>
    internal float WalkReference(float camera, float target)
    {
        if (_lastConfirmed == 0 || Environment.TickCount64 - _lastConfirmed > 1250 ||
            Math.Abs(Math.IEEERemainder(target - _lastAngle, 360)) > 15)
        {
            _lastConfirmed = 0;
            return float.NaN;
        }
        if (Math.Abs(Math.IEEERemainder(camera - _lastAngle,360)) > 25)
            return _lastAngle;
        return float.NaN;
    }

    /// <summary>只读采样小地图的两条扇形边界。排除中心图标、外圈遮罩、单侧边缘和并列峰。</summary>
    internal static float Sector(Mat image, Rect box)
        => Measure(image, box, out _, out _);

    /// <summary>空白画面即便主算法给出高置信度也不接受。</summary>
    private static float Measure(Mat image, Rect box, out bool textured, out int[]? sample)
    {
        textured=false;
        sample=null;
        if (box.Width < 72 || box.Height < 72 || box.X < 0 || box.Y < 0 ||
            box.Width > image.Cols - box.X || box.Height > image.Rows - box.Y ||
            image.Depth() != MatType.CV_8U) return float.NaN;
        int channels = image.Channels();
        if (channels != 3 && channels != 4) return float.NaN;

        const int rays = 360, samples = 26;
        var luminance = new int[rays * samples];
        sample=luminance;
        int cx = box.X + box.Width / 2, cy = box.Y + box.Height / 2;
        double scale = Math.Min(box.Width, box.Height) / 212.0;
        // 用 Mat 的行步长，兼容截取自大图的非连续区域。
        long step = image.Step();
        IntPtr data = image.Data;
        int min=255,max=0;
        for (int a = 0; a < rays; a++)
        {
            double cos = scale * Math.Cos(a * Math.PI / 180);
            double sin = scale * Math.Sin(a * Math.PI / 180);
            for (int j = 0; j < samples; j++)
            {
                int r = 26 + 2 * j;
                int x = cx + (int)Math.Round(r * cos);
                int y = cy + (int)Math.Round(r * sin);
                int offset = checked((int)(y * step + x * channels));
                int level=Brightness(data, offset);
                min=Math.Min(min,level);
                max=Math.Max(max,level);
                luminance[a * samples + j] = level;
            }
        }
        GC.KeepAlive(image);
        textured = max-min>=8;
        if (!textured) return float.NaN;

        var edge = new int[rays];
        for (int a = 0; a < rays; a++)
        {
            int score = 0;
            for (int j = 0; j < samples; j++)
            {
                // 比较边界两侧的亮度。对极亮图标和强地形边缘限幅。
                int before = luminance[((a + 359) % 360) * samples + j];
                int after = luminance[((a + 1) % 360) * samples + j];
                int broad = luminance[((a + 3) % 360) * samples + j] - luminance[((a + 357) % 360) * samples + j];
                int amplitude=Math.Abs(after-before);
                int residual=255-Math.Min(before,after);
                if (amplitude >= 6 && amplitude*100 >= residual*10 && amplitude*100 <= residual*52 &&
                    amplitude*3 >= Math.Abs(broad)*2 && broad*(after-before) > 0)
                    score += Math.Sign(after-before);
            }
            edge[a] = score;
        }

        int best = 0, index = -1;
        for (int a = 0; a < rays; a++)
        {
            int score = Score(edge, a);
            if (score > best) { best = score; index = a; }
        }
        if (best < 24) return float.NaN;
        for (int a = 0; a < rays; a++)
        {
            int d = Math.Abs(a - index);
            if (Math.Min(d, rays - d) > 10 && Score(edge, a) >= best - 5) return float.NaN;
        }
        // 波峰常横跨数度，取加权中心减少固定方向的取整误差。
        double weighted = 0, sum = 0;
        for (int i = -4; i <= 4; i++)
        {
            int w = Math.Max(0, Score(edge, (index + 360 + i) % 360) - best + 10);
            weighted += w * i;
            sum += w;
        }
        return (float)((index + weighted / sum + 45) % 360);
    }

    /// <summary>两条边必须同时得到多数半径上的支持。</summary>
    private static int Score(int[] edge, int start)
    {
        int left = edge[start], right = -edge[(start + 90) % 360];
        return left < 10 || right < 10 ? 0 : left + right;
    }

    /// <summary>读取已检查尺寸的 8 位 BGR/BGRA 图像。</summary>
    private static int Brightness(IntPtr data, int offset)
    {
        int blue = System.Runtime.InteropServices.Marshal.ReadByte(data, offset);
        int green = System.Runtime.InteropServices.Marshal.ReadByte(data, offset + 1);
        int red = System.Runtime.InteropServices.Marshal.ReadByte(data, offset + 2);
        return (red + 2 * green + blue) >> 2;
    }
}
