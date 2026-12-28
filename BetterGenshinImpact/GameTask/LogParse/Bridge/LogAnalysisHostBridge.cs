using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.LogParse.Core;
using BetterGenshinImpact.View.Controls.Webview;
using Microsoft.Extensions.Logging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Win32;
using Wpf.Ui.Violeta.Controls;

namespace BetterGenshinImpact.GameTask.LogParse.Bridge;

/// <summary>
/// 日志分析看板 WebView2 双向通信桥：
/// 通过虚拟主机托管本地零构建前端，用 WebMessage 异步推送紧凑 JSON 数据。
/// </summary>
public sealed class LogAnalysisHostBridge
{
    public const string VirtualHostName = "logparse.bgi.local";

    private static readonly JsonSerializerOptions CamelJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly WebpageWindow _window;
    private readonly string _logFolder;
    private readonly string _selectedGroupName;
    private readonly OtherConfig.Miyoushe _miyousheConfig;
    private readonly ILogger _logger;

    // WebView 消息可在前一个异步请求完成前再次到达，按接收顺序处理。
    private readonly SemaphoreSlim _messageGate = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private CoreWebView2? _core;
    private const string DashboardUrl = "https://" + VirtualHostName + "/dashboard.html";
    // 前端按版本忽略已被新筛选条件取代的响应。
    private int _requestVersion;
    private bool _closed;
    private readonly LogParseConfig _config;
    private readonly LogParseConfig.ScriptGroupLogParseConfig _prefs;
    private GameInfo? _gameInfo;

    public LogAnalysisHostBridge(
        WebpageWindow window,
        string logFolder,
        string selectedGroupName,
        OtherConfig.Miyoushe miyousheConfig,
        ILogger logger)
    {
        _window = window;
        _logFolder = logFolder;
        _selectedGroupName = selectedGroupName;
        _miyousheConfig = miyousheConfig;
        _logger = logger;

        _config = LogParse.LoadConfig();
        if (_miyousheConfig.LogSyncCookie && !string.IsNullOrEmpty(_miyousheConfig.Cookie))
        {
            _config.Cookie = _miyousheConfig.Cookie;
        }

        if (!string.IsNullOrEmpty(_config.Cookie))
        {
            _config.CookieDictionary.TryGetValue(LogParseConfig.AccountKey(_config.Cookie), out _gameInfo);
        }

        if (!_config.ScriptGroupLogDictionary.TryGetValue(_selectedGroupName, out var existing) || existing == null)
        {
            existing = new LogParseConfig.ScriptGroupLogParseConfig();
            _config.ScriptGroupLogDictionary[_selectedGroupName] = existing;
        }

        _prefs = existing;
    }

    public void AttachAndNavigate()
    {
        if (_window.Panel == null)
        {
            return;
        }

        _window.Closed += OnClosed;
        _window.Panel.OnWebViewInitializedAction = () =>
        {
            var core = _window.WebView.CoreWebView2;
            if (_closed || core == null)
            {
                return;
            }

            core.SetVirtualHostNameToFolderMapping(
                VirtualHostName,
                LogParse.AssetsDirectory,
                CoreWebView2HostResourceAccessKind.Deny);

            _core = core;
            core.WebMessageReceived += OnWebMessageReceived;
        };

        _window.NavigateToUri(new Uri(DashboardUrl));
    }

