using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Llm;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.Agent;

/// <summary>
/// 发送给模型之前去掉个人信息：UID 和账号名换成代号，Windows 用户名、用户目录和密钥换成固定文字。
/// 代号在显示和执行操作时换回原来的内容，所以用户照常说账号名即可。
/// </summary>
public sealed partial class AgentPrivacyFilter(IPuloniaAccountService accounts, AllConfig config)
{
    /// <summary>替换用户目录的文字。</summary>
    private const string UserDirectoryText = "%USERPROFILE%";

    /// <summary>短于这个长度的密钥多半不是真的密钥，替换它会误伤其他文字。</summary>
    private const int MinSecretLength = 8;

    /// <summary>许多电脑都在用的 Windows 用户名，不能说明用户是谁，替换反而会破坏日志。</summary>
    private static readonly HashSet<string> CommonUserNames =
        new(StringComparer.OrdinalIgnoreCase) { "admin", "administrator", "user", "users", "guest", "owner", "default", "public" };

    /// <summary>当前的替换规则。</summary>
    private IReadOnlyList<Rule> _rules = [];

    /// <summary>一条替换规则。</summary>
    /// <param name="Pattern">要替换的内容。</param>
    /// <param name="Replacement">替换成什么。</param>
    /// <param name="Original">换回时使用的原文；不需要换回时为 null。</param>
    private sealed record Rule(Regex Pattern, string Replacement, string? Original = null);

    /// <summary>按当前的账号和密钥更新规则，每次发送前调用。</summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        // 供应商只能在界面线程读取，所以放在等待之前
        var secrets = config.LlmConfig.Providers.Select(provider => LlmApiKeyStore.Read(provider.Id)).ToArray();
        var profiles = (await accounts.LoadAccountsAsync(ct).ConfigureAwait(false)).Accounts;
        SetRules(profiles.Select(profile => (profile.Name, profile.Uid)).ToArray(),
            secrets,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName);
    }

    /// <summary>建立规则。</summary>
    /// <param name="profiles">账号名和 UID。</param>
    /// <param name="secrets">密钥。</param>
    /// <param name="userDirectory">用户目录。</param>
    /// <param name="userName">Windows 用户名。</param>
    internal void SetRules(IReadOnlyList<(string Name, string? Uid)> profiles, IEnumerable<string?> secrets, string userDirectory, string userName)
    {
        var rules = new List<Rule>();
        // 1. 密钥最先替换，它可能包含其他内容
        rules.AddRange(from secret in secrets
            where secret?.Trim().Length >= MinSecretLength
            select new Rule(new Regex(Regex.Escape(secret.Trim())), "[密钥]"));
        rules.Add(new Rule(SecretPattern(), "[密钥]"));

        // 2. 账号，代号按账号顺序编号
        foreach (var (index, profile) in profiles.Index())
        {
            if (!string.IsNullOrWhiteSpace(profile.Uid))
            {
                rules.Add(new Rule(new Regex($@"(?<!\d){Regex.Escape(profile.Uid)}(?!\d)"), $"[UID{index + 1}]", profile.Uid));
            }

            if (IsIdentifying(profile.Name))
            {
                rules.Add(new Rule(CreateWordPattern(profile.Name), $"[账号{index + 1}]", profile.Name));
            }
        }

        // 3. 用户目录，包括 JSON 中反斜杠写成两个的形式
        if (userDirectory.Length > 0)
        {
            rules.Add(new Rule(new Regex(Regex.Escape(userDirectory).Replace(@"\\", @"[\\/]{1,2}"), RegexOptions.IgnoreCase), UserDirectoryText));
        }

        if (userName.Length > 3 && !CommonUserNames.Contains(userName))
        {
            rules.Add(new Rule(CreateWordPattern(userName), "[Windows用户名]"));
        }

        _rules = rules;
    }

    /// <summary>去掉个人信息。</summary>
    public string Mask(string text) => _rules.Aggregate(text, (current, rule) => rule.Pattern.Replace(current, _ => rule.Replacement));

    /// <summary>把代号换回原来的内容，用于显示和执行操作。</summary>
    public string Restore(string text) => _rules.Where(rule => rule.Original is not null)
        .Aggregate(text, (current, rule) => current.Replace(rule.Replacement, rule.Original));

    /// <summary>账号名是否能说明用户是谁；默认名称和过短的名称不替换，否则会误伤大量无关文字。</summary>
    private static bool IsIdentifying(string name)
        => name.Length >= (name.All(char.IsAscii) ? 4 : 2) && name is not (PuloniaGenshinAccountProfile.MyAccountName or "新账号" or "我的账户" or "新账户");

    /// <summary>匹配一个名称；英文名称要求前后不是字母和数字，避免替换单词的一部分。</summary>
    private static Regex CreateWordPattern(string name)
        => new(name.All(char.IsAscii) ? $"(?<![A-Za-z0-9]){Regex.Escape(name)}(?![A-Za-z0-9])" : Regex.Escape(name));

    /// <summary>匹配常见的模型服务密钥。</summary>
    [GeneratedRegex(@"\bsk-[A-Za-z0-9_\-]{16,}")]
    private static partial Regex SecretPattern();
}
