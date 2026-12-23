using System.Reflection;
using System.Text;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Script.Repositories;
using BetterGenshinImpact.Pulonia.Executors;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.ViewModel.Windows.Pulonia;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.UnitTest.Pulonia;

/// <summary>
/// 添加地图追踪任务时的资源目录树：目录树按展开状态平铺成列表行，展开、折叠只增删对应的行，
/// 折叠与搜索都不会让选中项从列表中消失，目录的路线 CD 统计与逐个文件识别一致。
/// 使用临时文件式仓库，不启动主程序、不显示窗口。
/// </summary>
[Collection("GlobalConfig")]
public sealed class PuloniaTaskCreationResourceTreeTests : IDisposable
{
    /// <summary>本测试独占的临时目录。</summary>
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bgi-" + BetterGenshinImpact.Helpers.ShortId.Create(null, 8));

    /// <summary>测试前的全局配置，结束时还原；仓库选择器读取全局配置中的官方渠道。</summary>
    private readonly AllConfig? _previousConfig = ConfigService.Config;

    /// <summary>设置全局配置。</summary>
    public PuloniaTaskCreationResourceTreeTests() => SetGlobalConfig(new AllConfig());

    /// <summary>
    /// 初始只展开仓库根目录；展开、折叠只插入或移除该目录下的可见行，子目录保留各自的展开状态；
    /// 折叠包含选中项的目录时改为选中该目录。
    /// </summary>
    [Fact]
    public async Task ExpandAndCollapse_UpdateOnlyAffectedRows()
    {
        var viewModel = await CreateViewModelAsync();

        // 1. 初始：仓库根目录展开，目录排在文件前
        Assert.Equal(["测试仓库", "采集", "其他路线"], Names(viewModel));
        Assert.Equal([0, 1, 1], viewModel.VisibleResourceNodes.Select(node => node.Depth));
        var gather = Node(viewModel, "采集");
        Assert.True(gather.HasChildren);
        Assert.False(gather.IsExpanded);

        // 2. 展开“采集”再展开“薄荷”，只在各自后面插入子项
        viewModel.ToggleResourceNodeCommand.Execute(gather);
        Assert.Equal(["测试仓库", "采集", "薄荷", "蘑菇", "其他路线"], Names(viewModel));
        viewModel.ExpandResourceNodeCommand.Execute(Node(viewModel, "薄荷"));
        Assert.Equal(["测试仓库", "采集", "薄荷", "路线一", "路线二", "蘑菇", "其他路线"], Names(viewModel));
        Assert.Equal([0, 1, 2, 3, 3, 2, 1], viewModel.VisibleResourceNodes.Select(node => node.Depth));

        // 3. 文件没有子项，展开无效
        viewModel.ExpandResourceNodeCommand.Execute(Node(viewModel, "路线一"));
        Assert.Equal(7, viewModel.VisibleResourceNodes.Count);

        // 4. 选中深层文件后折叠“采集”：选中改为“采集”，移除它的全部可见后代
        viewModel.SelectedResourceTreeNode = Node(viewModel, "路线一");
        viewModel.CollapseResourceNodeCommand.Execute(gather);
        Assert.Same(gather, viewModel.SelectedResourceTreeNode);
        Assert.Same(gather.Resource, viewModel.SelectedResource);
        Assert.Equal(["测试仓库", "采集", "其他路线"], Names(viewModel));

        // 5. 重新展开时“薄荷”仍保持展开
        viewModel.ToggleResourceNodeCommand.Execute(gather);
        Assert.Equal(["测试仓库", "采集", "薄荷", "路线一", "路线二", "蘑菇", "其他路线"], Names(viewModel));
        viewModel.Close();
    }

    /// <summary>
    /// 搜索时展开全部命中目录；清空搜索后只展开仓库根目录和选中项的上级，选中项保持选中且在列表中可见。
    /// </summary>
    [Fact]
    public async Task Search_KeepsSelectionVisibleAfterClearing()
    {
        var viewModel = await CreateViewModelAsync();

        await SearchAsync(viewModel, "蘑菇");
        Assert.Equal(["测试仓库", "采集", "蘑菇", "路线三"], Names(viewModel));
        viewModel.SelectedResourceTreeNode = Node(viewModel, "路线三");
        var selectedPath = viewModel.SelectedResource!.RelativePath;

        await SearchAsync(viewModel, string.Empty);
        Assert.Equal(["测试仓库", "采集", "薄荷", "蘑菇", "路线三", "其他路线"], Names(viewModel));
        Assert.NotNull(viewModel.SelectedResourceTreeNode);
        Assert.Contains(viewModel.SelectedResourceTreeNode, viewModel.VisibleResourceNodes);
        Assert.Equal(selectedPath, viewModel.SelectedResource!.RelativePath);

        // 没有命中的关键字清空列表和选择
        await SearchAsync(viewModel, "不存在的路线");
        Assert.Empty(viewModel.VisibleResourceNodes);
        Assert.Null(viewModel.SelectedResource);
        viewModel.Close();
    }