    // WebpageWindow 在 Closed 事件前释放控件；处理已经断开的 COM 对象。
    private void OnClosed(object? sender, EventArgs args)
    {
        _closed = true;
        _window.Closed -= OnClosed;
        _lifetime.Cancel();
        _lifetime.Dispose();
        if (_window.Panel is { } panel) panel.OnWebViewInitializedAction = null;
        try
        {
            if (_core != null) _core.WebMessageReceived -= OnWebMessageReceived;
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException) { }
        _core = null;
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!_closed && e.Source == DashboardUrl) _ = HandleMessageSafeAsync(e.WebMessageAsJson, _lifetime.Token);
    }

    private async Task HandleMessageSafeAsync(string rawJson, CancellationToken token)
    {
        bool entered = false;
        try
        {
            await _messageGate.WaitAsync(token);
            entered = true;
            token.ThrowIfCancellationRequested();
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            string type = root.TryGetProperty("type", out var typeProp) ? typeProp.GetString() ?? "" : "";

            _requestVersion = root.TryGetProperty("version", out var version) ? version.GetInt32() : 0;
            switch (type)
            {
                case "ready":
                case "query":
                    ApplyPrefsFromMessage(root);
                    await QueryAndSendPayloadAsync();
                    break;

                case "syncMiyoushe":
                    ApplyPrefsFromMessage(root);
                    await SyncMiyousheAsync();
                    break;

                case "openMiyousheLogin":
                    await OpenMiyousheLoginAsync();
                    break;

                case "saveCookie":
                    if (root.TryGetProperty("cookie", out var cookieProp))
                    {
                        SaveCookie(cookieProp.GetString() ?? string.Empty);
                        await SyncMiyousheAsync();
                    }
                    break;

                case "getErrorContext":
                    string fileDate = root.TryGetProperty("fileDate", out var fd) ? fd.GetString() ?? "" : "";
                    int lineNo = root.TryGetProperty("lineNumber", out var ln) ? ln.GetInt32() : 0;
                    string? fileName = root.TryGetProperty("fileName", out var fn) ? fn.GetString() : null;
                    await SendErrorContextAsync(fileDate, fileName, lineNo);
                    break;

                case "exportReport":
                    string format = root.TryGetProperty("format", out var fmt) ? fmt.GetString() ?? "markdown" : "markdown";
                    string content = root.TryGetProperty("content", out var cnt) ? cnt.GetString() ?? "" : "";
                    await ExportReportAsync(format, content);
                    break;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "日志看板消息处理异常");
            PostMessage(new { type = "queryError", version = _requestVersion });
            PostMessage(new { type = "toast", level = "error", message = $"操作失败：{ex.Message}" });
        }
        finally
        {
            if (entered) _messageGate.Release();
        }
    }

    private void ApplyPrefsFromMessage(JsonElement root)
    {
        if (!root.TryGetProperty("prefs", out var p) || p.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (p.TryGetProperty("rangeValue", out var rv) && rv.GetString() is { } rvStr) _prefs.RangeValue = rvStr;
        if (p.TryGetProperty("dayRangeValue", out var dv) && dv.GetString() is { } dvStr) _prefs.DayRangeValue = dvStr;
        if (p.TryGetProperty("hoeingStatsSwitch", out var hs)) _prefs.HoeingStatsSwitch = hs.GetBoolean();
        if (p.TryGetProperty("faultStatsSwitch", out var fs)) _prefs.FaultStatsSwitch = fs.GetBoolean();
        if (p.TryGetProperty("mergerStatsSwitch", out var ms)) _prefs.MergerStatsSwitch = ms.GetBoolean();
        if (p.TryGetProperty("hoeingDelay", out var hd) && hd.GetString() is { } hdStr) _prefs.HoeingDelay = hdStr;

        LogParse.UpdateConfig(c => c.ScriptGroupLogDictionary[_selectedGroupName] = _prefs);
    }

    private async Task QueryAndSendPayloadAsync()
    {
        var sw = Stopwatch.StartNew();
        var allFiles = LogParse.GetLogFiles(_logFolder);
        var targetFiles = allFiles;

        var firstDay = LogParse.FirstGameDay(_prefs.DayRangeValue, DateTime.Now);
        if (firstDay.HasValue)
        {
            string cutoff = firstDay.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            targetFiles = allFiles.Where(f => string.CompareOrdinal(f.Date, cutoff) >= 0).ToList();
        }

        var token = _lifetime.Token;
        var groups = await LogParse.ParseFileAsync(targetFiles, cancellationToken: token);
        token.ThrowIfCancellationRequested();
        sw.Stop();

        var payload = await Task.Run(() => LogParse.BuildDashboardPayload(
            groups,
            _prefs.HoeingStatsSwitch ? _gameInfo : null,
            _prefs,
            _selectedGroupName,
            targetFiles.Count,
            sw.Elapsed.TotalMilliseconds, firstDay), token);

        PostMessage(new
        {
            type = "data", version = _requestVersion,
            payload,
            hasCookie = !string.IsNullOrWhiteSpace(_config.Cookie)
        });
    }

    private async Task SyncMiyousheAsync()
    {
        if (string.IsNullOrWhiteSpace(_config.Cookie))
        {
            PostMessage(new { type = "toast", level = "warn", message = "尚未配置米游社 Cookie，请点击「一键登录米游社」获取" });
            await QueryAndSendPayloadAsync();
            return;
        }

        PostMessage(new { type = "syncState", syncing = true, message = "正在从米游社增量同步旅行札记..." });
        try
        {
            string cookie = _config.Cookie;
            var token = _lifetime.Token;
            var latestGameInfo = await TravelsDiaryDetailManager.UpdateTravelsDiaryDetailManager(cookie, token);
            token.ThrowIfCancellationRequested();
            string accountKey = LogParseConfig.AccountKey(cookie);
            LogParse.UpdateConfig(c => c.CookieDictionary[accountKey] = latestGameInfo);
            _config.CookieDictionary[accountKey] = latestGameInfo;
            _gameInfo = latestGameInfo;

            PostMessage(new { type = "syncState", syncing = false, message = $"同步成功：{latestGameInfo.Nickname} ({latestGameInfo.GameUid})" });
        }
        catch (OperationCanceledException) when (_closed) { return; }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "日志看板同步米游社数据失败");
            PostMessage(new { type = "syncState", syncing = false, failed = true, message = $"同步失败：{ex.Message}" });
        }
        if (!_closed) await QueryAndSendPayloadAsync();
    }

    private async Task OpenMiyousheLoginAsync()
    {
        string? extractedCookie = null;
        await _window.Dispatcher.InvokeAsync(() =>
        {
            if (_closed) return;
            var dialog = new MiyousheLoginDialog
            {
                Owner = _window
            };
            if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.ExtractedCookie))
            {
                extractedCookie = dialog.ExtractedCookie;
            }
        });

        if (!_closed && !string.IsNullOrWhiteSpace(extractedCookie))
        {
            SaveCookie(extractedCookie);

            PostMessage(new { type = "toast", level = "success", message = "已自动提取完整米游社 Cookie（含 HttpOnly），正在同步数据..." });
            await SyncMiyousheAsync();
        }
        else if (!_closed)
        {
            await QueryAndSendPayloadAsync();
        }
    }

    private void SaveCookie(string cookie)
    {
        if (cookie.Any(char.IsControl)) throw new ArgumentException("Cookie 含有无效控制字符");
        string candidate = cookie.Trim();
        // 先持久化候选账号。写入失败时继续使用原账号和角色。
        LogParse.UpdateConfig(c =>
        {
            c.Cookie = candidate;
            if (!c.ScriptGroupLogDictionary.TryGetValue(_selectedGroupName, out var settings) || settings == null)
                c.ScriptGroupLogDictionary[_selectedGroupName] = settings = new();
            settings.HoeingStatsSwitch = true;
        });
        _config.Cookie = candidate;
        _config.CookieDictionary.TryGetValue(LogParseConfig.AccountKey(candidate), out _gameInfo);
        _prefs.HoeingStatsSwitch = true;
        if (_miyousheConfig.LogSyncCookie && candidate.Length > 0)
            _miyousheConfig.Cookie = candidate;
    }

    private async Task SendErrorContextAsync(string fileDate, string? fileName, int lineNumber)
    {
        var token = _lifetime.Token;
        var lines = await Task.Run(() => LogIndexStore.ReadLogContext(_logFolder, fileDate, lineNumber, 18, fileName, token), token);
        PostMessage(new
        {
            type = "errorContext", fileDate, fileName, targetLine = lineNumber,
            lines = lines.Select(x => new { lineNumber = x.LineNumber, text = x.Text }).ToList()
        });
    }

    private async Task ExportReportAsync(string format, string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return;
        }

        await _window.Dispatcher.InvokeAsync(() =>
        {
            if (_closed) return;
            if (format == "clipboard")
            {
                Clipboard.SetText(content);
                PostMessage(new { type = "toast", level = "success", message = "战报已复制到剪贴板！" });
                return;
            }

            string ext = format == "csv" ? "csv" : format == "json" ? "json" : "md";
            var dlg = new SaveFileDialog
            {
                Title = "导出 BetterGI 日志分析战报",
                FileName = $"BetterGI_Report_{DateTime.Now:yyyyMMdd_HHmmss}.{ext}",
                Filter = format switch
                {
                    "csv" => "CSV 表格 (*.csv)|*.csv",
                    "json" => "JSON 数据 (*.json)|*.json",
                    _ => "Markdown 文档 (*.md)|*.md"
                }
            };

            if (dlg.ShowDialog(_window) == true)
            {
                File.WriteAllText(dlg.FileName, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
                PostMessage(new { type = "toast", level = "success", message = $"已导出至：{dlg.FileName}" });
            }
        });
    }

    private void PostMessage(object message)
    {
        if (_closed || _window.Dispatcher.HasShutdownStarted) return;
        try
        {
            if (_core?.Source == DashboardUrl)
                _core.PostWebMessageAsJson(JsonSerializer.Serialize(message, CamelJsonOptions));
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException)
        {
            // 网页进程可能已经退出。
        }
    }
}
