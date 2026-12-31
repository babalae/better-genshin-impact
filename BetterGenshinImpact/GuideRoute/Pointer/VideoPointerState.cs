using System;
using System.Threading;
using System.Windows.Media;
using BetterGenshinImpact.Core.Mask;

namespace BetterGenshinImpact.GuideRoute.Pointer;

/// <summary>
/// 屏幕指引的遮罩状态。目标与镜头朝向由不同线程、以不同频率写入，在这里合并，遮罩窗口读取后重绘
/// </summary>
public sealed class VideoPointerState : IMaskWindowSnapshotSource<VideoPointerScene>
{
    /// <summary>转角的最小变化（度）。识别结果有小幅抖动，站着不动时不重绘</summary>
    private const double TurnStep = 0.5;

    /// <summary>保护目标和镜头朝向</summary>
    private readonly object _lock = new();

    /// <summary>目标，没有时为 null</summary>
    private PointerTarget? _target;

    /// <summary>UP 主头像</summary>
    private ImageSource? _avatar;

    /// <summary>镜头朝向，识别不出时为 null</summary>
    private float? _camera;

    /// <summary>当前快照</summary>
    private VideoPointerScene _current = VideoPointerScene.Hidden;

    /// <inheritdoc />
    public VideoPointerScene Current => Volatile.Read(ref _current);

    /// <inheritdoc />
    public event Action? Changed;

    /// <summary>
    /// 写入目标，在界面线程调用
    /// </summary>
    /// <param name="target">目标，不应显示时为 null</param>
    /// <param name="avatar">UP 主头像，已冻结</param>
    public void SetTarget(PointerTarget? target, ImageSource? avatar) => Update(() =>
    {
        _target = target;
        _avatar = avatar;
    });

    /// <summary>
    /// 写入镜头朝向，在调度器线程调用
    /// </summary>
    /// <param name="camera">镜头朝向（度），识别不出或不在主界面时为 null</param>
    public void SetCamera(float? camera) => Update(() => _camera = camera);

    /// <summary>
    /// 修改后重新合并，内容不变时不通知
    /// </summary>
    private void Update(Action change)
    {
        lock (_lock)
        {
            change();
            var next = CreateScene();
            if (next == _current)
            {
                return;
            }

            Volatile.Write(ref _current, next);
        }

        Changed?.Invoke();
    }

    /// <summary>
    /// 目标和镜头朝向都有时才显示
    /// </summary>
    private VideoPointerScene CreateScene()
    {
        if (_target is not { } target || _camera is not { } camera)
        {
            return VideoPointerScene.Hidden;
        }

        var turn = Math.Round(PointerMath.GetTurn(target.Bearing, camera) / TurnStep) * TurnStep;
        return new VideoPointerScene(turn, target.IsDistanceKnown ? (int)Math.Round(target.Distance) : null, _avatar);
    }
}
