using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BetterGenshinImpact.GameTask.AutoCombo.ComboPersist;

/// <summary>
/// 一次建树脚本的提取结果
/// </summary>
public sealed record ComboTreeExtractionResult
{
    /// <summary>顶层节点（正常情况恰好一个；LLM 建出多个平级根时会有多个，由调用方决定如何包装）</summary>
    public required IReadOnlyList<ComboTreeNodeDto> Roots { get; init; }

    /// <summary>
    /// 真正会被 <c>TreeBuilder.Build()</c> 返回的根节点。
    /// <para>
    /// CsTrees 的 <c>_root</c> 只由「闭合后栈内再无其它节点帧」的复合节点设置，
    /// 因此后出现的平级节点不会成为根。落盘必须按这个根，
    /// 否则存下来的树和实际跑起来的树不是同一棵。
    /// </para>
    /// </summary>
    public ComboTreeNodeDto? EffectiveRoot { get; init; }

    /// <summary>建树期间通过 <c>SetManualSkillCd</c> 设置的手动CD（非树节点，需单独保存）</summary>
    public required IReadOnlyDictionary<string, double> ManualSkillCds { get; init; }

    /// <summary>提取到的工具调用总数（含 End/BuildTree 等控制调用）</summary>
    public int FunctionCallCount { get; init; }

    /// <summary>LLM 中途推倒重来的次数</summary>
    public int ResetCount { get; init; }

    /// <summary>无法识别的工具名：可能是 LLM 幻觉，也可能来自更高版本。非空时调用方应拒绝落盘</summary>
    public IReadOnlyList<string> UnknownTools { get; init; } = [];

    /// <summary>是否提取到至少一个根节点</summary>
    public bool HasTree => Roots.Count > 0;
}

/// <summary>
/// 从建树对话里提取行为树结构
/// <para>
/// 建树过程就是 LLM 逐节点调用工具：每次调用对应一个节点的创建，<c>End</c> 对应一个作用域闭合。
/// 这份序列完整存在于 <see cref="ChatResponse.Messages"/> 中，因此不需要拦截器、不需要改运行时，
/// 只要按顺序重放一次状态机，就能把线性调用流折成嵌套树。
/// </para>
/// <para>
/// 状态机必须与 <c>BuildToolsBase</c> 的真实行为一致：<c>BuildTree</c> 会关闭全部剩余作用域，
/// 之后节点工具全部失效；<c>ResetTree</c> 清空一切；<c>SetManualSkillCd</c> 不受这些状态影响。
/// 否则提取出的树会与实际执行结果不一致。
/// </para>
/// </summary>
public static class ComboTreeScriptExtractor
{
    private const string ToolEnd = "end";
    private const string ToolBuildTree = "build_tree";
    private const string ToolResetTree = "reset_tree";
    private const string ToolRunTree = "run_tree";
    private const string ToolShowTreeStatus = "show_tree_status";
    private const string ToolSetManualSkillCd = "set_manual_skill_cd";

