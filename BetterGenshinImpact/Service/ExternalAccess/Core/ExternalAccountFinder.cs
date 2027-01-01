using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>按调用方填写的名称、UID 或 ID 找到账号，接口、AI 助手和命令行共用。</summary>
/// <param name="accounts">账号目录。</param>
public sealed class ExternalAccountFinder(IPuloniaAccountService accounts)
{
    /// <summary>找到一个账号。</summary>
    /// <param name="text">名称、UID 或 ID；没有填写时为账号列表中的第一个，不受窗口当前显示哪个账号影响。</param>
    /// <param name="ct">取消令牌。</param>
    /// <exception cref="KeyNotFoundException">没有这个账号。</exception>
    /// <exception cref="ArgumentException">有多个同名的账号。</exception>
    public async Task<ExternalAccount> FindAsync(string? text, CancellationToken ct = default)
        => new(Find((await accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts, text).Id);

    /// <summary>找到多个账号，保持填写的顺序，去掉重复的。</summary>
    /// <param name="texts">名称、UID 或 ID。</param>
    /// <param name="ct">取消令牌。</param>
    public async Task<IReadOnlyList<ExternalAccount>> FindAllAsync(IEnumerable<string> texts, CancellationToken ct = default)
    {
        var profiles = (await accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts;
        return texts.Select(text => new ExternalAccount(Find(profiles, text).Id)).Distinct().ToArray();
    }

    /// <summary>只在调用方填写时查找，用于按账号筛选。</summary>
    /// <param name="text">名称、UID 或 ID。</param>
    /// <param name="ct">取消令牌。</param>
    /// <returns>账号 ID；没有填写时为 null，表示全部账号。</returns>
    public async Task<string?> FindFilterAsync(string? text, CancellationToken ct = default)
        => string.IsNullOrWhiteSpace(text) ? null : (await FindAsync(text, ct).ConfigureAwait(false)).Id;

    /// <summary>在账号列表中查找。</summary>
    private static PuloniaGenshinAccountProfile Find(IReadOnlyList<PuloniaGenshinAccountProfile> profiles, string? text)
    {
        text = text?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return profiles[0];
        }

        // ID 和 UID 不会重复，优先于名称
        if (profiles.FirstOrDefault(profile => profile.Id == text || profile.Uid == text) is { } exact)
        {
            return exact;
        }

        var named = profiles.Where(profile => profile.Name.Trim().Equals(text, StringComparison.OrdinalIgnoreCase)).ToArray();
        return named.Length switch
        {
            1 => named[0],
            0 => throw new KeyNotFoundException($"没有账号“{text}”。现有账号：{string.Join("、", profiles.Select(profile => profile.Name))}。"),
            _ => throw new ArgumentException($"有 {named.Length} 个账号都叫“{text}”，请改用 UID 或账号 ID。")
        };
    }
}
