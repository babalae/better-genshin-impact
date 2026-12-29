namespace BetterGenshinImpact.GameTask.AutoPathing.Unstuck;

/// <summary>
/// 卡死监测与脱困使用的全部时间和距离，集中存放便于按实际路线调整。
/// 距离单位统一为游戏坐标，说明见 Docs/design/pathing-unstuck.md
/// </summary>
public static class UnstuckOptions
{
    #region 监测

    /// <summary>几乎没动持续多少秒算被挡住</summary>
    public const double BlockedSeconds = 5;

    /// <summary>活动范围小于该值算几乎没动</summary>
    public const double BlockedRange = 1.5;

    /// <summary>没有靠近目标持续多少秒算无进展</summary>
    public const double NoProgressSeconds = 10;

    /// <summary>离目标的最近距离至少缩短该值才算有进展，绕行成功也使用该值</summary>
    public const double ProgressDistance = 3;

    /// <summary>非攀爬路径点连续攀爬多少秒算意外攀爬</summary>
    public const double UnexpectedClimbSeconds = 5;

    /// <summary>连续多少秒没有识别到新坐标算定位丢失</summary>
    public const double PositionLostSeconds = 5;

    /// <summary>判定定位丢失后，最多再用多少秒恢复定位</summary>
    public const double PositionRecoverSeconds = 25;

    /// <summary>两次采样间隔超过该秒数时，这段时间不计入等待（切人、放技能、开地图等）</summary>
    public const double MaxSampleGapSeconds = 1.5;

    /// <summary>视角偏差超过该角度算正在转向，不计入“被挡住”的等待</summary>
    public const double TurningAngle = 30;

    /// <summary>小地图持续识别失败时，最多连续打开几次大地图</summary>
    public const int MaxBigMapRecognitions = 3;

    #endregion

    #region 脱困流程

    /// <summary>一次脱困的最长秒数</summary>
    public const double TotalSeconds = 45;

    /// <summary>同一路径点最多脱困几次</summary>
    public const int MaxTimesPerWaypoint = 3;

    /// <summary>同一路径点最多处理几次异常界面，超过后重试路线</summary>
    public const int MaxAbnormalUiTimes = 3;

    /// <summary>开始脱困前松开按键后的等待毫秒数</summary>
    public const int SettleMs = 500;

    /// <summary>攀爬中按下落键后的等待毫秒数</summary>
    public const int DropMs = 1000;

    /// <summary>脱困时每次采样之间的等待毫秒数</summary>
    public const int TickMs = 100;

    /// <summary>离目标不超过该距离的途经点，脱困失败时视为已到达</summary>
    public const double NearPassDistance = 5;

    /// <summary>两次卡住的位置相距不超过该值，视为同一个卡点</summary>
    public const double SameStuckRange = 5;

    /// <summary>离已有有效绕行方式的卡点不超过该值时，直接绕行</summary>
    public const double ProactiveRange = 3;

    /// <summary>全部失败后重试时，绕行距离的倍数</summary>
    public const double RetryScale = 1.5;

    #endregion

    #region 脱困动作

    /// <summary>跳跃直行的秒数</summary>
    public const double JumpForwardSeconds = 2;

    /// <summary>跳跃直行时两次起跳的间隔秒数</summary>
    public const double JumpIntervalSeconds = 1;

    /// <summary>近绕：后退秒数</summary>
    public const double NearBackSeconds = 0.8;

    /// <summary>近绕：偏转角度</summary>
    public const float NearAngle = 60;

    /// <summary>近绕：离开卡点与目标连线的横向距离</summary>
    public const double NearOffset = 10;

    /// <summary>远绕：后退秒数</summary>
    public const double FarBackSeconds = 1;

    /// <summary>远绕：偏转角度</summary>
    public const float FarAngle = 90;

    /// <summary>远绕：离开卡点与目标连线的横向距离</summary>
    public const double FarOffset = 20;

    /// <summary>侧向行走的最长秒数，正常情况下先达到横向距离</summary>
    public const double SideWalkSeconds = 12;

    /// <summary>沿轨迹回退的距离</summary>
    public const double RetreatDistance = 15;

    /// <summary>沿轨迹回退时，相邻两个回退点的间距</summary>
    public const double RetreatStep = 5;

    /// <summary>沿轨迹回退的最长秒数</summary>
    public const double RetreatSeconds = 4;

    /// <summary>离回退点不超过该距离算到达</summary>
    public const double RetreatArriveDistance = 2;

    /// <summary>回退后重新接近的偏转角度</summary>
    public const float RetreatAngle = 45;

    /// <summary>回退后离开回退点与目标连线的横向距离</summary>
    public const double RetreatOffset = 6;

    /// <summary>侧向行走时，几乎没动持续多少秒提前结束</summary>
    public const double SideBlockedSeconds = 1.5;

    /// <summary>侧向行走时，活动范围小于该值算几乎没动</summary>
    public const double SideBlockedRange = 0.8;

    /// <summary>试走的最长秒数</summary>
    public const double ProbeSeconds = 8;

    /// <summary>试走时，几乎没动持续多少秒算失败</summary>
    public const double ProbeBlockedSeconds = 2.5;

    /// <summary>试走时，活动范围小于该值算几乎没动</summary>
    public const double ProbeBlockedRange = 1;

    /// <summary>脱困时允许连续攀爬的秒数，角色会自动翻过矮台阶</summary>
    public const double ClimbToleranceSeconds = 1.5;

    #endregion
}
