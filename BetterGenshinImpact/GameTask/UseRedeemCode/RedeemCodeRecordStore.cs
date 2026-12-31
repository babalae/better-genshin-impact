using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BetterGenshinImpact.Core.Config;
using Newtonsoft.Json;

namespace BetterGenshinImpact.GameTask.UseRedeemCode;

/// <summary>
/// 记录每个账号已经处理过的兑换码，避免每天重复尝试。
/// 每个 UID 一个文件，多个实例登录不同账号时互不影响。
/// </summary>
/// <param name="directory">记录文件所在目录。</param>
public sealed class RedeemCodeRecordStore(string directory)
{
    /// <summary>
    /// 每个账号最多保留的兑换码数量，超出时丢弃最早的。
    /// </summary>
    private const int MaxCodes = 200;

    /// <summary>
    /// 创建使用默认目录 User\RedeemCode 的记录。
    /// </summary>
    public RedeemCodeRecordStore() : this(Global.Absolute(@"User\RedeemCode"))
    {
    }

    /// <summary>
    /// 读取账号已处理的兑换码。文件不存在或内容损坏时返回空列表，最多导致重复尝试一次。
    /// </summary>
    /// <param name="uid">账号 UID。</param>
    /// <returns>已处理的兑换码，按处理顺序排列。</returns>
    public List<string> Load(int uid)
    {
        try
        {
            var path = GetPath(uid);
            return File.Exists(path) ? JsonConvert.DeserializeObject<List<string>>(File.ReadAllText(path)) ?? [] : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    /// <summary>
    /// 把兑换码加入账号的已处理记录。
    /// </summary>
    /// <param name="uid">账号 UID。</param>
    /// <param name="codes">新处理的兑换码。</param>
    public void Add(int uid, IEnumerable<string> codes)
    {
        var merged = Load(uid).Concat(codes).Distinct(StringComparer.Ordinal).TakeLast(MaxCodes).ToList();
        Directory.CreateDirectory(directory);
        File.WriteAllText(GetPath(uid), JsonConvert.SerializeObject(merged, Formatting.Indented));
    }

    /// <summary>
    /// 账号记录文件的路径。
    /// </summary>
    /// <param name="uid">账号 UID。</param>
    private string GetPath(int uid) => Path.Combine(directory, $"{uid}.json");
}
