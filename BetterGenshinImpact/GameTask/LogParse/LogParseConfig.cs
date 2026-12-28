using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.GameTask.LogParse;

public partial class LogParseConfig : ObservableObject
{
    [ObservableProperty] string _cookie = "";
    [ObservableProperty] private Dictionary<string, GameInfo> _cookieDictionary = new();
    [ObservableProperty] private Dictionary<string, ScriptGroupLogParseConfig> _scriptGroupLogDictionary = new();

    // 历史账号只需按凭据查找角色，不应在字典键里保存可重用的原始 Cookie。
    internal static string AccountKey(string cookie) =>
        "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cookie)));

    // 旧配置保留角色映射，下次正常保存时不再写入历史 Cookie。
    internal void NormalizeAccountKeys()
    {
        Dictionary<string, GameInfo> accounts = new(StringComparer.Ordinal);
        foreach (var (key, role) in CookieDictionary)
        {
            bool isDigest = key.Length == 71 && key.StartsWith("sha256:", StringComparison.Ordinal)
                && key.AsSpan(7).IndexOfAnyExcept("0123456789ABCDEF") < 0;
            accounts[isDigest ? key : AccountKey(key)] = role;
        }
        CookieDictionary = accounts;
    }

    public partial class ScriptGroupLogParseConfig : ObservableObject
    {
        [ObservableProperty] private string _rangeValue = "CurrentConfig";
        [ObservableProperty] private string _dayRangeValue = "7";
        [ObservableProperty] private bool _hoeingStatsSwitch;
        [ObservableProperty] private bool _faultStatsSwitch;
        [ObservableProperty] private string _hoeingDelay= "0";
        [ObservableProperty] private bool _mergerStatsSwitch;
    }
}