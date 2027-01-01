using System.Windows.Media;
using BetterGenshinImpact.Pulonia.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BetterGenshinImpact.ViewModel.Pages.Pulonia;

/// <summary>
/// “管理账号”窗口中一个账号的编辑草稿：名称、UID、服务器与登录资料都直接在这里编辑，点“保存”时一次保存整个目录。
/// 同时提供列表行的展示文字（UID 尾号、正在哪个实例做什么、最近一次运行）。
/// </summary>
public sealed partial class PuloniaAccountItemViewModel : ObservableObject
{
    /// <summary>账号 ID，草稿与已保存资料共用，不可修改。</summary>
    public string Id { get; }

    /// <summary>最近一次读取或保存的资料；新增且尚未保存的账号为 null。测试切换只使用已保存的资料。</summary>
    public PuloniaGenshinAccountProfile? Saved { get; private set; }

    /// <summary>账号名称草稿。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AvatarText))]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private string _name;

    /// <summary>头像底色，按账号在列表中的顺序确定，与标题栏的账号切换器相同。</summary>
    [ObservableProperty] private Brush _avatarBrush = AccountAvatar.GetBrush(0);

    /// <summary>完整 UID 草稿；留空表示不填 UID（目录中最多一个账号可以不填）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UidText))]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private string _uid;

    /// <summary>服务器时区草稿。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private PuloniaTaskServerTimeZone _serverTimeZone;

    /// <summary>登录方式草稿。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesImage))]
    [NotifyPropertyChangedFor(nameof(UsesListText))]
    [NotifyPropertyChangedFor(nameof(UsesPassword))]
    [NotifyPropertyChangedFor(nameof(WillDeleteCredential))]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private PuloniaGenshinAccountLoginMode _loginMode;

    /// <summary>登录列表中显示的脱敏账号文字草稿。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private string _listText;

    /// <summary>账号图片相对于 User/Pulonia 的路径草稿。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private string? _imagePath;

    /// <summary>登录用户名草稿，只在内存中，保存时交给存储层写入 Windows 凭据。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private string _loginUsername = "";

    /// <summary>登录密码草稿，只在内存中，保存时交给存储层写入 Windows 凭据。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private string _loginPassword = "";

    /// <summary>
    /// 账号正在做什么，如“正在网页版云原神 · 小号a 做 每日一条龙”；没有在运行时为空。窗口打开期间按账号占用定时读取。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    private string _runningText = "";

    /// <summary>最近一次运行的时间和任务，如“昨天 04:31 · 每日一条龙”，列表中没有在运行时显示；没有运行过时为空。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLastRun))]
    private string _lastRunSummary = "";

    /// <summary>“资料”中最近一次运行的完整说明，如“每日委托 · 已完成 · 2026-11-01 04:31:00 · 网页版云原神 · a”。</summary>
    [ObservableProperty] private string _lastRunText = "";

    /// <summary>
    /// 由已保存的资料建立草稿。
    /// </summary>
    /// <param name="saved">账号目录中的资料</param>
    public PuloniaAccountItemViewModel(PuloniaGenshinAccountProfile saved) : this(saved, isSaved: true)
    {
    }

    /// <summary>
    /// 建立草稿；添加账号传入尚未保存的资料。
    /// </summary>
    /// <param name="profile">账号资料</param>
    /// <param name="isSaved">资料是否已经保存在账号目录中</param>
    public PuloniaAccountItemViewModel(PuloniaGenshinAccountProfile profile, bool isSaved)
    {
        Id = profile.Id;
        Saved = isSaved ? profile : null;
        _name = profile.Name;
        _uid = profile.Uid ?? "";
        _serverTimeZone = profile.ServerTimeZone;
        _loginMode = profile.LoginMode;
        _listText = profile.ListText;
        _imagePath = profile.ImagePath;
    }

    /// <summary>头像中的文字。</summary>
    public string AvatarText => AccountAvatar.GetText(Name);

    /// <summary>列表中显示的 UID：尾号四位或“未填写 UID”。</summary>
    public string UidText => Uid.Trim() is { Length: > 0 } uid
        ? PuloniaTaskHistoryText.UidTail(uid)
        : "未填写 UID";

