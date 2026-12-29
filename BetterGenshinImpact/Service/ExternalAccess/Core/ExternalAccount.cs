namespace BetterGenshinImpact.Service.ExternalAccess.Core;

/// <summary>
/// 操作针对的账号。操作方法声明这个类型的参数后，调用方可以用 <c>account</c> 参数指定账号，
/// 由 <see cref="ExternalOperationDispatcher"/> 找到后传入，操作本身不需要处理名称、UID 和省略的情况。
/// </summary>
/// <param name="Id">账号 ID。</param>
public sealed record ExternalAccount(string Id);
