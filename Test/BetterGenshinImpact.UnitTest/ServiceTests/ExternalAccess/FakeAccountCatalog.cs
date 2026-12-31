using System.Reflection;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.Services;
using BetterGenshinImpact.Service.ExternalAccess.Core;

namespace BetterGenshinImpact.UnitTest.ServiceTests.ExternalAccess;

/// <summary>只能读取账号列表的账号服务。</summary>
public class FakeAccountCatalog : DispatchProxy
{
    /// <summary>账号列表。</summary>
    private PuloniaGenshinAccountProfile[] _profiles = [];

    /// <summary>建立服务。</summary>
    /// <param name="profiles">账号列表。</param>
    internal static IPuloniaAccountService Create(params PuloniaGenshinAccountProfile[] profiles)
    {
        var service = Create<IPuloniaAccountService, FakeAccountCatalog>();
        ((FakeAccountCatalog)(object)service)._profiles = profiles;
        return service;
    }

    /// <summary>建立在这些账号中查找的服务，ID 依次为 acc_1、acc_2……</summary>
    /// <param name="accounts">名称和 UID。</param>
    internal static ExternalAccountFinder CreateFinder(params (string Name, string? Uid)[] accounts)
        => new(Create(accounts.Select((account, index) => new PuloniaGenshinAccountProfile
        {
            Id = $"acc_{index + 1}", Name = account.Name, Uid = account.Uid
        }).ToArray()));

    /// <inheritdoc />
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        => targetMethod?.Name == nameof(IPuloniaAccountService.LoadAccountsAsync)
            ? Task.FromResult(new PuloniaGenshinAccountSettings { Accounts = [.. _profiles] })
            : throw new NotSupportedException(targetMethod?.Name);
}
