using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Web.WebView2.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BetterGenshinImpact.Helpers.Ui;
using BetterGenshinImpact.View.Controls.Webview;
using Wpf.Ui.Violeta.Controls;

namespace BetterGenshinImpact.GameTask.LogParse.Bridge;

/// <summary>
/// 内置米游社登录窗：
/// 1. 足够宽度完整展示页面 + 页面加载后自动触发弹出登录框，点开就能直接登；
/// 2. 通过 CoreWebView2.CookieManager 直接提取包含 HttpOnly 字段（cookie_token_v2 / ltoken_v2）在内的完整 Cookie。
/// </summary>
public sealed class MiyousheLoginDialog : Window
{
    private const string MiyousheHomeUrl = "https://www.miyoushe.com/ys/";
    private const string PassportLoginUrl = "https://user.mihoyo.com/#/login/captcha";

    private readonly WebpagePanel _webPanel;
    private readonly TextBlock _statusText;
    private readonly Button _extractBtn;
    private readonly Button _passportBtn;
    private bool _autoTriggerAttempted;
    // 异步探测在窗口关闭或切换通行证页面后失效。
    private bool _closed;
    private bool _passportSelected;

    public string? ExtractedCookie { get; private set; }

    public MiyousheLoginDialog()
    {
        Title = "一键登录米游社（自动提取完整 Cookie）";
        Width = 1240;
        Height = 760;
        MinWidth = 960;
        MinHeight = 620;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var rootGrid = new Grid();
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var toolbarBorder = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(0x1E, 0x24, 0x33)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x33, 0x3D, 0x52)),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(14, 9, 14, 9)
        };

        var toolbar = new DockPanel { LastChildFill = true };

        _extractBtn = new Button
        {
            Content = "我已登录，一键提取完整 Cookie",
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(8, 0, 0, 0),
            Background = new SolidColorBrush(Color.FromRgb(0x25, 0x63, 0xEB)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            IsEnabled = false
        };
        _extractBtn.Click += OnExtractClick;
        DockPanel.SetDock(_extractBtn, Dock.Right);

        _passportBtn = new Button
        {
            Content = "切换通行证登录页",
            Padding = new Thickness(10, 6, 10, 6),
            Margin = new Thickness(8, 0, 0, 0),
            Background = new SolidColorBrush(Color.FromRgb(0x33, 0x41, 0x55)),
            Foreground = Brushes.White,
            BorderThickness = new Thickness(0),
            IsEnabled = false
        };
        _passportBtn.Click += OnPassportClick;
        DockPanel.SetDock(_passportBtn, Dock.Right);

        _statusText = new TextBlock
        {
            Text = "正在打开米游社并自动弹出登录框... 登录完成后点击右侧蓝色按钮即可自动提取（含 HttpOnly）",
            Foreground = new SolidColorBrush(Color.FromRgb(0xF1, 0xF5, 0xF9)),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis
        };

        toolbar.Children.Add(_extractBtn);
        toolbar.Children.Add(_passportBtn);
        toolbar.Children.Add(_statusText);
        toolbarBorder.Child = toolbar;
        Grid.SetRow(toolbarBorder, 0);

        _webPanel = new WebpagePanel();
        _webPanel.OnWebViewInitializedAction = () =>
        {
            if (_closed) return;
            _extractBtn.IsEnabled = true;
            _passportBtn.IsEnabled = true;
        };
        _webPanel.OnNavigationCompletedAction = args =>
        {
            if (!_closed && !_passportSelected && args.IsSuccess && !_autoTriggerAttempted)
            {
                _autoTriggerAttempted = true;
                _ = TryAutoOpenLoginPopupAsync();
            }
        };
        Grid.SetRow(_webPanel, 1);

        rootGrid.Children.Add(toolbarBorder);
        rootGrid.Children.Add(_webPanel);
        Content = rootGrid;

        _webPanel.NavigateToUri(new Uri(MiyousheHomeUrl));
    }

    // 提取和通行证切换在当前窗口的 UI 线程处理。
    private async void OnExtractClick(object sender, RoutedEventArgs e) => await ExtractCookiesAsync();

    private void OnPassportClick(object sender, RoutedEventArgs e)
    {
        _passportSelected = true;
        _statusText.Text = "已切换至米哈游通行证登录页，登录完成后点击右侧按钮提取 Cookie";
        _webPanel.NavigateToUri(new Uri(PassportLoginUrl));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        WindowHelper.TryApplySystemBackdrop(this);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _extractBtn.Click -= OnExtractClick;
        _passportBtn.Click -= OnPassportClick;
        _webPanel.OnWebViewInitializedAction = null;
        _webPanel.OnNavigationCompletedAction = null;
        _webPanel.Dispose();
        base.OnClosed(e);
    }

    /// <summary>
    /// 页面加载完成后检测是否已登录；若未登录则自动点击米游社右上角头像直接弹出登录框。
    /// </summary>
    private async Task TryAutoOpenLoginPopupAsync()
    {
        try
        {
            await Task.Delay(900);
            if (_closed || _passportSelected) return;
            var core = _webPanel.WebView?.CoreWebView2;
            if (core == null) return;

            var existing = await CollectCookiesAsync(core);
            if (_closed || _passportSelected) return;
            if (IsCompleteAuth(existing))
            {
                _statusText.Text = "检测到已有登录信息，可点击右侧按钮提取 Cookie";
                return;
            }

            // 自动寻找并点击米游社顶部登录入口/未登录头像，直接弹出登录窗
            const string js = """
                (function() {
                    const selectors = [
                        '.header__avatarwrp',
                        '.header__avatar',
                        '.mhy-account-flow-login-btn',
                        '[class*="header"] [class*="avatar"]',
                        '[class*="login"] button'
                    ];
                    for (const sel of selectors) {
                        const el = document.querySelector(sel);
                        if (el) { el.click(); return 'clicked:' + sel; }
                    }
                    return 'not_found';
                })();
                """;

            string clicked = await core.ExecuteScriptAsync(js);
            if (!_closed && !_passportSelected)
                _statusText.Text = clicked.Contains("clicked:", StringComparison.Ordinal)
                    ? "已点击登录入口，请完成登录后点击右侧蓝色按钮提取"
                    : "请点击网页右上角登录，或切换通行证登录页";
        }
        catch
        {
            // 忽略后台探测异常
        }
    }

    // 优先保留当前登录页返回的值，避免被其他域的同名旧 Cookie 覆盖。
    private async Task<Dictionary<string, string>> CollectCookiesAsync(CoreWebView2 core)
    {
        var domains = new List<Dictionary<string, string>>();
        string[] urls = _passportSelected
            ? ["https://user.mihoyo.com", "https://api-takumi.mihoyo.com", "https://www.miyoushe.com"]
            : ["https://www.miyoushe.com", "https://api-takumi.mihoyo.com", "https://user.mihoyo.com"];
        foreach (var url in urls)
        {
            if (_closed) break;
            var cookies = await core.CookieManager.GetCookiesAsync(url);
            if (_closed) break;
            var domain = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var cookie in cookies)
                if (!string.IsNullOrEmpty(cookie.Name) && !string.IsNullOrEmpty(cookie.Value))
                    domain.TryAdd(cookie.Name, cookie.Value);
            domains.Add(domain);
        }
        return SelectAccountCookies(domains);
    }

    // 以当前登录页的账号为准，不把其他域的旧账号令牌拼入同一个请求。
    internal static Dictionary<string, string> SelectAccountCookies(List<Dictionary<string, string>> domains)
    {
        string? account = null;
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var domain in domains)
        {
            if (!domain.TryGetValue("account_id_v2", out string? id) && !domain.TryGetValue("account_id", out id))
                continue;
            account ??= id;
            if (id == account)
                foreach (var field in domain) result.TryAdd(field.Key, field.Value);
        }
        return result;
    }

    private static bool IsCompleteAuth(Dictionary<string, string> map)
    {
        bool hasCookieToken = map.ContainsKey("cookie_token_v2") || map.ContainsKey("cookie_token");
        bool hasLtoken = map.ContainsKey("ltoken_v2") || map.ContainsKey("ltoken");
        bool hasAccountId = map.ContainsKey("account_id_v2") || map.ContainsKey("account_id");
        return hasAccountId && (hasCookieToken || hasLtoken);
    }

    private async Task ExtractCookiesAsync()
    {
        if (_closed || Dispatcher.HasShutdownStarted) return;
        try
        {
            var core = _webPanel.WebView?.CoreWebView2;
            if (core == null)
            {
                Toast.Warning("WebView2 尚未初始化完成，请稍候重试");
                return;
            }
            _extractBtn.IsEnabled = false;
            _statusText.Text = "正在提取米游社 Cookie（包含 HttpOnly 鉴权字段）...";
            var map = await CollectCookiesAsync(core);
            if (_closed) return;
            if (!IsCompleteAuth(map))
            {
                _statusText.Text = "尚未检测到完整的登录 Token，请确认已在页面完成登录（可尝试刷新页面后重试）";
                Toast.Warning("未检测到完整的米游社登录 Cookie，请先完成登录");
                _extractBtn.IsEnabled = true;
                return;
            }

            ExtractedCookie = string.Join("; ", map.Select(kv => $"{kv.Key}={kv.Value}"));
            DialogResult = true;
        }
        catch (Exception ex)
        {
            if (_closed) return;
            _statusText.Text = $"提取 Cookie 失败：{ex.Message}";
            Toast.Error($"提取 Cookie 失败：{ex.Message}");
            _extractBtn.IsEnabled = true;
        }
    }
}
