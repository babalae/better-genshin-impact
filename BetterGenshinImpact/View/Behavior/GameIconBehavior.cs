using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BetterGenshinImpact.Infrastructure.Cache;
using BetterGenshinImpact.Service.Interface;
using Microsoft.Xaml.Behaviors;

namespace BetterGenshinImpact.View.Behavior;

/// <summary>
/// 在边框中完整显示角色头像或物品图标：等比缩放，不裁剪，比例不同时两侧露出下面的色块。图标下载后保存在本机，载入前和没有图标时边框没有背景，由下面的首字色块显示。
/// 只有真正显示出来的行才会建立边框，因此滚动到哪里就载入到哪里。
/// </summary>
public sealed class GameIconBehavior : Behavior<Border>
{
    /// <summary><see cref="Url"/> 的依赖属性。</summary>
    public static readonly DependencyProperty UrlProperty = DependencyProperty.Register(nameof(Url), typeof(string),
        typeof(GameIconBehavior), new PropertyMetadata(null, (target, _) => ((GameIconBehavior)target).Load()));

    /// <summary>图标地址；没有图标时为 null。</summary>
    public string? Url
    {
        get => (string?)GetValue(UrlProperty);
        set => SetValue(UrlProperty, value);
    }

    /// <summary>附加后载入，绑定可能早于附加完成。</summary>
    protected override void OnAttached()
    {
        base.OnAttached();
        Load();
    }

    /// <summary>载入当前地址的图标；失败时保持没有背景，下次显示时再试。</summary>
    private async void Load()
    {
        if (AssociatedObject is null) return;
        var url = Url;
        AssociatedObject.Background = null;
        if (string.IsNullOrEmpty(url) || App.GetService<IRemoteImageService>() is not { } images) return;
        // 1. 已经载入过的直接显示，滚动时不会闪烁；否则读取本机文件或下载，失败返回 null，不抛出异常
        if (!images.TryGetCached(CachePartitions.GameIcons, url, out var image))
            image = await images.GetAsync(CachePartitions.GameIcons, url);
        // 2. 等待期间列表可能已经把这一行换成别的内容
        if (image is null || url != Url || AssociatedObject is null) return;
        AssociatedObject.Background = new ImageBrush(image) { Stretch = Stretch.Uniform };
    }
}