    /// <summary>
    /// 提取主树或兜底树。主树与兜底树是两次独立的 LLM 调用，需要分别传入各自的 messages
    /// </summary>
    /// <param name="messages">建树响应中的全部消息</param>
    /// <param name="logger">可选日志，用于报告被跳过的未知工具</param>
    public static ComboTreeExtractionResult Extract(IEnumerable<ChatMessage> messages, ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var stack = new List<ComboTreeNodeDto>();
        var roots = new List<ComboTreeNodeDto>();
        var manualSkillCds = new Dictionary<string, double>(StringComparer.Ordinal);
        var unknownTools = new List<string>();
        var callCount = 0;
        var resetCount = 0;
        var treeBuilt = false;
        ComboTreeNodeDto? effectiveRoot = null;

        // 关闭一个作用域；只有「闭合后栈空」的复合节点才会成为 Build() 的根（与 CsTrees 的 End 一致）
        void CloseOne()
        {
            if (CloseTopScope(stack, roots) is { } closed && ComboTreeNodeTypes.IsComposite(closed.Type))
            {
                effectiveRoot = closed;
            }
        }

        void CloseAll()
        {
            while (stack.Count > 0)
            {
                CloseOne();
            }
        }

        foreach (var call in EnumerateFunctionCalls(messages))
        {
            callCount++;
            var tool = NormalizeToolName(call.Name);
            var arguments = call.Arguments;

            // 设置类工具不受「树已构建」限制，必须最先判断
            if (tool == ToolSetManualSkillCd)
            {
                RecordManualSkillCd(arguments, manualSkillCds);
                continue;
            }

            if (tool == ToolResetTree)
            {
                stack.Clear();
                roots.Clear();
                manualSkillCds.Clear();
                treeBuilt = false;
                effectiveRoot = null;
                resetCount++;
                continue;
            }

            if (tool == ToolBuildTree)
            {
                // BuildTree 会关闭所有剩余作用域；重复调用时第二次起不再有实际效果
                if (!treeBuilt)
                {
                    CloseAll();
                    treeBuilt = true;
                }

                continue;
            }

            // 树已构建后，节点与 End 调用都会被工具层拒绝，提取时必须同样忽略，否则会多出节点
            if (treeBuilt)
            {
                continue;
            }

            if (tool == ToolEnd)
            {
                CloseOne();
                continue;
            }

            // 这两个工具在注册时已被排除，正常不会出现；出现则跳过
            if (tool == ToolRunTree || tool == ToolShowTreeStatus)
            {
                continue;
            }

            if (!ComboTreeNodeTypes.All.Contains(tool))
            {
                logger?.LogWarning("建树脚本中出现无法识别的工具「{Tool}」，已跳过", call.Name);
                unknownTools.Add(call.Name);
                continue;
            }

            var node = CreateNode(tool, arguments);
            if (node.IsComposite)
            {
                stack.Add(node);
            }
            else if (stack.Count == 0)
            {
                // 顶层叶子：兜底树在预建根作用域之前不会出现，但手写脚本可能出现
                roots.Add(node);
            }
            else
            {
                stack[^1].Children!.Add(node);
            }
        }

        // LLM 可能忘记 BuildTree 就结束响应：按「未闭合作用域自内向外折叠」收尾，
        // 与 BuildToolsBase.BuildTree 的 while (FrameCount > 0) End() 行为一致
        CloseAll();

        return new ComboTreeExtractionResult
        {
            Roots = roots,
            EffectiveRoot = effectiveRoot,
            ManualSkillCds = manualSkillCds,
            FunctionCallCount = callCount,
            ResetCount = resetCount,
            UnknownTools = unknownTools,
        };
    }

    private static IEnumerable<FunctionCallContent> EnumerateFunctionCalls(IEnumerable<ChatMessage> messages)
    {
        foreach (var message in messages)
        {
            foreach (var content in message.Contents)
            {
                if (content is FunctionCallContent call && !string.IsNullOrEmpty(call.Name))
                {
                    yield return call;
                }
            }
        }
    }

    /// <summary>
    /// 关闭栈顶作用域。仅当关闭后栈空（该节点成为顶层节点）时返回它，否则返回 null
    /// </summary>
    private static ComboTreeNodeDto? CloseTopScope(List<ComboTreeNodeDto> stack, List<ComboTreeNodeDto> roots)
    {
        if (stack.Count == 0)
        {
            return null;
        }

        var node = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        if (stack.Count == 0)
        {
            roots.Add(node);
            return node;
        }

        stack[^1].Children!.Add(node);
        return null;
    }

