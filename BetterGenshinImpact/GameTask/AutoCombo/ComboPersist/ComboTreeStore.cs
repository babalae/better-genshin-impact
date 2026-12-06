using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BetterGenshinImpact.GameTask.AutoCombo.ComboPersist;

/// <summary>
/// 连招树的文件存储：读、写、枚举、另存、改名、删除、分组
/// <para>
/// 根目录默认 <c>User/AutoCombo/Trees</c>，可通过构造参数替换（单测用临时目录，
/// 避免触碰 <see cref="Core.Config.Global"/> 的静态初始化）。
/// </para>
/// <para>
/// 写入采用「临时文件 + 原子替换」，保证任何时刻磁盘上要么是完整的新版本，要么是完整的旧版本，
/// 不会因为建树刚完成就崩溃而留下半截 JSON。
/// </para>
/// </summary>
public sealed class ComboTreeStore
{
    /// <summary>树文件扩展名</summary>
    public const string FileExtension = ".json";

    /// <summary>
    /// 序列化选项。允许注释与尾逗号，是因为这个格式同时要被人（和 LLM）手写；
    /// 中文不转义，保证文件可读可 diff。
    /// </summary>
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = true,
    };

    private readonly ILogger? _logger;

    /// <summary>
    /// 创建存储实例
    /// </summary>
    /// <param name="rootDir">树文件目录；传 null 用默认的 <c>User/AutoCombo/Trees</c></param>
    /// <param name="logger">可选日志，用于报告损坏文件与版本不兼容</param>
    public ComboTreeStore(string? rootDir = null, ILogger? logger = null)
    {
        RootDir = string.IsNullOrWhiteSpace(rootDir)
            ? BetterGenshinImpact.Core.Config.Global.Absolute(@"User\AutoCombo\Trees")
            : Path.GetFullPath(rootDir);
        // 回收站放在树目录内部：List 只扫顶层，不会把回收站里的文件当树读出来；
        // 同时每个存储实例（含单测的临时目录）天然拥有独立回收站，互不干扰
        TrashDir = Path.Combine(RootDir, ".trash");
        _logger = logger;
    }

    /// <summary>树文件目录</summary>
    public string RootDir { get; }

    /// <summary>删除操作的隔离目录：删除只是移动，不物理销毁</summary>
    public string TrashDir { get; }

    // ── 读 ──────────────────────────────────────────────────────────

    /// <summary>
    /// 读取一棵树。不存在、损坏或版本不兼容时返回 null（损坏文件会被隔离，版本问题只记日志）
    /// </summary>
    /// <exception cref="ArgumentException">id 为空或含路径穿越字符。这属于调用方错误，不静默吞掉</exception>
    public ComboTreeDocument? Load(string id)
    {
        var path = ResolvePath(id);
        if (!File.Exists(path))
        {
            return null;
        }

        return TryReadFile(path, out var document, out _) ? document : null;
    }

    /// <summary>
    /// 读取一棵树并给出失败原因
    /// </summary>
    /// <param name="id">树标识（等于文件名去掉扩展名）</param>
    /// <param name="document">读到的树</param>
    /// <param name="error">失败原因；成功时为 null</param>
    /// <returns>是否成功</returns>
    public bool TryLoad(string id, out ComboTreeDocument? document, out string? error)
    {
        document = null;
        error = null;

        string path;
        try
        {
            path = ResolvePath(id);
        }
        catch (ArgumentException e)
        {
            error = e.Message;
            return false;
        }

        if (!File.Exists(path))
        {
            error = $"连招树不存在：{id}";
            return false;
        }

        return TryReadFile(path, out document, out error);
    }

    /// <summary>
    /// 枚举全部树，按建树时间倒序。单个文件损坏不会影响整体列表
    /// </summary>
    public IReadOnlyList<ComboTreeSummary> List()
    {
        if (!Directory.Exists(RootDir))
        {
            return [];
        }

        var result = new List<ComboTreeSummary>();
        foreach (var path in Directory.EnumerateFiles(RootDir, "*" + FileExtension))
        {
            if (!TryReadFile(path, out var document, out var error))
            {
                if (error is not null)
                {
                    _logger?.LogWarning("跳过连招树 {Path}：{Error}", path, error);
                }

                continue;
            }

            result.Add(document!.ToSummary());
        }

        result.Sort((a, b) => b.BuiltAt.CompareTo(a.BuiltAt));
        return result;
    }

    /// <summary>
    /// 按队伍签名分组，用于「不同配队分别罗列」。
    /// 组内按建树时间倒序，组间按组内最新一棵的时间倒序
    /// </summary>
    public IReadOnlyList<ComboTreeGroup> GroupByTeam()
    {
        var groups = new Dictionary<string, List<ComboTreeSummary>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var summary in List())
        {
            if (!groups.TryGetValue(summary.TeamSignature, out var list))
            {
                groups[summary.TeamSignature] = list = [];
                order.Add(summary.TeamSignature);
            }

            list.Add(summary);
        }

        return [.. order.Select(signature => new ComboTreeGroup
        {
            TeamSignature = signature,
            AvatarNames = groups[signature][0].AvatarNames,
            Trees = groups[signature],
        })];
    }

    // ── 写 ──────────────────────────────────────────────────────────

    /// <summary>
    /// 保存一棵树（按 <see cref="ComboTreeDocument.Id"/> 定位）。已存在则整体替换
    /// </summary>
    public void Save(ComboTreeDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (string.IsNullOrWhiteSpace(document.Id))
        {
            throw new ArgumentException("连招树的 Id 不能为空", nameof(document));
        }

        var path = ResolvePath(document.Id);
        Directory.CreateDirectory(RootDir);

        var json = JsonSerializer.Serialize(document, JsonOptions);
        var tempPath = path + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, path, overwrite: true);
        }
        catch
        {
            TryDeleteFile(tempPath);
            throw;
        }

        _logger?.LogInformation("连招树已保存：{Path}", path);
    }

    /// <summary>
    /// 另存为一棵新的树：生成新 id、复制内容、刷新建树时间。
    /// 树节点 DTO 不可变，副本与源共享节点引用是安全的
    /// </summary>
    public ComboTreeDocument SaveAs(ComboTreeDocument source, string newName)
    {
        ArgumentNullException.ThrowIfNull(source);
        var id = NewUniqueId(newName);
        var copy = new ComboTreeDocument
        {
            SchemaVersion = source.SchemaVersion,
            Id = id,
            Name = string.IsNullOrWhiteSpace(newName) ? id : newName,
            AvatarNames = [.. source.AvatarNames],
            BuiltAt = DateTimeOffset.Now,
            Model = source.Model,
            Note = source.Note,
            ManualSkillCds = source.ManualSkillCds is null
                ? null
                : new Dictionary<string, double>(source.ManualSkillCds),
            Main = source.Main,
            Fallback = source.Fallback,
        };

        Save(copy);
        return copy;
    }

    /// <summary>
    /// 改名（只改显示名，不改文件名与 id）
    /// </summary>
    public void Rename(string id, string newName)
    {
        var document = Load(id) ?? throw new FileNotFoundException($"连招树不存在：{id}");
        document.Name = string.IsNullOrWhiteSpace(newName) ? document.Name : newName;
        Save(document);
    }

    /// <summary>
    /// 删除一棵树：移动到 <see cref="TrashDir"/>，不做物理删除
    /// </summary>
    /// <returns>是否确实删除了文件</returns>
    public bool Delete(string id)
    {
        var path = ResolvePath(id);
        if (!File.Exists(path))
        {
            return false;
        }

        Directory.CreateDirectory(TrashDir);
        var target = Path.Combine(
            TrashDir,
            $"{id}-{DateTime.Now:yyyyMMddHHmmss}-{Guid.NewGuid().ToString("N")[..4]}{FileExtension}");
        File.Move(path, target);
        _logger?.LogInformation("连招树已移入回收站：{Target}", target);
        return true;
    }

    // ── id ──────────────────────────────────────────────────────────

    /// <summary>
    /// 由显示名生成 id：时间戳 + 名字的安全化片段。
    /// 中文会被保留（Windows 文件名支持），标点折叠为连字符
    /// </summary>
    public static string NewId(string? name)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var slug = MakeSlug(name);
        return string.IsNullOrEmpty(slug) ? stamp : $"{stamp}-{slug}";
    }

    /// <summary>
    /// 生成一个当前目录下未被占用的 id
    /// </summary>
    public string NewUniqueId(string? name)
    {
        var baseId = NewId(name);
        var candidate = baseId;
        var suffix = 2;
        while (File.Exists(Path.Combine(RootDir, candidate + FileExtension)))
        {
            candidate = $"{baseId}-{suffix++}";
        }

        return candidate;
    }

    // ── 内部实现 ────────────────────────────────────────────────────

    private string ResolvePath(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("连招树 id 不能为空", nameof(id));
        }

        if (id.Contains("..", StringComparison.Ordinal)
            || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || id.IndexOf(Path.DirectorySeparatorChar) >= 0
            || id.IndexOf(Path.AltDirectorySeparatorChar) >= 0)
        {
            throw new ArgumentException($"非法的连招树 id：{id}", nameof(id));
        }

        return Path.Combine(RootDir, id + FileExtension);
    }

    private bool TryReadFile(string path, out ComboTreeDocument? document, out string? error)
    {
        document = null;
        error = null;

        string json;
        try
        {
            json = File.ReadAllText(path, Encoding.UTF8);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            error = $"读取失败：{e.Message}";
            return false;
        }

        ComboTreeDocument? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<ComboTreeDocument>(json, JsonOptions);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or ArgumentException)
        {
            error = $"JSON 解析失败：{e.Message}";
            QuarantineCorruptFile(path);
            return false;
        }

        if (parsed is null)
        {
            error = "JSON 内容为空";
            QuarantineCorruptFile(path);
            return false;
        }

        if (parsed.SchemaVersion > ComboTreeDocument.CurrentSchemaVersion)
        {
            error = $"该连招树由更高版本创建（schemaVersion {parsed.SchemaVersion} > {ComboTreeDocument.CurrentSchemaVersion}）";
            return false;
        }

        if (parsed.Main is null)
        {
            error = "缺少 main 节点";
            QuarantineCorruptFile(path);
            return false;
        }

        var typeError = FindUnknownNodeType(parsed.Main) ?? (parsed.Fallback is null ? null : FindUnknownNodeType(parsed.Fallback));
        if (typeError is not null)
        {
            error = typeError;
            return false;
        }

        Normalize(parsed, Path.GetFileNameWithoutExtension(path));
        document = parsed;
        return true;
    }

    /// <summary>
    /// 回填文件名派生的字段：id 以文件名为准，name 缺失时用 id 兜底
    /// </summary>
    private static void Normalize(ComboTreeDocument document, string fileId)
    {
        document.Id = fileId;
        if (string.IsNullOrWhiteSpace(document.Name))
        {
            document.Name = fileId;
        }
    }

    private static string? FindUnknownNodeType(ComboTreeNodeDto node)
    {
        if (!ComboTreeNodeTypes.All.Contains(node.Type))
        {
            return $"未知节点类型「{node.Type}」，可能是更高版本创建的树";
        }

        if (node.Children is null)
        {
            return null;
        }

        foreach (var child in node.Children)
        {
            var error = FindUnknownNodeType(child);
            if (error is not null)
            {
                return error;
            }
        }

        return null;
    }

    /// <summary>
    /// 把损坏文件移出扫描范围（改名为 <c>.json.corrupt-时间戳</c>），保留现场供排查，不静默删除
    /// </summary>
    private void QuarantineCorruptFile(string path)
    {
        try
        {
            var target = $"{path}.corrupt-{DateTime.Now:yyyyMMddHHmmss}";
            File.Move(path, target, overwrite: true);
            _logger?.LogWarning("连招树文件损坏，已隔离：{Target}", target);
        }
        catch (Exception e)
        {
            _logger?.LogWarning(e, "连招树文件损坏，且隔离失败：{Path}", path);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // 清理临时文件失败不影响主流程：下次 Save 会覆盖同名临时文件
        }
    }

    private static string MakeSlug(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(16);
        foreach (var c in name)
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(c);
            }
            else if (sb.Length > 0 && sb[^1] != '-')
            {
                sb.Append('-');
            }

            if (sb.Length >= 16)
            {
                break;
            }
        }

        return sb.ToString().Trim('-');
    }
}

/// <summary>
/// 一组同配队的连招树
/// </summary>
public sealed class ComboTreeGroup
{
    /// <summary>队伍签名（角色名排序后拼接）</summary>
    public required string TeamSignature { get; init; }

    /// <summary>该组第一棵树的队伍成员名，保持建树时的顺序</summary>
    public required IReadOnlyList<string> AvatarNames { get; init; }

    /// <summary>组内树，按建树时间倒序</summary>
    public required IReadOnlyList<ComboTreeSummary> Trees { get; init; }

    /// <summary>队伍显示名：按原顺序以「·」连接</summary>
    public string TeamDisplayName => string.Join("·", AvatarNames);
}
