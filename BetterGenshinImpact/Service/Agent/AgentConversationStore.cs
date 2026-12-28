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
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>把对话保存为文件，每个对话一个。</summary>
/// <param name="directory">保存目录。</param>
/// <param name="logger">日志。</param>
public sealed class AgentConversationStore(string directory, ILogger<AgentConversationStore> logger)
{
    /// <summary>默认的保存目录。</summary>
    public static string DefaultDirectory => Global.Absolute(@"User\Agent\Sessions");

    /// <summary>JSON 选项；类型标记可能不在最前面，读取时要允许。</summary>
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        AllowOutOfOrderMetadataProperties = true,
        IgnoreReadOnlyProperties = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    /// <summary>列出对话，最近更新的在前；损坏的文件跳过。</summary>
    public Task<IReadOnlyList<AgentConversationSummary>> ListAsync() => Task.Run<IReadOnlyList<AgentConversationSummary>>(() => Directory.Exists(directory)
        ? Directory.GetFiles(directory, "*.json").Select(Read<AgentConversationSummary>).OfType<AgentConversationSummary>()
            .OrderByDescending(item => item.UpdatedAt).ToArray()
        : []);

    /// <summary>读取一个对话；不存在或已损坏时返回 null。</summary>
    public Task<AgentConversation?> LoadAsync(string id) => Task.Run(() => Read<AgentConversation>(GetPath(id)));

    /// <summary>保存对话。</summary>
    public void Save(AgentConversation conversation)
    {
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

    /// <summary>删除对话。</summary>
    public void Delete(string id) => File.Delete(GetPath(id));

    /// <summary>读取一个文件。</summary>
    private T? Read<T>(string path) where T : class
    {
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
            logger.LogWarning(exception, "读取 AI 助手的对话失败：{FileName}", Path.GetFileName(path));
            return null;
        }
    }

    /// <summary>对话文件的路径。</summary>
    private string GetPath(string id) => Path.Combine(directory, id + ".json");
}