    /// <summary>账号是否正被运行占用。</summary>
    public bool IsRunning => RunningText.Length > 0;

    /// <summary>是否有最近一次运行可以显示。</summary>
    public bool HasLastRun => LastRunSummary.Length > 0;

    /// <summary>登录方式是否会用到账号图片。</summary>
    public bool UsesImage => LoginMode is PuloniaGenshinAccountLoginMode.Automatic or PuloniaGenshinAccountLoginMode.Image;

    /// <summary>登录方式是否会用到列表文字。</summary>
    public bool UsesListText => LoginMode is PuloniaGenshinAccountLoginMode.Automatic or PuloniaGenshinAccountLoginMode.ListText;

    /// <summary>登录方式是否会用到账号和密码。</summary>
    public bool UsesPassword => LoginMode is PuloniaGenshinAccountLoginMode.Automatic or PuloniaGenshinAccountLoginMode.Password;

    /// <summary>是否已经保存过账号和密码。</summary>
    private bool HasSavedCredential => Saved?.CredentialReference is not null;

    /// <summary>账号和密码的说明：已保存过时说明留空不修改。</summary>
    public string CredentialHint => HasSavedCredential
        ? "已保存账号和密码，留空表示不修改。"
        : "只保存在这台电脑的 Windows 凭据管理器中。";

    /// <summary>改用不需要密码的登录方式后，保存时会删除已保存的账号和密码，需要提前说明。</summary>
    public bool WillDeleteCredential => HasSavedCredential && !UsesPassword;

    /// <summary>是否填写了新的登录凭据草稿。</summary>
    public bool HasCredentialDraft => LoginUsername.Length > 0 || LoginPassword.Length > 0;

    /// <summary>草稿与已保存资料是否不同；添加账号、填写了凭据草稿时都算有未保存的修改。</summary>
    public bool IsDirty => Saved is not { } saved
                           || Name.Trim() != saved.Name.Trim()
                           || NormalizedUid != saved.Uid
                           || ServerTimeZone != saved.ServerTimeZone
                           || LoginMode != saved.LoginMode
                           || ListText.Trim() != saved.ListText.Trim()
                           || ImagePath != saved.ImagePath
                           || HasCredentialDraft;

    /// <summary>规范化后的 UID：去掉首尾空白，留空为 null。</summary>
    private string? NormalizedUid => string.IsNullOrWhiteSpace(Uid) ? null : Uid.Trim();

    /// <summary>
    /// 把草稿转换为要保存的资料；凭据引用沿用已保存的值，由存储层按本次凭据草稿和登录方式重新确定。
    /// </summary>
    /// <returns>新的资料对象，不修改已保存的资料</returns>
    public PuloniaGenshinAccountProfile ToProfile() => new()
    {
        Id = Id,
        Name = Name.Trim(),
        Uid = NormalizedUid,
        ServerTimeZone = ServerTimeZone,
        LoginMode = LoginMode,
        ListText = ListText.Trim(),
        ImagePath = ImagePath,
        CredentialReference = Saved?.CredentialReference
    };

    /// <summary>
    /// 保存成功后用保存结果更新草稿基准。
    /// </summary>
    /// <param name="saved">刚保存的资料</param>
    /// <param name="keepCredentialDraft">凭据未能写入时保留密码草稿，用户可直接再次保存重试</param>
    public void MarkSaved(PuloniaGenshinAccountProfile saved, bool keepCredentialDraft)
    {
        Saved = saved;
        Name = saved.Name;
        Uid = saved.Uid ?? "";
        ListText = saved.ListText;
        if (!keepCredentialDraft)
        {
            LoginUsername = "";
            LoginPassword = "";
        }
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CredentialHint));
        OnPropertyChanged(nameof(WillDeleteCredential));
    }

    /// <summary>清空内存中的密码草稿，重新读取或放弃修改时调用。</summary>
    public void ClearCredentialDraft()
    {
        LoginUsername = "";
        LoginPassword = "";
    }
}
