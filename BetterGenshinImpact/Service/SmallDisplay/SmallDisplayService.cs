using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.SoloTask;
using BetterGenshinImpact.GameTask.SoloTask.Execution;
using BetterGenshinImpact.Infrastructure.Network;
using BetterGenshinImpact.Service.Instance;
using BetterGenshinImpact.Service.Interface;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BetterGenshinImpact.Service.SmallDisplay;

/// <summary>通过局域网配对 SD2，并在后台发送已开始执行的 BetterGI 任务。</summary>
public sealed class SmallDisplayService(
    IConfigService configService,
    InstanceVisualIdentity identity,
    SoloTaskExecutionService soloTasks,
    SoloTaskRegistry registry,
    SmallDisplayActivity activity,
    IHttpClientFactory httpClientFactory,
    ILogger<SmallDisplayService> logger) : BackgroundService
{
    /// <summary>请求串行执行，避免心跳与配对操作相互覆盖。</summary>
    private readonly SemaphoreSlim _network = new(1);

    /// <summary>当前主实例的连接配置。</summary>
    public SmallDisplayConfig Settings => configService.Get().SmallDisplayConfig;

    /// <summary>避免共享一份配置的其他 BetterGI 实例重复发送状态。</summary>
    public bool IsPrimary => identity.IsPrimary;

    /// <summary>连接文案变化时通知设置页面。</summary>
    public event Action? LinkChanged;

    /// <summary>最新连接文案。</summary>
    public string LinkText { get; private set; } = "等待连接小屏幕";

    /// <summary>用小屏幕显示的 IPv4 和配对码连接设备，并保存成功的配对。</summary>
    public async Task PairAsync(string address, string code, CancellationToken ct)
    {
        address = address.Trim();
        code = code.Trim();
        if (!IsPrimary) throw new IOException("请在 BetterGI 主窗口中连接小屏幕。");
        if (!IPAddress.TryParse(address, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork ||
            ip.ToString() != address || IPAddress.IsLoopback(ip) || ip.GetAddressBytes()[0] is 0 or >= 224)
            throw new IOException("输入小屏幕显示的 IPv4 地址。");
        await _network.WaitAsync(ct);
        try
        {
            var device = await RequestAsync(address, HttpMethod.Get, "device", null, null, ct);
            var id = Identify(device);
            var saved = Settings.Connection;
            if (saved is not null && saved.DeviceId == id && (bool?)device["paired"] == true)
            {
                // 同一台小屏幕重新获得 IP 时，先验证现有的配对凭证。
                var moved = saved with { Address = address };
                var config = configService.Get();
                var work = activity.Snapshot();
                await SendAsync(config, moved, work,
                    work is null ? null : SmallDisplayProtocol.RenderTitle(work), ct);
                Settings.Connection = moved;
            }
            else
            {
                if (code.Length != 6 || code.Any(c => c is < '0' or > '9'))
                    throw new IOException("输入小屏幕显示的六位配对码。");
                var paired = await RequestAsync(address, HttpMethod.Post, "pair", new { code }, null, ct);
                var token = (string?)paired["token"];
                if (token is null || token.Length != 32 || token.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
                    throw new IOException("小屏幕返回的配对凭证无效。");
                Settings.Connection = new SmallDisplayConnection(address, id, token);
            }
            Settings.Enabled = true;
            SetLink("已连接小屏幕");
            activity.Signal();
        }
        finally
        {
            _network.Release();
        }
    }

    /// <summary>撤销设备端配对并清理本机保存的记录。</summary>
    public async Task UnpairAsync(CancellationToken ct)
    {
        await _network.WaitAsync(ct);
        try
        {
            var connection = Settings.Connection;
            if (connection is not null)
            {
                var device = await RequestAsync(connection.Address, HttpMethod.Get, "device", null, null, ct);
                if (Identify(device) != connection.DeviceId) throw new IOException("当前 IP 对应的小屏幕已变更。");
                if ((bool?)device["paired"] == true)
                    await RequestAsync(connection.Address, HttpMethod.Post, "unpair", null, connection.Token, ct);
            }
            Settings.Enabled = false;
            Settings.Connection = null;
            SetLink("等待连接小屏幕");
            activity.Signal();
        }
        finally
        {
            _network.Release();
        }
    }

    /// <summary>注册真实独立任务事件，按变动即时发送，平时每五秒校时。</summary>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!IsPrimary) return;
        var config = configService.Get();
        SmallDisplayConnection? confirmed = null;
        SmallDisplayWork? rendered = null;
        string? bitmap = null;
        INotifyPropertyChanged[] overlayConfigs =
            [config.AutoPickConfig, config.AutoSkipConfig, config.AutoFishingConfig, config.QuickTeleportConfig];
        soloTasks.StatusChanged += OnSoloStatus;
        config.SmallDisplayConfig.PropertyChanged += OnSettingsChanged;
        foreach (var overlay in overlayConfigs) overlay.PropertyChanged += OnOverlayChanged;
        UpdateSolo(soloTasks.GetStatus());
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _network.WaitAsync(stoppingToken);
                    try
                    {
                        var connection = config.SmallDisplayConfig.Connection;
                        if (!config.SmallDisplayConfig.Enabled || connection is null)
                        {
                            confirmed = null;
                            SetLink(connection is null ? "等待连接小屏幕" : "已暂停状态发送");
                        }
                        else
                        {
                            if (connection != confirmed)
                            {
                                var device = await RequestAsync(connection.Address, HttpMethod.Get, "device", null, null, stoppingToken);
                                if (Identify(device) != connection.DeviceId) throw new IOException("当前 IP 对应的小屏幕已变更。");
                                confirmed = connection;
                            }
                            var work = activity.Snapshot();
                            if (!ReferenceEquals(work, rendered))
                            {
                                bitmap = work is null ? null : SmallDisplayProtocol.RenderTitle(work);
                                rendered = work;
                            }
                            await SendAsync(config, connection, work, bitmap, stoppingToken);
                            SetLink("已连接小屏幕");
                        }
                    }
                    finally
                    {
                        _network.Release();
                    }
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    confirmed = null;
                    if (SetLink(ex is IOException ? ex.Message : "小屏幕暂不可达，正在重试"))
                        logger.LogDebug("SD2 状态发送失败（{ErrorType}）", ex.GetType().Name);
                }
                await activity.WaitAsync(TimeSpan.FromSeconds(5), stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // 应用退出，设备会在心跳超时后回到待机。
        }
        finally
        {
            soloTasks.StatusChanged -= OnSoloStatus;
            config.SmallDisplayConfig.PropertyChanged -= OnSettingsChanged;
            foreach (var overlay in overlayConfigs) overlay.PropertyChanged -= OnOverlayChanged;
        }
    }

    /// <summary>配对状态或开关变化时不必等到下一次心跳。</summary>
    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e) => activity.Signal();

    /// <summary>五个遮罩状态按开关变化更新，无需等待下一次保活。</summary>
    private void OnOverlayChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "Enabled" or "AutoHangoutEventEnabled") activity.Signal();
    }

    /// <summary>转发独立任务状态，并以注册表的正式名称发送。</summary>
    private void OnSoloStatus(object? sender, SoloTaskStatusChangedEventArgs e) => UpdateSolo(e.Status);

    /// <summary>从已注册任务查找显示名称。</summary>
    private void UpdateSolo(SoloTaskStatusSnapshot status) =>
        activity.UpdateSolo(status, registry.TryGet(status.TaskId, out var task) ? task.DisplayName : null);

    /// <summary>比较状态后通知设置页，避免重复刷新 UI。</summary>
    private bool SetLink(string text)
    {
        if (text == LinkText) return false;
        LinkText = text;
        LinkChanged?.Invoke();
        return true;
    }

    /// <summary>确认设备使用支持动画的 SD2 固件。</summary>
    private static string Identify(JObject device)
    {
        var id = (string?)device["deviceId"];
        if (id is null || !id.StartsWith("SD2-", StringComparison.Ordinal) ||
            !((string?)device["firmware"] ?? "").StartsWith("sd2-bgi/", StringComparison.Ordinal) ||
            (int?)device["apiVersion"] != 1 || (bool?)device["supportsAnimations"] != true)
            throw new IOException("未识别到动画版 SD2，请核对小屏幕 IP 和固件。");
        return id;
    }

    /// <summary>发送正在运行的动作或待机状态，同时校准小屏幕时钟。</summary>
    private Task<JObject> SendAsync(AllConfig config, SmallDisplayConnection connection, SmallDisplayWork? work,
        string? titleBitmap, CancellationToken ct) => RequestAsync(connection.Address, HttpMethod.Put, "status",
            SmallDisplayProtocol.Build(config, work, titleBitmap, DateTimeOffset.Now), connection.Token, ct);

    /// <summary>向固定的 SD2 接口发送 JSON，并将设备错误转成中文提示。</summary>
    private async Task<JObject> RequestAsync(string address, HttpMethod method, string path, object? body,
        string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri($"http://{address}/api/v1/{path}"));
        request.Headers.ExpectContinue = false;
        request.Headers.ConnectionClose = true;
        if (body is not null)
            request.Content = new StringContent(body as string ?? JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json");
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var client = httpClientFactory.CreateClient(HttpClientNames.SmallDisplay);
        using var response = await client.SendAsync(request, ct);
        var payload = JObject.Parse(await response.Content.ReadAsStringAsync(ct));
        if (response.IsSuccessStatusCode) return payload;
        throw new IOException((string?)payload["error"] switch
        {
            "already_paired" => "小屏幕已配对，请先用原配对端或电脑 USB 解绑。",
            "invalid_code" => "配对码不匹配，请核对小屏幕当前显示的数字。",
            "try_again" => "请等两秒后再次连接。",
            "pairing_required" => "小屏幕配对已失效，请重新配对。",
            _ => $"小屏幕返回 HTTP {(int)response.StatusCode}。"
        });
    }
}
