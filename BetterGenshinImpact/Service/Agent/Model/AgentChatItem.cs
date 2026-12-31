using CommunityToolkit.Mvvm.ComponentModel;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.Service.Agent.Model;

/// <summary>对话中显示的一项内容。类型名写入对话文件，不能修改。</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(AgentUserMessage), "user")]
[JsonDerivedType(typeof(AgentReply), "reply")]
[JsonDerivedType(typeof(AgentStepGroup), "steps")]
[JsonDerivedType(typeof(AgentApproval), "approval")]
[JsonDerivedType(typeof(AgentNotice), "notice")]
[JsonDerivedType(typeof(AgentRun), "run")]
public abstract class AgentChatItem : ObservableObject;

/// <summary>针对某个账号的内容。</summary>
public abstract partial class AgentAccountItem : AgentChatItem
{
    /// <summary>账号 ID；与账号无关时为 null。</summary>
    public string? AccountId { get; init; }

    /// <summary>窗口现在是否显示着别的账号；此时提供“切换查看”。</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isElsewhere;
}

/// <summary>用户发送的内容。</summary>
public sealed class AgentUserMessage : AgentChatItem
{
    /// <summary>文字；只发送图片时为空。</summary>
    public required string Text { get; init; }

    /// <summary>一起发送的图片。</summary>
    public IReadOnlyList<AgentImage> Images { get; set; } = [];

    /// <summary>是否还没有交给模型。</summary>
    public bool IsPending { get; set; }
}

/// <summary>助手的一段回复。</summary>
public sealed partial class AgentReply : AgentChatItem
{
    /// <summary>Markdown 文字。</summary>
    [ObservableProperty]
    private string _text = string.Empty;

    /// <summary>是否正在生成。</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isStreaming;

    /// <summary>界面是否正在逐字显示；生成完毕后，可能还有文字没有显示出来。</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isTyping;

    /// <summary>逐字显示时已经出现的文字。</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private string _typedText = string.Empty;
}

/// <summary>软件给出的提示，例如已停止或连接失败。</summary>
public sealed partial class AgentNotice : AgentChatItem
{
    /// <summary>文字。</summary>
    public required string Text { get; init; }

    /// <summary>是否为错误。</summary>
    public bool IsError { get; init; }

    /// <summary>能否从这里继续；只有对话最后一项可以。</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool _canRetry;
}

/// <summary>一个步骤的状态。</summary>
public enum AgentStepStatus
{
    /// <summary>正在执行。</summary>
    Running,

    /// <summary>已完成。</summary>
    Completed,

    /// <summary>失败。</summary>
    Failed
}

/// <summary>助手直接执行的一个步骤。</summary>
public sealed partial class AgentStep : ObservableObject
{
    /// <summary>调用标识，用来对应结果。</summary>
    public required string CallId { get; init; }

    /// <summary>操作 ID。</summary>
    public string OperationId { get; init; } = string.Empty;

    /// <summary>名称。</summary>
    public required string Title { get; init; }

    /// <summary>参数，已换回原文。</summary>
    public required string Arguments { get; init; }

    /// <summary>结果的开头部分；还没有完成时为空。</summary>
    [ObservableProperty]
    private string _result = string.Empty;

    /// <summary>状态。</summary>
    [ObservableProperty]
    private AgentStepStatus _status;
}

/// <summary>连续执行的若干步骤，默认折叠成一行。</summary>
public sealed partial class AgentStepGroup : AgentChatItem
{
    /// <summary>步骤。</summary>
    public ObservableCollection<AgentStep> Steps { get; init; } = [];

    /// <summary>概括，例如“读取日志、搜索源码”。</summary>
    [ObservableProperty]
    private string _summary = string.Empty;

    /// <summary>是否还有步骤没有完成。</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isRunning;

    /// <summary>是否展开。</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isExpanded;
}

