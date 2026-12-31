using System;
using BetterGenshinImpact.Service;
using CommunityToolkit.Mvvm.ComponentModel;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.GameTask.MapMask;

/// <summary>
/// 地图遮罩配置
/// </summary>
[Serializable]
public partial class MapMaskConfig : ObservableObject
{
    public const string HoYoLabLanguageEnUs = "en-us";
    public const string HoYoLabLanguagePtPt = "pt-pt";
    public const string HoYoLabLanguageEsEs = "es-es";

    /// <summary>
    /// 是否启用
    /// </summary>
    [ObservableProperty]
    private bool _enabled = false;
    
    /// <summary>
    /// 大地图遮罩（点位和点位选择按钮）是否启用。关闭后小地图仍使用已勾选的点位
    /// </summary>
    [ObservableProperty]
    private bool _bigMapMaskEnabled = true;

    /// <summary>
    /// 小地图遮罩是否启用
    /// </summary>
    [ObservableProperty]
    private bool _miniMapMaskEnabled = false;
    
    /// <summary>
    /// 自动记录路径（移动轨迹）功能是否启用，地图遮罩开启时才生效，不要求开启小地图遮罩
    /// </summary>
    [ObservableProperty]
    private bool _pathAutoRecordEnabled = false;

    /// <summary>自动识别神瞳拾取与宝箱交互，默认关闭。</summary>
    [ObservableProperty]
    private bool _autoRecordPickupsEnabled;

    /// <summary>点位数据源的存储键，HoYoLAB 各语言沿用遮罩原有的独立状态。</summary>
    internal string GetDataSourceKey() => MapPointApiProvider == MapPointApiProvider.HoYoLab
        ? $"{MapPointApiProvider}_{HoYoLabMapApiService.NormalizeLanguage(HoYoLabLanguage)}"
        : MapPointApiProvider.ToString();

    private MapPointApiProvider _mapPointApiProvider = MapPointApiProvider.MihoyoMap;

    private string _hoYoLabLanguage = HoYoLabLanguageEnUs;

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public MapPointApiProvider MapPointApiProvider
    {
        get => _mapPointApiProvider;
        set => SetProperty(ref _mapPointApiProvider, value);
    }

    public string HoYoLabLanguage
    {
        get => _hoYoLabLanguage;
        set => SetProperty(ref _hoYoLabLanguage, value);
    }
}
