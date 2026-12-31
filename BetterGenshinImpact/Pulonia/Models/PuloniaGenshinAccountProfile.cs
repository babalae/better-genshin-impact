using Newtonsoft.Json;

namespace BetterGenshinImpact.Pulonia.Models;

/// <summary>
/// Pulonia 账号：一个原神游戏账号，以账号 ID 区分，显示为用户起的名称，带 UID 和服务器。
/// 登录资料（登录方式、图片、列表文字、凭据引用）可选，只在需要自动切换到该账号时填写；登录密码只保存在 Windows 凭据管理器。
/// </summary>
public sealed class PuloniaGenshinAccountProfile
{
    /// <summary>账号目录初始自带账号的名称；改名后它与普通账号没有区别。</summary>
    public const string MyAccountName = "我的账号";
    /// <summary>供计划、运行记录和账号进度引用的稳定身份，形如 <c>acc_</c> + 16 位短 ID。</summary>
    public string Id { get; set; } = PuloniaId.NewAccountId();
    /// <summary>用户可读名称，必填且目录内不重复。</summary>
    public string Name { get; set; } = "新账号";
    /// <summary>完整 UID（9 到 10 位数字），目录内不重复；目录中最多一个账号可以不填。</summary>
    public string? Uid { get; set; }
    /// <summary>服务器时区，取值与触发器相同；添加账号时默认取通用配置中的服务器时区。</summary>
    public PuloniaTaskServerTimeZone ServerTimeZone { get; set; } = PuloniaTaskServerTimeZone.UtcPlus8;
    /// <summary>在哪里玩。</summary>
    public GamePlace Place { get; set; }
    /// <summary>优先使用的登录方式。</summary>
    public PuloniaGenshinAccountLoginMode LoginMode { get; set; }
    /// <summary>
    /// 账号图片相对于 User/Pulonia 的路径。图片文件每次采集或导入都新建、不覆盖，
    /// 因此运行快照只需记录此路径即可固定图片内容；旧图片暂不清理。
    /// </summary>
    public string? ImagePath { get; set; }
    /// <summary>登录列表显示的完整脱敏账号文字。</summary>
    public string ListText { get; set; } = "";
    /// <summary>
    /// Windows 凭据的引用，不包含用户名或密码；目标名按账号固定，保存时覆盖同名凭据。
    /// 由账号存储确定：账号目录保存成功后才写入凭据，账号被移除或改用不使用密码的登录方式时清除引用并删除凭据。
    /// </summary>
    public string? CredentialReference { get; set; }

    /// <summary>是否可以在本机或桌面分身里自动换成这个账号：填写了登录资料，并且有 UID 可以核对。</summary>
    [JsonIgnore]
    public bool CanSwitchTo => HasLoginData && Uid is { Length: > 0 };

    /// <summary>所选的登录方式是否已经填写资料。</summary>
    [JsonIgnore]
    public bool HasLoginData => LoginMode switch
    {
        PuloniaGenshinAccountLoginMode.Image => ImagePath is not null,
        PuloniaGenshinAccountLoginMode.ListText => !string.IsNullOrWhiteSpace(ListText),
        PuloniaGenshinAccountLoginMode.Password => CredentialReference is not null,
        PuloniaGenshinAccountLoginMode.Automatic => ImagePath is not null
            || !string.IsNullOrWhiteSpace(ListText) || CredentialReference is not null,
        _ => false
    };

    /// <summary>
    /// 建立账号目录初始自带的“我的账号”：没有 UID，也没有登录资料。
    /// </summary>
    /// <param name="serverTimeZone">服务器时区，由调用方按通用配置决定</param>
    /// <returns>新的“我的账号”</returns>
    public static PuloniaGenshinAccountProfile CreateMyAccount(PuloniaTaskServerTimeZone serverTimeZone)
        => new() { Name = MyAccountName, ServerTimeZone = serverTimeZone };
}
