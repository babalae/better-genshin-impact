namespace BetterGenshinImpact.Service.ChildSession;

/// <summary>
/// Windows 只报告当前子会话 ID。只有连接前确认没有子会话，且本次 RDP
/// 建立连接后出现了会话，才将其记为当前 BetterGI 实例创建的分身。
/// </summary>
internal sealed class ChildSessionOwnership
{
    private bool _awaitingNewSession;

    public uint? OwnedSessionId { get; private set; }

    public void BeginConnection(uint? existingSessionId)
    {
        Update(existingSessionId, connected: false);
        _awaitingNewSession = existingSessionId is null;
    }

    public void CancelConnection() => _awaitingNewSession = false;

    public void Update(uint? currentSessionId, bool connected)
    {
        // RDP 断线或重连不会注销分身。仅在会话消失或被替换时清除记录。
        if (currentSessionId != OwnedSessionId)
        {
            OwnedSessionId = null;
        }

        if (_awaitingNewSession && connected && currentSessionId.HasValue)
        {
            OwnedSessionId = currentSessionId;
            _awaitingNewSession = false;
        }
    }
}
