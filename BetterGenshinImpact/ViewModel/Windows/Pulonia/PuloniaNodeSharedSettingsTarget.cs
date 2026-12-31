using System;
using System.Collections.Generic;
using System.Linq;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.ViewModel.Pages.Pulonia;
using Newtonsoft.Json.Linq;

namespace BetterGenshinImpact.ViewModel.Windows.Pulonia;

/// <summary>
/// 共享设置编辑器的编辑对象，即一个任务树节点：显示设置链继承，修改写入节点自身的共享设置，经文档撤销与自动保存。
/// 编辑器只通过这里读取有效值和写入修改，不关心值存放在哪里。
/// </summary>
public sealed class PuloniaNodeSharedSettingsTarget : IDisposable
{
    /// <summary>节点 ID；撤销会重建树包装，按 ID 找回当前包装。</summary>
    private readonly string _nodeId;

    /// <summary>节点所属文档。</summary>
    public PuloniaTaskPlanDocumentViewModel Document { get; }

    /// <summary>当前节点包装。</summary>
    public PuloniaTaskNodeViewModel Node { get; private set; }

    /// <summary>节点仍在文档中。</summary>
    private bool _isAvailable = true;

    /// <summary>节点的内容在外部发生变化（撤销、其他窗口修改）。</summary>
    public event EventHandler? Changed;

    /// <summary>以指定节点建立编辑对象，并订阅文档内容变化。</summary>
    public PuloniaNodeSharedSettingsTarget(PuloniaTaskNodeViewModel node)
    {
        Node = node;
        _nodeId = node.Id;
        Document = node.Document;
        Document.ContentChanged += OnDocumentChanged;
    }

    /// <summary>编辑器标题，例如“共享设置 · 分组「蒙德」”。</summary>
    public string Title => "共享设置 · " + (Document.IsPlanRoot(Node) ? $"计划「{Document.Name}」"
        : Node.IsLeaf ? $"任务「{Node.Name}」"
        : Node.Model.Source?.Kind == "plan" ? $"引用「{Node.Name}」"
        : $"分组「{Node.Name}」");

    /// <summary>标题下的说明。</summary>
    public string Description => Document.IsPlanRoot(Node)
        ? "计划级设置会传给本计划的全部任务；分组和任务上修改的项优先。"
        : Node.IsLeaf
            ? "只对这个任务生效；未修改的项沿用上层设置。"
            : Node.Model.Source?.Kind == "plan"
                ? "这里的设置会替换被引用计划的计划级设置；被引用计划内部分组和任务上的设置仍然优先。"
                : "这里的设置会传给本组下的全部任务；子组和任务上修改的项优先。";

    /// <summary>节点是否仍然存在；被删除后为 false，编辑器转为只读。</summary>
    public bool IsAvailable => _isAvailable;

    /// <summary>节点能使用的设置项；为 null 表示全部（分组、计划根、引用）。叶子只能使用其能力绑定的设置项。</summary>
    public IReadOnlySet<string>? AllowedKeys => Node.IsLeaf
        ? Document.GetSharedSettingUsage(Node).Keys ?? new HashSet<string>(StringComparer.Ordinal)
        : null;

    /// <summary>每个类别影响的任务数说明；为空表示不显示。类别 ID 不在其中时视为没有任务使用。</summary>
    public IReadOnlyDictionary<string, string>? CategoryUsage
    {
        get
        {
            if (Node.IsLeaf)
                return null;
            var usage = Document.GetSharedSettingUsage(Node);
            return usage.CategoryCounts.ToDictionary(item => item.Key, item =>
            {
                var total = item.Value.Values.Sum();
                var detail = string.Join("、", item.Value.OrderByDescending(pair => pair.Value)
                    .Select(pair => $"{pair.Key} {pair.Value}"));
                return $"影响 {total} 个任务（{detail}）";
            }, StringComparer.Ordinal);
        }
    }

    /// <summary>节点自身的设置覆盖。</summary>
    public JObject OwnSettings => Node.Model.Settings;

    /// <summary>读取每个设置项的有效值、来源文本与来源种类。</summary>
    public IReadOnlyDictionary<string, PuloniaSharedSettingEffectiveValue> GetEffective()
    {
        var resolution = Document.ResolveNodeSettings(Node);
        return resolution.Values.ToDictionary(item => item.Key, item =>
        {
            var source = resolution.Sources[item.Key];
            return new PuloniaSharedSettingEffectiveValue(item.Value, Document.DescribeSettingSource(source, Node), ToKind(source));
        }, StringComparer.Ordinal);
    }

    /// <summary>把设置链来源归为界面的来源种类：本节点自身的修改单独标出，其余节点的修改视为继承。</summary>
    private PuloniaSharedSettingSourceKind ToKind(PuloniaSettingSource source) => source.Kind switch
    {
        PuloniaSettingSourceKind.Default => PuloniaSharedSettingSourceKind.Default,
        _ => source.Level?.Node.Id == Node.Id ? PuloniaSharedSettingSourceKind.Own : PuloniaSharedSettingSourceKind.Inherited
    };

    /// <summary>读取恢复继承后每个设置项的值。</summary>
    public IReadOnlyDictionary<string, JToken> GetInherited()
        => Document.ResolveInheritedSettings(Node).Values;

    /// <summary>设置项沿设置链的取值说明，用于悬停查看。</summary>
    public string GetHistoryText(string key)
        => string.Join("\n", Document.GetSettingHistory(Node, key).Select(entry =>
            (entry.IsEffective ? "▶ " : "　 ") + entry.Location + "：" + PuloniaSharedSettingText.Format(key, entry.Value, Document.CombatTeams)));

    /// <summary>覆盖一个设置项。</summary>
    public void Set(string key, JToken value) => Document.SetSetting(Node, key, value);

    /// <summary>一次覆盖多个设置项，只占用一次撤销。</summary>
    public void SetMany(JObject values) => Document.SetSettings(Node, values);

    /// <summary>恢复一个设置项的继承。</summary>
    public void Reset(string key) => Document.ResetSetting(Node, key);

    /// <summary>恢复全部设置项的继承。</summary>
    public void ResetAll() => Document.ResetAllSettings(Node);

    /// <summary>移除与继承值相同的覆盖，返回移除数量。</summary>
    public int RemoveRedundant() => Document.RemoveRedundantSettings(Node);

    /// <summary>文档变化后按 ID 找回节点包装；节点被删除时转为不可用。</summary>
    private void OnDocumentChanged(object? sender, EventArgs e)
    {
        if (!Document.EnumerateNodes().Contains(Node))
        {
            if (Document.EnumerateNodes().FirstOrDefault(item => item.Id == _nodeId) is { } current)
                Node = current;
            else
                _isAvailable = false;
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>解除对文档事件的订阅。</summary>
    public void Dispose()
    {
        Document.ContentChanged -= OnDocumentChanged;
    }
}
