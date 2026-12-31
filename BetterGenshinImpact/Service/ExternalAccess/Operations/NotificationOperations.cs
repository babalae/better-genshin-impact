using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Service.ExternalAccess.Core;
using BetterGenshinImpact.Service.Notification;
using BetterGenshinImpact.Service.Notification.Model;
using BetterGenshinImpact.Service.Notifier;
using BetterGenshinImpact.Service.Notifier.Interface;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.ExternalAccess.Operations;

/// <summary>指定一个通知渠道。</summary>
/// <param name="Id">渠道 ID。</param>
public sealed record NotificationChannelRequest([property: Description("渠道 ID，取自 notifications.listChannels")] string Id);

/// <summary>一个通知渠道，不含令牌和密钥。</summary>
/// <param name="Id">渠道 ID。</param>
/// <param name="Name">名称。</param>
/// <param name="Enabled">是否启用。</param>
public sealed record NotificationChannelDto(string Id, string Name, bool Enabled);

/// <summary>通知渠道的查询和测试。</summary>
public sealed class NotificationOperations : IExternalOperations
{
    /// <summary>全部渠道。</summary>
    private readonly Channel[] _channels;

    /// <summary>通知服务。</summary>
    private readonly NotificationService _service;

    /// <summary>登记全部渠道。</summary>
    public NotificationOperations(AllConfig config, NotificationService service)
    {
        _service = service;
        var settings = config.NotificationConfig;
        _channels =
        [
            Create<WebhookNotifier>("webhook", "Webhook", () => settings.WebhookEnabled),
            Create<WindowsUwpNotifier>("windows", "Windows 通知", () => settings.WindowsUwpNotificationEnabled),
            Create<FeishuNotifier>("feishu", "飞书", () => settings.FeishuNotificationEnabled),
            Create<OneBotNotifier>("onebot", "OneBot", () => settings.OneBotNotificationEnabled),
            Create<WorkWeixinNotifier>("work_weixin", "企业微信", () => settings.WorkweixinNotificationEnabled),
            Create<WebSocketNotifier>("websocket", "WebSocket", () => settings.WebSocketNotificationEnabled),
            Create<BarkNotifier>("bark", "Bark", () => settings.BarkNotificationEnabled),
            Create<EmailNotifier>("email", "邮箱", () => settings.EmailNotificationEnabled),
            Create<DingDingWebhook>("dingding", "钉钉", () => settings.DingDingwebhookNotificationEnabled),
            Create<TelegramNotifier>("telegram", "Telegram", () => settings.TelegramNotificationEnabled),
            Create<XxtuiNotifier>("xxtui", "xxtui 信息推送", () => settings.XxtuiNotificationEnabled),
            // Discord 按当前选择的方式使用不同的通知器
            new Channel("discord", "Discord", () => settings.DiscordWebhookNotificationEnabled,
                () => DiscordNotificationModes.IsBot(settings.DiscordNotificationMode)
                    ? service.TestNotifierAsync<DiscordBotNotifier>()
                    : service.TestNotifierAsync<DiscordWebhookNotifier>()),
            Create<ServerChanNotifier>("server_chan", "Server 酱", () => settings.ServerChanNotificationEnabled),
            Create<MeowNotifier>("meow", "MeoW", () => settings.MeowNotificationEnabled),
            Create<GotifyNotifier>("gotify", "Gotify", () => settings.GotifyNotificationEnabled),
            Create<QqNotifier>("qq", "QQ", () => settings.QqNotificationEnabled),
            Create<WechatClawbotNotifier>("wechat_clawbot", "微信 ClawBot", () => settings.WechatClawbotNotificationEnabled)
        ];
    }

    /// <summary>列出渠道。</summary>
    [ExternalOperation("notifications.listChannels", ExternalAccessLevel.Read, "列出通知渠道和是否启用，不包含令牌和密钥", Exposure = ExternalExposure.FirstParty)]
    public IReadOnlyList<NotificationChannelDto> List()
        => _channels.Select(channel => new NotificationChannelDto(channel.Id, channel.Name, channel.IsEnabled())).ToArray();

    /// <summary>发送测试通知。</summary>
    [ExternalOperation("notifications.test", ExternalAccessLevel.Control, "通过一个已启用的渠道发送测试通知", Exposure = ExternalExposure.FirstParty)]
    public async Task TestAsync(NotificationChannelRequest request)
    {
        var channel = _channels.FirstOrDefault(item => item.Id == request.Id) ?? throw new KeyNotFoundException($"没有通知渠道 {request.Id}。");
        if (!channel.IsEnabled())
        {
            throw new InvalidOperationException($"通知渠道“{channel.Name}”没有启用。");
        }

        var result = await channel.TestAsync().ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            throw new InvalidOperationException(result.Message);
        }
    }

    /// <summary>登记一个渠道。</summary>
    private Channel Create<T>(string id, string name, Func<bool> isEnabled) where T : INotifier
        => new(id, name, isEnabled, () => _service.TestNotifierAsync<T>());

    /// <summary>一个渠道。</summary>
    private sealed record Channel(string Id, string Name, Func<bool> IsEnabled, Func<Task<NotificationTestResult>> TestAsync);
}
