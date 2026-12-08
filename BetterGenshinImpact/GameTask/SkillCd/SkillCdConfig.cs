using CommunityToolkit.Mvvm.ComponentModel;
using System;

namespace BetterGenshinImpact.GameTask.SkillCd;

/// <summary>
/// 技能 CD 提示配置
/// </summary>
[Serializable]
public partial class SkillCdConfig : ObservableObject
{
    /// <summary>
    /// 是否启用
    /// </summary>
    [ObservableProperty]
    private bool _enabled = false;

    /// <summary>
    /// 特定角色CD修正配置列表
    /// </summary>
    [ObservableProperty]
    private System.Collections.Generic.List<SkillCdRule> _customCdList = new();

    /// <summary>
    /// 使用战技时触发（E键）
    /// </summary>
    [ObservableProperty]
    private bool _triggerOnSkillUse = false;

    /// <summary>
    /// 冷却为0时隐藏
    /// </summary>
    [ObservableProperty]
    private bool _hideWhenZero = false;
    
    /// <summary>
    /// 计时器中心相对头像中心的横向偏移（1080P 像素），在遮罩编辑模式下拖拽调整，范围见 <see cref="SkillCdOverlayLayout"/>
    /// </summary>
    [ObservableProperty]
    private double _offsetX = SkillCdOverlayLayout.DefaultOffsetX;

    partial void OnOffsetXChanged(double value)
    {
        var clamped = SkillCdOverlayLayout.ClampOffsetX(value);
        if (!clamped.Equals(value))
        {
            OffsetX = clamped;
        }
    }

    /// <summary>
    /// 计时器中心相对头像中心的纵向偏移（1080P 像素），在遮罩编辑模式下拖拽调整
    /// </summary>
    [ObservableProperty]
    private double _offsetY = SkillCdOverlayLayout.DefaultOffsetY;

    partial void OnOffsetYChanged(double value)
    {
        var clamped = SkillCdOverlayLayout.ClampOffsetY(value);
        if (!clamped.Equals(value))
        {
            OffsetY = clamped;
        }
    }

    /// <summary>
    /// 计时器缩放
    /// </summary>
    [ObservableProperty]
    private double _scale = 1.0;

    partial void OnScaleChanged(double value)
    {
        var clamped = SkillCdOverlayLayout.ClampScale(value);
        if (!clamped.Equals(value))
        {
            Scale = clamped;
        }
    }

    /// <summary>
    /// 计时器位置恢复默认
    /// </summary>
    public void ResetLayout()
    {
        OffsetX = SkillCdOverlayLayout.DefaultOffsetX;
        OffsetY = SkillCdOverlayLayout.DefaultOffsetY;
    }
}

/// <summary>
/// 角色CD修正规则
/// </summary>
public partial class SkillCdRule : ObservableObject
{
    [ObservableProperty]
    private string _roleName;

    [ObservableProperty]
    private string _cdValueText;

    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public double? CdValue
    {
        get
        {
            if (string.IsNullOrWhiteSpace(CdValueText))
                return null;

            if (double.TryParse(
                    CdValueText,
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var v))
            {
                return v;
            }

            return null;
        }
    }
}

