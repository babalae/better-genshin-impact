using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.Interface;

namespace BetterGenshinImpact.UnitTest.ServiceTests;

/// <summary>只在内存中保存的配置服务，界面、运行和全部账号使用同一份配置。</summary>
/// <param name="config">固定返回的配置。</param>
internal sealed class MemoryConfigService(AllConfig config) : IConfigService, IAccountConfigService
{
    /// <summary>是否保存过。</summary>
    public bool IsSaved { get; private set; }

    /// <inheritdoc />
    public AllConfig Get() => config;

    /// <inheritdoc />
    public AllConfig Runtime => config;

    /// <inheritdoc />
    public event Action? Changed { add { } remove { } }

    /// <inheritdoc />
    public void Save() => IsSaved = true;

    /// <inheritdoc />
    public void Flush()
    {
    }

    /// <inheritdoc />
    public AllConfig Read() => config;

    /// <inheritdoc />
    public string CurrentAccountId { get; init; } = "acc_1";

    /// <inheritdoc />
    public event Action? CurrentAccountChanged { add { } remove { } }

    /// <inheritdoc />
    public event Action? Saved { add { } remove { } }

    /// <inheritdoc />
    public AllConfig GetFor(string accountId) => config;

    /// <inheritdoc />
    public Task ReloadAsync() => Task.CompletedTask;

    /// <inheritdoc />
    public void SelectAccount(string accountId) => throw new NotSupportedException();

    /// <inheritdoc />
    public void EnsureAccount(string accountId) => throw new NotSupportedException();

    /// <inheritdoc />
    public IDisposable UseForRun(string? accountId = null) => throw new NotSupportedException();

    /// <inheritdoc />
    public void SetGameAccount(string? accountId) => throw new NotSupportedException();

    /// <inheritdoc />
    public void CopyAccount(string sourceId, string targetId) => throw new NotSupportedException();

    /// <inheritdoc />
    public void SetServerTimeZone(string accountId, TimeSpan utcOffset) => throw new NotSupportedException();

    /// <inheritdoc />
    public void ForgetAccount(string accountId) => throw new NotSupportedException();
}
