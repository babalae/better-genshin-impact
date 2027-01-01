using BetterGenshinImpact.Helpers.Win32;
using Meziantou.Framework.Win32;

namespace BetterGenshinImpact.Core.Llm;

/// <summary>供应商的密钥，每个供应商在 Windows 凭据管理器中各存一份。每次都直接读取，桌面分身等后台进程不会用到旧的密钥。</summary>
public static class LlmApiKeyStore
{
    /// <summary>读取密钥；没有保存时为空。</summary>
    public static string Read(string providerId) => CredentialManagerHelper.ReadCredential(GetName(providerId))?.Password ?? string.Empty;

    /// <summary>保存密钥；为空时删除。</summary>
    public static void Save(LlmProvider provider, string apiKey)
    {
        apiKey = apiKey.Trim();
        if (apiKey.Length == 0)
        {
            Delete(provider.Id);
            return;
        }

        CredentialManagerHelper.SaveCredential(GetName(provider.Id), provider.Id, apiKey, "BetterGI 使用的模型密钥", CredentialPersistence.LocalMachine);
    }

    /// <summary>删除密钥。</summary>
    public static void Delete(string providerId) => CredentialManagerHelper.DeleteCredential(GetName(providerId));

    /// <summary>密钥在凭据管理器中的名称。</summary>
    private static string GetName(string providerId) => "BetterGenshinImpact_Llm_" + providerId;
}
