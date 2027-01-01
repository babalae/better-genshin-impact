using BetterGenshinImpact.Core.Llm;
using CommunityToolkit.Mvvm.ComponentModel;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.Service.Agent.Model;

/// <summary>一个对话，保存为一个目录。</summary>
public sealed partial class AgentConversation : ObservableObject
{
    /// <summary>标识，也是目录名；以目录名为准，不写入文件。</summary>
    [JsonIgnore]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>标题，取自用户的第一句话；还没有发送过内容时为空。</summary>
    [ObservableProperty]
    private string _title = string.Empty;

    /// <summary>最近一次更新的时间。</summary>
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.Now;

    /// <summary>界面上显示的内容。</summary>
    public ObservableCollection<AgentChatItem> Items { get; init; } = [];

    /// <summary>对话中的全部图片，最早的在前。</summary>
    [JsonIgnore]
    public IEnumerable<AgentImage> Images => Items.SelectMany(item => item switch
    {
        AgentUserMessage message => message.Images,
        AgentApproval { Image: { } image } => [image],
        _ => []
    });

    /// <summary>最近一次回复使用的模型，用来判断是否换过模型；还没有回复过时为 null。</summary>
    public LlmModelReference? Model { get; set; }

    /// <summary>用户允许后不再询问的操作类别。</summary>
    public HashSet<AgentOperationCategory> GrantedCategories { get; init; } = [];

    /// <summary>用户是否对这个对话选择了完全放行。不保存，重新打开后恢复为平时的模式，避免以后忘记它仍然开着。</summary>
    [JsonIgnore]
    public bool IsUnrestricted { get; set; }

    /// <summary>对话框架保存的内容，包括发给模型的完整记录；还没有发送过内容时为 null。</summary>
    public JsonElement? Session { get; set; }
}

/// <summary>历史对话列表中的一项。</summary>
/// <param name="Id">标识。</param>
/// <param name="Title">标题。</param>
/// <param name="UpdatedAt">最近一次更新的时间。</param>
public sealed record AgentConversationSummary(string Id, string Title, DateTimeOffset UpdatedAt);
