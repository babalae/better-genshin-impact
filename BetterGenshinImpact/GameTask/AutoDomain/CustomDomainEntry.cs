using System;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.GameTask.AutoDomain;

/// <summary>
/// 用户自定义的秘境：游戏已新增、但传送点数据（tp.json）尚未收录的秘境。
/// 没有地图坐标，只能通过冒险之证秘境页的定位按钮传送。
/// </summary>
[Serializable]
public partial class CustomDomainEntry : ObservableObject
{
    /// <summary>
    /// 秘境类型，取值与 tp.json 一致，见 <see cref="CustomDomainTypes"/>；决定在冒险之证中点击哪个秘境分类。
    /// </summary>
    [ObservableProperty]
    private string _type = CustomDomainTypes.Blessing;

    /// <summary>
    /// 秘境完整名称（与游戏内显示一致，已去除空白），用于在冒险之证秘境列表和秘境门口的交互项中精确匹配。
    /// </summary>
    [ObservableProperty]
    private string _name = string.Empty;
}
