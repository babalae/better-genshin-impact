using System;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using BetterGenshinImpact.Infrastructure.Cache;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.Service.Interface;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.Plugins;

/// <summary>
/// 插件卡片和详情页的图片：封面、图标，以及没有图片时的占位底色和首字。
/// 图片异步加载，来源顺序为插件目录内的文件、商店中的地址；都没有时界面显示占位封面。见 Docs/design/plugin-store.md 第 6 节。
/// </summary>
public sealed partial class PluginArtwork : ObservableObject
{
    /// <summary>
    /// 本地图片的大小上限。
    /// </summary>
    private const long MaxLocalImageBytes = 5 * 1024 * 1024;

    /// <summary>
    /// 占位底色。都是中等偏深的颜色，白色文字的对比度不低于 4.5:1。
    /// </summary>
    private static readonly Color[] Palette =
    [
        Color.FromRgb(0x2B, 0x5A, 0x8C),
        Color.FromRgb(0x6B, 0x4A, 0x8C),
        Color.FromRgb(0x2F, 0x6B, 0x4F),
        Color.FromRgb(0x7A, 0x3D, 0x4A),
        Color.FromRgb(0x33, 0x5F, 0x7A),
        Color.FromRgb(0x8A, 0x52, 0x2B),
        Color.FromRgb(0x4A, 0x55, 0x7A),
        Color.FromRgb(0x56, 0x66, 0x2B),
    ];

    /// <summary>
    /// 封面的来源（本地路径或地址），用于避免重复加载。
    /// </summary>
    private string? _coverKey;

    /// <summary>
    /// 图标的来源（本地路径或地址），用于避免重复加载。
    /// </summary>
    private string? _iconKey;

    /// <summary>
    /// 封面；没有或尚未加载时为 null。
    /// </summary>
    [ObservableProperty]
    private ImageSource? _cover;

    /// <summary>
    /// 图标；没有或尚未加载时为 null。
    /// </summary>
    [ObservableProperty]
    private ImageSource? _icon;

    /// <summary>
    /// 创建插件图片。
    /// </summary>
    /// <param name="pluginId">插件标识，决定占位底色，同一插件每次相同。</param>
    /// <param name="name">插件名称，显示在占位封面上。</param>
    public PluginArtwork(string pluginId, string name)
    {
        Title = name;
        Initial = GetInitial(name);
        var brush = new SolidColorBrush(Palette[StableHash(pluginId) % (uint)Palette.Length]);
        brush.Freeze();
        Background = brush;
    }

    /// <summary>
    /// 占位底色。
    /// </summary>
    public Brush Background { get; }

    /// <summary>
    /// 占位封面上的标题。
    /// </summary>
    public string Title { get; }

    /// <summary>
    /// 没有图标时显示的首字。
    /// </summary>
    public string Initial { get; }

    /// <summary>
    /// 是否有封面图片；没有时显示占位标题。
    /// </summary>
    public bool HasCover => Cover is not null;

    /// <summary>
    /// 是否有图标图片；没有时显示首字。
    /// </summary>
    public bool HasIcon => Icon is not null;

    /// <summary>
    /// 按来源顺序加载封面和图标：插件目录内的文件优先，其次是商店地址。来源没有变化时不重复加载。在界面线程调用。
    /// </summary>
    /// <param name="images">远程图片服务。</param>
    /// <param name="directory">插件目录，未安装时为 null。</param>
    /// <param name="localCover">清单中的封面相对路径。</param>
    /// <param name="localIcon">清单中的图标相对路径。</param>
    /// <param name="remoteCover">商店中的封面地址。</param>
    /// <param name="remoteIcon">商店中的图标地址。</param>
    public async Task LoadAsync(IRemoteImageService images, string? directory, string? localCover, string? localIcon,
        string? remoteCover, string? remoteIcon)
    {
        var coverPath = GetLocalPath(directory, localCover);
        var iconPath = GetLocalPath(directory, localIcon);
        var coverKey = coverPath ?? NullIfEmpty(remoteCover);
        var iconKey = iconPath ?? NullIfEmpty(remoteIcon);

        if (coverKey != _coverKey)
        {
            _coverKey = coverKey;
            var cover = await LoadAsync(images, coverPath, remoteCover);
            // 加载期间来源又变了，以后来的为准
            if (_coverKey == coverKey)
            {
                Cover = cover;
            }
        }

        if (iconKey != _iconKey)
        {
            _iconKey = iconKey;
            var icon = await LoadAsync(images, iconPath, remoteIcon);
            if (_iconKey == iconKey)
            {
                Icon = icon;
            }
        }
    }

    /// <summary>
    /// 加载一张图片：有本地文件时只用本地文件，否则用远程地址。失败返回 null。
    /// </summary>
    private static async Task<ImageSource?> LoadAsync(IRemoteImageService images, string? localPath, string? remoteUrl)
    {
        if (localPath is not null)
        {
            try
            {
                var info = new FileInfo(localPath);
                if (info.Length > MaxLocalImageBytes)
                {
                    return null;
                }

                // 一次读入内存后解码，不锁定文件，卸载插件时可以删除目录
                var bytes = await File.ReadAllBytesAsync(localPath);
                return await ImageSourceDecoder.DecodeAsync(bytes);
            }
            catch (Exception)
            {
                return null;
            }
        }

        return string.IsNullOrWhiteSpace(remoteUrl) ? null : await images.GetAsync(CachePartitions.PluginStore, remoteUrl);
    }

    /// <summary>
    /// 清单中的相对路径对应的本地文件；路径不安全或文件不存在时为 null。
    /// </summary>
    private static string? GetLocalPath(string? directory, string? relative)
    {
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(relative) || !SafePath.IsSafeRelativePath(relative))
        {
            return null;
        }

        var path = Path.GetFullPath(Path.Combine(directory, relative));
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// 空字符串视为 null。
    /// </summary>
    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>
    /// 名称中的第一个字母或数字，英文转大写。
    /// </summary>
    private static string GetInitial(string name)
    {
        foreach (var c in name)
        {
            if (char.IsLetterOrDigit(c))
            {
                return char.ToUpperInvariant(c).ToString();
            }
        }

        return "?";
    }

    /// <summary>
    /// 与进程无关的字符串哈希（FNV-1a），保证同一插件每次的底色相同。
    /// </summary>
    private static uint StableHash(string text)
    {
        var hash = 2166136261u;
        foreach (var c in text)
        {
            hash = (hash ^ c) * 16777619u;
        }

        return hash;
    }

    /// <summary>
    /// 封面变化时通知 <see cref="HasCover"/>。
    /// </summary>
    partial void OnCoverChanged(ImageSource? value) => OnPropertyChanged(nameof(HasCover));

    /// <summary>
    /// 图标变化时通知 <see cref="HasIcon"/>。
    /// </summary>
    partial void OnIconChanged(ImageSource? value) => OnPropertyChanged(nameof(HasIcon));
}