/// <summary>确认卡片中的一行。</summary>
/// <param name="Name">名称。</param>
/// <param name="Location">所在位置，例如设置页上的卡片；没有时为 null。</param>
/// <param name="OldValue">改前的值；不是修改时为 null。</param>
/// <param name="NewValue">改后的值，或参数的内容。</param>
/// <param name="Setting">修改的设置，为相对全部配置的属性路径，用来在设置页上找到它；不是设置时为 null。</param>
public sealed record AgentApprovalRow(string Name, string? Location, string? OldValue, string NewValue, string? Setting = null);

/// <summary>确认卡片的状态。</summary>
public enum AgentApprovalStatus
{
    /// <summary>等待用户决定。</summary>
    Pending,

    /// <summary>已允许，正在执行。</summary>
    Approved,

    /// <summary>用户没有允许。</summary>
    Rejected,

    /// <summary>已完成。</summary>
    Completed,

    /// <summary>执行失败。</summary>
    Failed,

    /// <summary>已完成，随后被用户撤销。</summary>
    Undone
}

/// <summary>一次修改前后的内容，用于撤销。</summary>
/// <param name="Target">设置分类或计划 ID；只有一份的内容（战斗队伍）为空。</param>
/// <param name="Before">修改前的内容；设置只包含要修改的几项。</param>
/// <param name="After">修改后的内容，用来判断之后有没有被再次修改；还没有执行完时为 null。</param>
/// <param name="Account">内容所属的账号 ID；计划与账号无关，为 null。</param>
public sealed record AgentChangeBackup(string Target, JsonObject Before, JsonObject? After, string? Account = null);

/// <summary>一次会产生影响的操作，按模式先问用户或直接执行。内容由程序按实际参数生成，不使用模型写的说明。</summary>
public sealed partial class AgentApproval : AgentAccountItem
{
    /// <summary>调用标识，用来对应结果。</summary>
    public required string CallId { get; init; }

    /// <summary>操作 ID。</summary>
    public required string OperationId { get; init; }

    /// <summary>操作类别。</summary>
    public required AgentOperationCategory Category { get; init; }

    /// <summary>要做的事情，例如“修改设置”。</summary>
    public required string Title { get; init; }

    /// <summary>具体内容。</summary>
    public IReadOnlyList<AgentApprovalRow> Rows { get; init; } = [];

    /// <summary>账号名称，取自具体内容；与账号无关，或只有一个账号时为 null。</summary>
    [JsonIgnore]
    public string? AccountName => Rows.FirstOrDefault(row => row.Name == AgentApprovalDescriber.AccountRowName)?.NewValue;

    /// <summary>对话框架的确认请求，允许后交还给它继续执行。</summary>
    public JsonElement Request { get; init; }

    /// <summary>允许后，本次对话中的同类操作是否不再询问。</summary>
    public bool GrantsConversation { get; init; }

    /// <summary>能否选择“以后不再问”：现在是逐项确认，而自动模式不会再问这个操作。</summary>
    public bool OffersAuto { get; init; }

    /// <summary>用户的决定是否已经交给对话框架。</summary>
    public bool IsAnswered { get; set; }

    /// <summary>是否只显示成一行：不用再问、会反复进行的操作。</summary>
    public bool IsCompact { get; init; }

    /// <summary>只显示一行时，是否展开看具体内容。</summary>
    [ObservableProperty]
    [property: JsonIgnore]
    private bool _isExpanded;

    /// <summary>状态。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndo))]
    private AgentApprovalStatus _status;

    /// <summary>执行失败或不能撤销的原因。</summary>
    [ObservableProperty]
    private string? _message;

    /// <summary>截取的画面，让用户看到发给模型的是什么；不是截图时为 null。</summary>
    [ObservableProperty]
    private AgentImage? _image;

    /// <summary>撤销所需的内容；不能撤销时为 null。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUndo))]
    private AgentChangeBackup? _backup;

    /// <summary>现在能否撤销。</summary>
    [JsonIgnore]
    public bool CanUndo => Status == AgentApprovalStatus.Completed && Backup?.After is not null;
}