    /// <summary>选中目录时按路径统计路线 CD 识别结果，与逐个文件自动识别的材料一致。</summary>
    [Fact]
    public async Task DirectoryCooldownHint_CountsRecognizedMaterials()
    {
        var viewModel = await CreateViewModelAsync();

        viewModel.SelectedResourceTreeNode = Node(viewModel, "测试仓库");
        Assert.Equal("路线 CD：4 个路线文件，识别 3 个（薄荷 2、蘑菇 1），1 个未识别刷新规则（成功后不会跳过）。", viewModel.CooldownHint);

        viewModel.ToggleResourceNodeCommand.Execute(Node(viewModel, "采集"));
        viewModel.SelectedResourceTreeNode = Node(viewModel, "薄荷");
        Assert.Equal("路线 CD：2 个路线文件，识别 2 个（薄荷 2）。", viewModel.CooldownHint);
        viewModel.Close();
    }

    /// <summary>删除临时目录并还原全局配置。</summary>
    public void Dispose()
    {
        SetGlobalConfig(_previousConfig);
        try
        {
            Directory.Delete(_root, true);
        }
        catch (IOException)
        {
            // 来源锁文件可能仍被占用，留给系统清理临时目录
        }
    }

    /// <summary>建立小型文件式仓库并加载地图追踪添加弹窗的视图模型。</summary>
    private async Task<PuloniaTaskCreationDialogViewModel> CreateViewModelAsync()
    {
        // 1. 仓库结构：采集/薄荷 两条、采集/蘑菇 一条、根目录一条未识别规则的路线
        var source = Path.Combine(_root, "repos", "source");
        var routes = new[] { "采集/薄荷/路线一.json", "采集/薄荷/路线二.json", "采集/蘑菇/路线三.json", "其他路线.json" };
        var pathing = new JObject { ["name"] = "pathing", ["type"] = "directory", ["children"] = new JArray() };
        foreach (var route in routes)
        {
            AddIndexNode(pathing, route.Split('/'));
            Write(source, "repo/pathing/" + route, "{}");
        }
        Write(source, "repo.json", new JObject { ["indexes"] = new JArray(pathing) }.ToString());

        // 2. 注册为地图追踪当前选择的仓库，弹窗只读取该仓库
        var store = new ScriptRepositoryStore(Path.Combine(_root, "resources"), Path.Combine(_root, "repos"));
        var registration = await store.RegisterAsync(source, "测试仓库");
        await store.SelectRepositoryAsync("pathing", registration.Id);
        var definitions = new PuloniaPathingTaskExecutor(new AllConfig()).Definitions;
        var viewModel = new PuloniaTaskCreationDialogViewModel(definitions, new PuloniaTaskResourceCatalog(store), "pathing");
        await viewModel.InitializeAsync();
        // 4 个目录（含仓库根目录）与 4 条路线
        Assert.Equal("已找到 8 项可用资源。", viewModel.StatusMessage);
        return viewModel;
    }

    /// <summary>按路径逐级加入仓库索引节点。</summary>
    private static void AddIndexNode(JObject parent, IReadOnlyList<string> segments)
    {
        var children = (JArray)parent["children"]!;
        var isFile = segments.Count == 1;
        var node = children.OfType<JObject>().FirstOrDefault(child => child.Value<string>("name") == segments[0]);
        if (node is null)
        {
            node = new JObject { ["name"] = segments[0], ["type"] = isFile ? "file" : "directory" };
            if (!isFile)
                node["children"] = new JArray();
            children.Add(node);
        }
        if (!isFile)
            AddIndexNode(node, segments.Skip(1).ToArray());
    }

    /// <summary>输入搜索词并等待防抖后的列表重建。</summary>
    private static async Task SearchAsync(PuloniaTaskCreationDialogViewModel viewModel, string keyword)
    {
        viewModel.SearchText = keyword;
        for (var i = 0; i < 100 && (viewModel.ResourceTreeKeyword != keyword || viewModel.SearchText != keyword); i++)
            await Task.Delay(20);
        // 关键字与上一次相同时列表标识不变，再等过防抖时间
        await Task.Delay(250);
        Assert.Equal(keyword, viewModel.ResourceTreeKeyword);
    }

    /// <summary>列表中可见行的名称。</summary>
    private static string[] Names(PuloniaTaskCreationDialogViewModel viewModel)
        => viewModel.VisibleResourceNodes.Select(node => node.DisplayName).ToArray();

    /// <summary>按名称取列表中的可见行。</summary>
    private static PuloniaTaskResourceTreeNodeViewModel Node(PuloniaTaskCreationDialogViewModel viewModel, string name)
        => viewModel.VisibleResourceNodes.Single(node => node.DisplayName == name);

    /// <summary>以 UTF-8 无 BOM 写入临时文件。</summary>
    private static void Write(string root, string relative, string content)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    /// <summary>全局配置只能由配置服务写入，测试通过反射替换。</summary>
    private static void SetGlobalConfig(AllConfig? config)
        => typeof(ConfigService).GetProperty(nameof(ConfigService.Config), BindingFlags.Public | BindingFlags.Static)!.SetValue(null, config);
}