    private static void RecordManualSkillCd(
        IDictionary<string, object?>? arguments,
        Dictionary<string, double> manualSkillCds)
    {
        var avatarName = ReadString(arguments, "avatarName") ?? ReadString(arguments, "avatar");
        var seconds = ReadDouble(arguments, "seconds");
        if (string.IsNullOrWhiteSpace(avatarName) || seconds is null)
        {
            return;
        }

        // seconds <= 0 表示取消手动CD，与 SetManualSkillCd 的语义一致
        if (seconds.Value > 0)
        {
            manualSkillCds[avatarName] = seconds.Value;
        }
        else
        {
            manualSkillCds.Remove(avatarName);
        }
    }

    private static ComboTreeNodeDto CreateNode(string type, IDictionary<string, object?>? arguments) => new()
    {
        Type = type,
        Name = ReadString(arguments, "name") ?? "",
        Avatar = ReadString(arguments, "avatarName") ?? ReadString(arguments, "avatar"),
        Hold = ReadBool(arguments, "hold"),
        Seconds = ReadDouble(arguments, "seconds"),
        Times = ReadInt(arguments, "times"),
        Direction = ReadString(arguments, "direction"),
        Children = ComboTreeNodeTypes.IsComposite(type) ? [] : null,
    };

    private static string NormalizeToolName(string? name)
        => string.IsNullOrEmpty(name) ? string.Empty : ComboTreeNodeTypes.ToSnakeCase(name);

    // ── 参数读取：兼容 JsonElement / JsonNode / 原始类型 ──────────────

    private static bool TryGetArgument(IDictionary<string, object?>? arguments, string name, out object? value)
    {
        value = null;
        if (arguments is null)
        {
            return false;
        }

        if (arguments.TryGetValue(name, out value))
        {
            return true;
        }

        foreach (var pair in arguments)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        return false;
    }

    private static string? ReadString(IDictionary<string, object?>? arguments, string name)
    {
        if (!TryGetArgument(arguments, name, out var raw) || raw is null)
        {
            return null;
        }

        return raw switch
        {
            string s => s,
            JsonElement element => element.ValueKind switch
            {
                JsonValueKind.String => element.GetString(),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                JsonValueKind.True => "true",
                JsonValueKind.False => "false",
                _ => element.ToString(),
            },
            JsonNode node => node.ToString(),
            _ => Convert.ToString(raw, CultureInfo.InvariantCulture),
        };
    }

    private static double? ReadDouble(IDictionary<string, object?>? arguments, string name)
    {
        if (!TryGetArgument(arguments, name, out var raw) || raw is null)
        {
            return null;
        }

        switch (raw)
        {
            case double d:
                return d;
            case float f:
                return f;
            case int i:
                return i;
            case long l:
                return l;
            case decimal m:
                return (double)m;
            case JsonElement element:
                if (element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var fromElement))
                {
                    return fromElement;
                }

                return double.TryParse(element.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedElement)
                    ? parsedElement
                    : null;
            case JsonNode node:
                return double.TryParse(node.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedNode)
                    ? parsedNode
                    : null;
            default:
                return double.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture), NumberStyles.Float,
                    CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : null;
        }
    }

    private static int? ReadInt(IDictionary<string, object?>? arguments, string name)
    {
        var value = ReadDouble(arguments, name);
        if (value is null)
        {
            return null;
        }

        // LLM 可能把整数写成 7.0，直接四舍五入而不是截断，避免 6.999 变 6
        return (int)Math.Round(value.Value, MidpointRounding.AwayFromZero);
    }

    private static bool? ReadBool(IDictionary<string, object?>? arguments, string name)
    {
        if (!TryGetArgument(arguments, name, out var raw) || raw is null)
        {
            return null;
        }

        switch (raw)
        {
            case bool b:
                return b;
            case JsonElement element:
                return element.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.String => bool.TryParse(element.GetString(), out var fromString) ? fromString : null,
                    _ => null,
                };
            case JsonNode node:
                return bool.TryParse(node.ToString(), out var parsedNode) ? parsedNode : null;
            case string s:
                return bool.TryParse(s, out var parsedString) ? parsedString : null;
            default:
                return null;
        }
    }
}
