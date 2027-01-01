using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Infrastructure.Storage;
using BetterGenshinImpact.Service.Agent.Model;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>
/// 保存对话，每个对话一个目录：对话内容和图片，以后还可以放助手写出的文件。保存和删除都在界面线程调用。
/// </summary>
/// <param name="directory">保存全部对话的目录。</param>
/// <param name="logger">日志。</param>
public sealed class AgentConversationStore(string directory, ILogger<AgentConversationStore> logger)
{
    /// <summary>默认的保存目录。</summary>
    public static string DefaultDirectory => Global.Absolute(@"User\Agent\Sessions");

    /// <summary>对话内容的文件名。</summary>
    private const string FileName = "conversation.json";

    /// <summary>保存图片的子目录。</summary>
    private const string ImageDirectoryName = "images";

    /// <summary>JSON 选项；类型标记可能不在最前面，读取时要允许。</summary>
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        AllowOutOfOrderMetadataProperties = true,
        IgnoreReadOnlyProperties = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>已经删除的对话。删除前开始的异步工作（更新运行卡片、撤销）结束后还会保存，不能让对话重新出现。</summary>
    private readonly HashSet<string> _deleted = [];

    /// <summary>列出对话，最近更新的在前；损坏的跳过。</summary>
    public Task<IReadOnlyList<AgentConversationSummary>> ListAsync() => Task.Run<IReadOnlyList<AgentConversationSummary>>(() => Directory.Exists(directory)
        ? Directory.GetDirectories(directory).Select(ReadSummary).OfType<AgentConversationSummary>().OrderByDescending(item => item.UpdatedAt).ToArray()
        : []);

    /// <summary>读取一个对话；不存在或已损坏时返回 null。</summary>
    public Task<AgentConversation?> LoadAsync(string id) => Task.Run(() =>
    {
        if (Read<AgentConversation>(id) is not { } conversation)
        {
            return null;
        }

        conversation.Id = id;
        foreach (var approval in conversation.Items.OfType<AgentApproval>().Where(item => item.Image is not null))
        {
            approval.Image = Locate(approval.Image!);
        }

        foreach (var message in conversation.Items.OfType<AgentUserMessage>())
        {
            message.Images = message.Images.Select(Locate).ToArray();
        }

        return conversation;

        // 按现在的目录写明图片的位置
        AgentImage Locate(AgentImage image) => image with { Path = Path.Combine(GetImageDirectory(id), image.Name) };
    });

    /// <summary>保存对话；已经删除的不再写回。</summary>
    public void Save(AgentConversation conversation)
    {
        if (_deleted.Contains(conversation.Id))
        {
            return;
        }

        try
        {
            AtomicFile.WriteAllText(GetPath(conversation.Id), JsonSerializer.Serialize(conversation, JsonOptions));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // 保存失败不影响继续对话
            logger.LogWarning(exception, "保存 AI 助手的对话失败");
        }
    }

    /// <summary>删除对话和它的全部文件。</summary>
    public void Delete(string id)
    {
        _deleted.Add(id);
        if (Directory.Exists(GetDirectory(id)))
        {
            Directory.Delete(GetDirectory(id), true);
        }
    }

    /// <summary>删除全部对话和它们的文件；被占用的文件跳过并计数。</summary>
    /// <param name="ct">取消令牌。</param>
    public Task<StorageCleanupResult> ClearAsync(CancellationToken ct)
    {
        // 先定好要删除哪些，之后新建的对话不受影响
        var paths = Directory.Exists(directory) ? Directory.GetFileSystemEntries(directory) : [];
        _deleted.UnionWith(paths.Select(path => Path.GetFileName(path)));
        return Task.Run(() => paths.Aggregate(StorageCleanupResult.Empty, (total, path) => total.Add(StorageFileOperations.DeletePath(path, ct))), ct);
    }

    /// <summary>对话保存图片的目录，不一定已经建立。</summary>
    public string GetImageDirectory(string id) => Path.Combine(GetDirectory(id), ImageDirectoryName);

    /// <summary>读取一个目录中的对话的标题和时间；不是对话的目录为 null。</summary>
    private AgentConversationSummary? ReadSummary(string path)
    {
        var id = Path.GetFileName(path);
        return Read<AgentConversationSummary>(id) is { } summary ? summary with { Id = id } : null;
    }

    /// <summary>读取一个对话的内容。</summary>
    private T? Read<T>(string id) where T : class
    {
        var path = GetPath(id);
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<T>(stream, JsonOptions);
        }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "读取 AI 助手的对话失败：{Id}", id);
            return null;
        }
    }

    /// <summary>对话的目录。</summary>
    private string GetDirectory(string id) => Path.Combine(directory, id);

    /// <summary>对话内容的路径。</summary>
    private string GetPath(string id) => Path.Combine(GetDirectory(id), FileName);
}
