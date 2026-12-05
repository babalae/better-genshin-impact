using System;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using BetterGenshinImpact.Service.Notification.Model;
using BetterGenshinImpact.Service.Notifier.Exception;
using BetterGenshinImpact.Service.Notifier.Interface;

namespace BetterGenshinImpact.Service.Notifier;

/// <summary>
/// ServerChan通知器
/// </summary>
public class ServerChanNotifier : INotifier
{
    /// <summary>
    /// ServerChan Max SendKey 格式匹配规则（严格区分大小写）
    /// </summary>
    private static readonly Regex MaxSendKeyRegex = new(@"^scx-([1-9][0-9]{0,19})-(.+)\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// ServerChan3 (sctp) SendKey 格式匹配规则（严格区分大小写）
    /// </summary>
    private static readonly Regex Sc3SendKeyRegex = new(@"^sctp([0-9]+)t", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public string Name { get; set; } = "ServerChan";

    private readonly HttpClient _httpClient;
    private readonly string _sendKey;


    public ServerChanNotifier(HttpClient httpClient, string sendKey)
    {
        _httpClient = httpClient;
        _sendKey = sendKey;
    }

    public async Task SendAsync(BaseNotificationData content)
    {
        var sendKey = _sendKey?.Trim();
        if (string.IsNullOrEmpty(sendKey))
        {
            throw new NotifierException("ServerChan SendKey为空");
        }

        try
        {
            // 获取正确的API URL
            string apiUrl = GetServerChanApiUrl(sendKey);

            // 生成通知标题和内容
            string title = $"BetterGI·更好的原神";
            string desp = GenerateDescription(content);

            // 准备表单数据
            var postData = $"title={Uri.EscapeDataString(title)}&desp={Uri.EscapeDataString(desp)}";

            // 创建请求
            using var request = new HttpRequestMessage(HttpMethod.Post, apiUrl);
            request.Content = new StringContent(postData, Encoding.UTF8, "application/x-www-form-urlencoded");

            // 发送请求
            using var response = await _httpClient.SendAsync(request);

            // 检查响应状态
            if (!response.IsSuccessStatusCode)
            {
                throw new NotifierException($"ServerChan调用失败，状态码: {response.StatusCode}");
            }
        }
        catch (NotifierException)
        {
            throw;
        }
        catch (System.Exception ex)
        {
            var safeMessage = ex.Message.Replace(sendKey, "***", StringComparison.Ordinal);
            throw new NotifierException($"Error sending ServerChan message: {safeMessage}");
        }
    }

    /// <summary>
    /// 根据sendKey格式获取正确的API URL
    /// </summary>
    internal static string GetServerChanApiUrl(string key)
    {
        var sendKey = key?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(sendKey))
        {
            throw new ArgumentException("ServerChan SendKey为空");
        }

        // 判断 sendKey 是否为 ServerChan Max (scx-) 格式并提取 UID（严格区分大小写）
        if (sendKey.StartsWith("scx-", StringComparison.Ordinal))
        {
            var match = MaxSendKeyRegex.Match(sendKey);
            if (match.Success)
            {
                var uid = match.Groups[1].Value;
                return $"https://{uid}.max.ft07.com/{sendKey}.send";
            }

            throw new ArgumentException("Invalid key format for scx-.");
        }

        // 判断sendkey是否以"sctp"开头并提取数字部分
        if (sendKey.StartsWith("sctp", StringComparison.Ordinal))
        {
            var match = Sc3SendKeyRegex.Match(sendKey);
            if (match.Success)
            {
                var num = match.Groups[1].Value;
                return $"https://{num}.push.ft07.com/send/{sendKey}.send";
            }

            throw new ArgumentException("Invalid key format for sctp.");
        }

        return $"https://sctapi.ftqq.com/{sendKey}.send";
    }

    /// <summary>
    /// 生成通知描述内容
    /// </summary>
    private string GenerateDescription(BaseNotificationData data)
    {
        var sb = new StringBuilder();

        // 添加事件时间
        sb.AppendLine($"**时间**: {data.Timestamp.ToString("yyyy-MM-dd HH:mm:ss")}");

        // 添加事件消息
        if (!string.IsNullOrEmpty(data.Message))
        {
            sb.AppendLine();
            sb.AppendLine($"**消息**: {data.Message}");
        }

        return sb.ToString();
    }
}