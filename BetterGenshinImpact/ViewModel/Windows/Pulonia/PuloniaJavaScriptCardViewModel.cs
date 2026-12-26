using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Service.I18n;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 添加 JS 脚本窗口中的一个脚本，只使用仓库索引中的信息，不读取脚本文件；自定义封面由窗口读取后传入。
/// </summary>
public sealed partial class PuloniaJavaScriptCardViewModel : ObservableObject
{
    /// <summary>作者较多时最多显示的人数。</summary>
    private const int MaxVisibleAuthorCount = 3;

    /// <summary>封面图标。</summary>
    private readonly JsScriptIcon _icon;

    /// <summary>作者提供的封面；没有提供或尚未加载时为空。</summary>
    private Brush? _customCover;

    /// <summary>搜索使用的组合文本。</summary>
    private readonly string _searchText;

    /// <summary>
    /// 由资源索引建立脚本卡片。
    /// </summary>
    /// <param name="resource">JS 项目的资源描述。</param>
    public PuloniaJavaScriptCardViewModel(PuloniaTaskResourceDescriptor resource)
    {
        Resource = resource;
        // 仓库索引把脚本名称和说明写在一起，用“~|~”分隔；没有名称时使用目录名
        var parts = resource.Description.Split("~|~", 2);
        Name = parts.Length == 2 && parts[0].Trim() is { Length: > 0 } name ? name : resource.DisplayName;
        Description = parts[^1].Trim();
        // 标签中的 BetterGI 版本要求对选择脚本没有帮助，不显示
        Tags = resource.Tags.Where(tag => !string.IsNullOrWhiteSpace(tag) && !VersionTagRegex().IsMatch(tag)).ToArray();
        (Category, _icon) = JsScriptClassifier.Classify(Name, Tags);
        _searchText = string.Join('\n', [Name, resource.DisplayName, resource.RelativePath, Description, .. resource.Authors, .. Tags]);
    }

    /// <summary>对应的资源描述。</summary>
    public PuloniaTaskResourceDescriptor Resource { get; }

    /// <summary>脚本的显示名称。</summary>
    public string Name { get; }

    /// <summary>完整简介，可能有多行；作者没有填写时为空。</summary>
    public string Description { get; }

    /// <summary>卡片上的一行简介。</summary>
    public string Summary => Description.Length == 0
        ? I18nService.Instance.Translate("作者没有填写简介")
        : Description.Split('\n')[0].Trim();

    /// <summary>功能标签。</summary>
    public IReadOnlyList<string> Tags { get; }

    /// <summary>是否有功能标签。</summary>
    public bool HasTags => Tags.Count > 0;

    /// <summary>用途分类。</summary>
    public JsScriptCategory Category { get; }

    /// <summary>封面：优先使用作者提供的图片，否则自动生成；列表虚拟化，只为显示过的脚本生成。</summary>
    public Brush Cover => _customCover ?? JsScriptCover.Get(Category, _icon, Resource.DisplayName);

    /// <summary>作者，人数较多时只显示前几位。</summary>
    public string AuthorText => Resource.Authors.Count <= MaxVisibleAuthorCount
        ? AllAuthorText
        : string.Format(I18nService.Instance.Translate("{0} 等 {1} 人"),
            string.Join('、', Resource.Authors.Take(MaxVisibleAuthorCount)), Resource.Authors.Count);

    /// <summary>全部作者；没有作者信息时为空。</summary>
    public string AllAuthorText => string.Join('、', Resource.Authors);

    /// <summary>是否有作者信息。</summary>
    public bool HasAuthors => Resource.Authors.Count > 0;

    /// <summary>版本与更新日期。</summary>
    public string VersionText => Resource.Version.Length == 0
        ? string.Format(I18nService.Instance.Translate("{0:yyyy-MM-dd} 更新"), Resource.LastWriteTime)
        : string.Format(I18nService.Instance.Translate("版本 {0}，{1:yyyy-MM-dd} 更新"), Resource.Version, Resource.LastWriteTime);

    /// <summary>
    /// 换成作者提供的封面图片，按显示区域等比放大并居中裁切。
    /// </summary>
    /// <param name="image">已冻结的封面图片。</param>
    public void SetCustomCover(ImageSource image)
    {
        var brush = new ImageBrush(image) { Stretch = Stretch.UniformToFill };
        brush.Freeze();
        _customCover = brush;
        OnPropertyChanged(nameof(Cover));
    }

    /// <summary>
    /// 名称、目录名、简介、作者或标签是否包含关键字。
    /// </summary>
    /// <param name="keyword">搜索关键字，空文本匹配全部。</param>
    /// <returns>是否匹配。</returns>
    public bool Matches(string keyword) => _searchText.Contains(keyword, StringComparison.OrdinalIgnoreCase);

    /// <summary>形如“bgi≥0.61.0”的版本要求标签。</summary>
    [GeneratedRegex(@"^\s*(bgi|bettergi)\s*[≥>=]", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionTagRegex();
}
