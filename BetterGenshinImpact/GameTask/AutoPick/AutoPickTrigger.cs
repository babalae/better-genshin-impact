using BetterGenshinImpact.Core.Input;
using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Recognition;
using BetterGenshinImpact.Core.Script.Dependence.Model.TimerConfig;
using BetterGenshinImpact.GameTask.AutoPick.Assets;
using BetterGenshinImpact.GameTask.I18n;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.View.Windows;
using Microsoft.Extensions.Logging;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Runtime;
// Newtonsoft.Json 与 System.Text.Json 都有 JsonSerializer，只引入需要的 JsonConvert
using JsonConvert = Newtonsoft.Json.JsonConvert;

namespace BetterGenshinImpact.GameTask.AutoPick;

public partial class AutoPickTrigger : ITaskTrigger
{
    private readonly ILogger<AutoPickTrigger> _logger = App.GetLogger<AutoPickTrigger>();

    public string Name => "自动拾取";
    public bool IsEnabledByConfig => _config.AutoPickConfig.Enabled;
    public int Priority => 30;
    public bool IsExclusive => false;

    /// <summary>
    /// 本次截图会话绑定的运行环境，素材缩放比例取自它的画面信息
    /// </summary>
    private readonly GameRuntime _runtime;

    /// <summary>
    /// 配置根，由创建方传入
    /// </summary>
    private readonly AllConfig _config;

    private AutoPickAssets _autoPickAssets = null!;

    /// <summary>
    /// 黑名单模式的不拾取列表
    /// </summary>
    private HashSet<string> _blackList = [];

    /// <summary>
    /// 黑名单模式的不拾取列表(模糊匹配)
    /// </summary>
    private List<string> _fuzzyBlackList = [];

    /// <summary>
    /// 黑名单模式的拾取列表
    /// </summary>
    private HashSet<string> _whiteList = [];

    /// <summary>
    /// 白名单模式最终需要拾取的列表
    /// </summary>
    private HashSet<string> _whitelistModeFinalPickList = [];

    /// <summary>
    /// 白名单模式的不拾取列表，OCR 原文命中时不做模糊匹配
    /// </summary>
    private HashSet<string> _whitelistModeDoNotPickList = [];

    /// <summary>
    /// 白名单模式的 OCR 单字模糊匹配器，只包含准确名称在最终拾取列表中的规则
    /// </summary>
    private AutoPickFuzzyMatcher _whitelistFuzzyMatcher = AutoPickFuzzyMatcher.Empty;

    private RecognitionObject _pickRo = null!;

    /// <summary>
    /// 脚本传入的外部配置，只在本次启用期间有效
    /// </summary>
    private AutoPickExternalConfig? _externalConfig;

    /// <summary>
    /// 名单文件版本号。界面修改名单文件后递增，触发器下一次拾取时重读
    /// </summary>
    private static int _listVersion;

    /// <summary>
    /// 当前名单对应的缓存键，键不变就不重读文件
    /// </summary>
    private (AutoPickMode Mode, bool BlacklistModePickEnabled, bool WhitelistModeDoNotPickEnabled, int Version, string AccountDirectory, string GameLanguage)? _loadedListKey;

    /// <summary>
    /// 创建自动拾取触发器
    /// </summary>
    /// <param name="runtime">本次截图会话绑定的运行环境</param>
    /// <param name="config">配置根</param>
    public AutoPickTrigger(GameRuntime runtime, AllConfig config)
    {
        _runtime = runtime;
        _config = config;
    }

    /// <summary>
    /// 名单文件被界面修改后调用，下一次拾取时重读
    /// </summary>
    public static void ReloadLists()
    {
        Interlocked.Increment(ref _listVersion);
    }

    public void OnEnabled(object? options)
    {
        _externalConfig = options as AutoPickExternalConfig;
        _lastText = string.Empty;
        _prevClickFrameIndex = -1;
        _scrollPickState.Reset();
    }

    public void OnDisabled()
    {
        _externalConfig = null;
    }

    /// <summary>
    /// 拾取模式、名单开关、名单文件或所属账号变化时重读名单，否则直接使用缓存
    /// </summary>
    internal void EnsureLists(AutoPickConfig config)
    {
        var gameLanguage = GameTextService.Instance.GetEffectiveLanguage(_config.OtherConfig.GameCultureInfoName);
        var key = (config.Mode, config.BlacklistModePickEnabled, config.WhitelistModeDoNotPickEnabled, Volatile.Read(ref _listVersion),
            _config.Account.DirectoryPath, gameLanguage);
        if (_loadedListKey == key)
        {
            return;
        }

        // 读取失败时也记下这个键，同一份配置只提示一次
        _loadedListKey = key;
        LoadLists(config, gameLanguage);
    }

    private void LoadLists(AutoPickConfig config, string gameLanguage)
    {
        var blackList = new HashSet<string>();
        var fuzzyBlackList = new List<string>();
        var whiteList = new HashSet<string>();
        var whitelistModeFinalPickList = new HashSet<string>();
        var whitelistModeDoNotPickList = new HashSet<string>();
        var whitelistFuzzyMatcher = AutoPickFuzzyMatcher.Empty;
        var useLocalizedOverlay = !string.IsNullOrWhiteSpace(gameLanguage)
            && !string.Equals(gameLanguage, GameTextService.BaseLanguage, StringComparison.OrdinalIgnoreCase);

        if (config.Mode == AutoPickMode.Blacklist)
        {
            blackList = ReadJson(@"Assets\Config\Pick\default_pick_black_lists.json");
            if (useLocalizedOverlay)
            {
                blackList.UnionWith(ReadJson($@"GameTask\I18n\Pick\{gameLanguage}.black.json"));
            }
            blackList.UnionWith(ReadText(_config.Account.GetListPath("pick_black_lists.txt")));
            fuzzyBlackList = ReadTextList(_config.Account.GetListPath("pick_fuzzy_black_lists.txt"));

            if (config.BlacklistModePickEnabled)
            {
                whiteList = ReadText(_config.Account.GetListPath("pick_white_lists.txt"));
            }
        }
        else
        {
            whitelistModeFinalPickList = ReadJson(@"Assets\Config\Pick\default_pick_white_lists.json");
            if (useLocalizedOverlay)
            {
                whitelistModeFinalPickList.UnionWith(ReadJson($@"GameTask\I18n\Pick\{gameLanguage}.white.json"));
            }
            whitelistModeFinalPickList.UnionWith(ReadText(_config.Account.GetListPath("pick_whitelist_mode_pick_lists.txt")));
            if (config.WhitelistModeDoNotPickEnabled)
            {
                whitelistModeDoNotPickList = ReadText(_config.Account.GetListPath("pick_whitelist_mode_do_not_pick_lists.txt"));
                whitelistModeFinalPickList.ExceptWith(whitelistModeDoNotPickList);
            }

            // 模糊匹配规则必须在最终拾取列表确定后读取，用它过滤规则
            var fuzzyPaths = useLocalizedOverlay
                ? new[]
                {
                    @"Assets\Config\Pick\default_pick_fuzzy_white_lists.json",
                    $@"GameTask\I18n\Pick\{gameLanguage}.fuzzy_white.json"
                }
                : new[] { @"Assets\Config\Pick\default_pick_fuzzy_white_lists.json" };
            whitelistFuzzyMatcher = ReadFuzzyRules(fuzzyPaths, whitelistModeFinalPickList);
        }

        // 使用完整的新集合替换旧集合，防止关闭规则或切换模式后残留旧数据。
        _blackList = blackList;
        _fuzzyBlackList = fuzzyBlackList;
        _whiteList = whiteList;
        _whitelistModeFinalPickList = whitelistModeFinalPickList;
        _whitelistModeDoNotPickList = whitelistModeDoNotPickList;
        _whitelistFuzzyMatcher = whitelistFuzzyMatcher;
    }

    /// <summary>
    /// 读取白名单模式的模糊匹配规则（内部配置，键为匹配模式，值为准确名称），文件不存在时视为没有规则。
    /// 不合法的规则跳过并记录警告；准确名称不在最终拾取列表中的规则直接丢弃，使不拾取规则同样约束模糊匹配。
    /// </summary>
    /// <param name="jsonFilePaths">规则文件的相对路径列表</param>
    /// <param name="finalPickList">白名单模式最终拾取列表</param>
    private AutoPickFuzzyMatcher ReadFuzzyRules(IEnumerable<string> jsonFilePaths, HashSet<string> finalPickList)
    {
        try
        {
            var ruleMaps = new List<IReadOnlyDictionary<string, string?>>();
            foreach (var jsonFilePath in jsonFilePaths)
            {
                var json = Global.ReadAllTextIfExist(jsonFilePath);
                if (string.IsNullOrEmpty(json))
                {
                    continue;
                }

                // 新增的内部配置，按项目约定使用 Newtonsoft.Json
                var ruleMap = JsonConvert.DeserializeObject<Dictionary<string, string?>>(json);
                if (ruleMap is { Count: > 0 })
                {
                    ruleMaps.Add(ruleMap);
                }
            }

            return BuildFuzzyMatcher(ruleMaps, finalPickList, _logger);
        }
        catch (Exception e)
        {
            _logger.LogError(e, "读取拾取名单配置失败");
            ShowListReadError();
        }

        return AutoPickFuzzyMatcher.Empty;
    }

    /// <summary>
    /// 按顺序合并多个模糊匹配规则表（后加载的本地化规则在过滤前覆盖同模式的基础规则），
    /// 再按最终拾取列表过滤，确保被排除的本地化规则不会回退命中基础简体规则。
    /// </summary>
    internal static AutoPickFuzzyMatcher BuildFuzzyMatcher(
        IEnumerable<IReadOnlyDictionary<string, string?>> ruleMaps,
        HashSet<string> finalPickList,
        ILogger? logger = null)
    {
        var mergedRules = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var ruleMap in ruleMaps)
        {
            foreach (var (pattern, text) in ruleMap)
            {
                var error = AutoPickFuzzyMatcher.Validate(pattern, text);
                if (error is not null)
                {
                    logger?.LogWarning("自动拾取模糊匹配规则 {Pattern} 无效：{Reason}", pattern, error);
                    continue;
                }

                mergedRules[pattern] = text!;
            }
        }

        var rules = new List<AutoPickFuzzyRule>(mergedRules.Count);
        foreach (var (pattern, text) in mergedRules)
        {
            if (finalPickList.Contains(text))
            {
                rules.Add(new AutoPickFuzzyRule(pattern, text));
            }
        }

        return rules.Count == 0 ? AutoPickFuzzyMatcher.Empty : new AutoPickFuzzyMatcher(rules);
    }

    /// <summary>
    /// 名单在截图线程上读取，弹窗投递到 UI 线程，不等待用户确认
    /// </summary>
    private static void ShowListReadError()
    {
        UIDispatcherHelper.BeginInvoke(() => ThemedMessageBox.Error("读取拾取名单配置失败，请确认修改后的名单内容格式是否正确！"));
    }

    private HashSet<string> ReadJson(string jsonFilePath)
    {
        try
        {
            var json = Global.ReadAllTextIfExist(jsonFilePath);
            if (!string.IsNullOrEmpty(json))
            {
                return JsonSerializer.Deserialize<HashSet<string>>(json, ConfigService.JsonOptions) ?? [];
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "读取拾取名单配置失败");
            ShowListReadError();
        }

        return [];
    }

    private HashSet<string> ReadText(string textFilePath)
    {
        try
        {
            var txt = Global.ReadAllTextIfExist(textFilePath);
            if (!string.IsNullOrEmpty(txt))
            {
                // 明确指定使用 char[] 重载版本
                return new HashSet<string>(txt.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "读取拾取名单配置失败");
            ShowListReadError();
        }

        return [];
    }

    private List<string> ReadTextList(string textFilePath)
    {
        try
        {
            var txt = Global.ReadAllTextIfExist(textFilePath);
            if (!string.IsNullOrEmpty(txt))
            {
                // 明确指定使用 char[] 重载版本
                return [..txt.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)];
            }
        }
        catch (Exception e)
        {
            _logger.LogError(e, "读取拾取名单配置失败");
            ShowListReadError();
        }

        return [];
    }


    /// <summary>
    /// 用于日志只输出一次
    /// </summary>
    private string _lastText = string.Empty;

    /// <summary>
    /// 用于日志只输出一次
    /// </summary>
    private int _prevClickFrameIndex = -1;

    //private int _fastModePickCount = 0;

    public void OnCapture(CaptureContent content)
    {
        _autoPickAssets = AutoPickAssets.Get(content.CaptureRectArea, _config.AutoPickConfig.PickKey);
        _pickRo = _autoPickAssets.PickRo;

        var speedTimer = new SpeedTimer();
        var scale = _runtime.SystemInfo.AssetScale;

        // 滚轮拾取需要跨帧推进，每帧先更新时间
        var isScrollPickActive = IsScrollPickActive;
        var now = Environment.TickCount64;
        if (isScrollPickActive)
        {
            _scrollPickState.BeginFrame(now);
        }

        using var foundRectArea = content.CaptureRectArea.Find(_pickRo);

        if (foundRectArea.IsEmpty())
        {
            // 滚轮拾取的过程中F键可能短暂消失，本帧不做处理，避免抵消刚发出的滚动
            if (isScrollPickActive && _scrollPickState.OnPickKeyLost())
            {
                return;
            }

            // 没有识别到F键，先判断是否有滚轮图标信息
            if (HasScrollIcon(content.CaptureRectArea, scale))
            {
                // 滚轮下
                InputHub.Foreground.Mouse.VerticalScroll(2);
                Thread.Sleep(50);
            }

            return;
        }

        speedTimer.Record($"识别到拾取键");

        if (_externalConfig is { ForceInteraction: true })
        {
            LogPick(content, "直接拾取");
            InputHub.Foreground.Keyboard.KeyPress(_autoPickAssets.PickVk);
            return;
        }

        var config = _config.AutoPickConfig;
        EnsureLists(config);

        // 存在 L 键位是千星奇遇，无需拾取
        using var lKeyRa = content.CaptureRectArea.Find(RecognitionAssets.Get("AutoPick", "L", content.CaptureRectArea));
        if (lKeyRa.IsExist())
        {
            return;
        }

        var pickRect = foundRectArea.ToRect();
        if (isScrollPickActive)
        {
            ScrollPick(content, pickRect, scale, now);
            return;
        }

        // 识别到拾取键，开始识别物品图标
        var isExcludeIcon = IsExcludeIcon(content.CaptureRectArea, pickRect, scale);
        speedTimer.Record("识别聊天、设置图标");

        if (config.Mode == AutoPickMode.Whitelist)
        {
            // 白名单模式下，安全图标排除优先于拾取列表。
            if (isExcludeIcon)
            {
                return;
            }
        }
        else if (!config.BlacklistModePickEnabled && isExcludeIcon)
        {
            // 默认不拾取且没有拾取规则直接放弃OCR
            return;
        }

        //if (config.FastModeEnabled && !isExcludeIcon)
        //{
        //    _fastModePickCount++;
        //    if (_fastModePickCount > 2)
        //    {
        //        _fastModePickCount = 0;
        //        LogPick(content, "急速拾取");
        //        InputHub.Foreground.Keyboard.KeyPress(VirtualKeyCode.VK_F);
        //    }
        //    return;
        //}

        var text = RecognizeRowText(content.CaptureRectArea, pickRect, scale, Pluggable.Get<IPickTextRecognizer>());
        speedTimer.Record("文字识别");
        if (!string.IsNullOrEmpty(text))
        {
            if (config.Mode == AutoPickMode.Whitelist)
            {
                if (TryMatchWhitelist(text, out var fuzzyRule))
                {
                    PickWhitelistText(content, text, fuzzyRule);
                }

                return;
            }

            if (IsNeverPickText(text))
            {
                return;
            }

            if (config.BlacklistModePickEnabled && _whiteList.Contains(text))
            {
                LogPick(content, text);
                Interact(content, text);
                return;
            }

            speedTimer.Record("白名单判断");

            if (isExcludeIcon)
            {
                //Debug.WriteLine("AutoPickTrigger: 物品图标是聊天气泡，一般是NPC对话，不拾取");
                return;
            }

            if (_blackList.Contains(text))
            {
                return;
            }

            if (_fuzzyBlackList.Count > 0)
            {
                if (_fuzzyBlackList.Any(item => text.Contains(item)))
                {
                    return;
                }
            }

            speedTimer.Record("黑名单判断");

            LogPick(content, text);
            Interact(content, text);
        }

        speedTimer.DebugPrint();
    }

    /// <summary>
    /// 判断一行选项的图标是否为对话或设置图标，这类选项默认不拾取
    /// </summary>
    /// <param name="region">截图区域</param>
    /// <param name="pickRect">选中这一行时拾取键的位置</param>
    /// <param name="scale">画面相对 1080p 的缩放比例</param>
    private bool IsExcludeIcon(ImageRegion region, Rect pickRect, double scale)
    {
        var config = _config.AutoPickConfig;
        var iconRoi = new Rect(
            pickRect.X + (int)(config.ItemIconLeftOffset * scale), pickRect.Y,
            (int)((config.ItemTextLeftOffset - config.ItemIconLeftOffset) * scale), pickRect.Height);

        // 物品图标是聊天气泡，一般是NPC对话，文字不在白名单不拾取
        var chatIconRo = RecognitionAssets.Get("AutoSkip", "ChatIcon", region).Clone();
        chatIconRo.RegionOfInterest = iconRoi;
        using var chatIconRa = region.Find(chatIconRo);
        if (!chatIconRa.IsEmpty())
        {
            return true;
        }

        // 物品图标是设置图标，一般是解谜、活动、电梯等
        var settingsIconRo = RecognitionAssets.Get("AutoPick", "SettingsIcon", region).Clone();
        settingsIconRo.RegionOfInterest = iconRoi;
        using var settingsIconRa = region.Find(settingsIconRo);
        return !settingsIconRa.IsEmpty();
    }

    /// <summary>
    /// 计算一行选项的文字区域
    /// </summary>
    /// <param name="pickRect">选中这一行时拾取键的位置</param>
    /// <param name="scale">画面相对 1080p 的缩放比例</param>
    private Rect GetTextRect(Rect pickRect, double scale)
    {
        var config = _config.AutoPickConfig;
        return new Rect(pickRect.X + (int)(config.ItemTextLeftOffset * scale), pickRect.Y,
            (int)((config.ItemTextRightOffset - config.ItemTextLeftOffset) * scale), pickRect.Height);
    }

    /// <summary>
    /// 判断区域是否完整位于截图内
    /// </summary>
    private static bool IsInside(ImageRegion region, Rect rect)
    {
        return rect.X >= 0 && rect.Y >= 0 && rect.Right <= region.SrcMat.Width && rect.Bottom <= region.SrcMat.Height;
    }

    /// <summary>
    /// 识别当前选中行的文字，并清理无效字符
    /// </summary>
    /// <param name="region">截图区域</param>
    /// <param name="pickRect">拾取键的位置</param>
    /// <param name="scale">画面相对 1080p 的缩放比例</param>
    /// <param name="recognizer">使用的文字识别</param>
    /// <returns>文字区域超出画面，或者正在播放拾取动画时返回 null</returns>
    private string? RecognizeRowText(ImageRegion region, Rect pickRect, double scale, IPickTextRecognizer recognizer)
    {
        // 这类文字识别比较特殊，都是针对某个场景的文字识别，所以暂时未抽象到识别对象中
        // 计算出文字区域
        var textRect = GetTextRect(pickRect, scale);
        if (!IsInside(region, textRect))
        {
            Debug.WriteLine("AutoPickTrigger: 文字区域 out of range");
            return null;
        }

        using var gradMat = new Mat(region.CacheGreyMat,
            new Rect(textRect.X, textRect.Y, textRect.Width, Math.Min(textRect.Height, 3)));
        using var sobelMat = gradMat.Sobel(MatType.CV_32F, 1, 0);
        var avgGrad = sobelMat.Mean().Val0;
        if (avgGrad < -3)
        {
            Debug.WriteLine($"AutoPickTrigger: 已在拾取中，跳过本次拾取 {avgGrad}");
            return null;
        }

        using var textMat = new Mat(region.SrcMat, textRect);
        var text = recognizer.Recognize(textMat);

        // 处理OCR识别结果，清理无效字符并确保引号配对
        return ProcessOcrText(text);
    }

    /// <summary>
    /// 判断文字是否在任何模式下都不拾取
    /// </summary>
    private bool IsNeverPickText(string text)
    {
        var lang = _config.OtherConfig.GameCultureInfoName;
        var salt = GameTextService.Instance.Get(GameTextKeys.AutoPick.Salt, lang);
        var sugar = GameTextService.Instance.Get(GameTextKeys.AutoPick.Sugar, lang);
        // 单个字符不拾取，盐、糖除外
        return DoNotPick(text) || (text.Length <= 1 && text != salt && text != sugar);
    }

    /// <summary>
    /// 按白名单模式的规则判断文字是否需要拾取
    /// </summary>
    /// <param name="text">清理后的 OCR 文字</param>
    /// <param name="fuzzyRule">由模糊匹配命中时为对应的规则，精确命中时为 null</param>
    private bool TryMatchWhitelist(string text, out AutoPickFuzzyRule? fuzzyRule)
    {
        fuzzyRule = null;
        if (IsNeverPickText(text))
        {
            return false;
        }

        // 精确未命中时才尝试模糊匹配；OCR 原文命中不拾取列表时以用户排除为准
        return _whitelistModeFinalPickList.Contains(text)
               || (_whitelistFuzzyMatcher.TryMatch(text, out fuzzyRule) && !_whitelistModeDoNotPickList.Contains(text));
    }

    /// <summary>
    /// 拾取命中白名单的当前行
    /// </summary>
    /// <param name="content">截图内容</param>
    /// <param name="text">清理后的 OCR 文字</param>
    /// <param name="fuzzyRule">由模糊匹配命中时为对应的规则，精确命中时为 null</param>
    private void PickWhitelistText(CaptureContent content, string text, AutoPickFuzzyRule? fuzzyRule)
    {
        if (fuzzyRule is null)
        {
            LogPick(content, text);
        }
        else
        {
            LogFuzzyPick(content, fuzzyRule, text);
        }

        Interact(content, fuzzyRule?.Text ?? text);
    }

    /// <summary>仅在实际发出按键后传递已识别的交互名，包括滚轮白名单纠正后的名称。</summary>
    private void Interact(CaptureContent content, string text)
    {
        InputHub.Foreground.Keyboard.KeyPress(_autoPickAssets.PickVk);
        content.AutoPickText = text;
    }

    private bool DoNotPick(string text)
    {
        var lang = _config.OtherConfig.GameCultureInfoName;
        var gameText = GameTextService.Instance;

        // 唯一一个动态拾取项，特殊处理，不拾取
        if (text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickLongTime, lang), StringComparison.Ordinal))
        {
            return true;
        }

        // 纳塔部落中文名特殊处理，不拾取
        if (text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickNatlanSelf, lang), StringComparison.Ordinal)
            && (text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickReputation, lang), StringComparison.Ordinal)
                || text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickEchoes, lang), StringComparison.Ordinal)
                || text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickScions, lang), StringComparison.Ordinal)
                || text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickSprings, lang), StringComparison.Ordinal)))
        {
            return true;
        }

        // 挪德卡莱聚所中文名特殊处理，不拾取
        if (text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickMeetingPoint, lang), StringComparison.Ordinal))
        {
            return true;
        }

        var workshopSuffix = gameText.Get(GameTextKeys.AutoPick.DoNotPickWorkshopSuffix, lang);
        if (text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickFrostmoon, lang), StringComparison.Ordinal)
            && text.Contains(workshopSuffix, StringComparison.Ordinal))
        {
            return true;
        }

        if (text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickClinkClank, lang), StringComparison.Ordinal)
            || text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickClinkClankAlt, lang), StringComparison.Ordinal)
            || (text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickEggroll, lang), StringComparison.Ordinal)
                && text.Contains(workshopSuffix, StringComparison.Ordinal)))
        {
            return true;
        }

        if (text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickWestwind, lang), StringComparison.Ordinal)
            || text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickWestwindOcr, lang), StringComparison.Ordinal)
            || text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickCliffwatch, lang), StringComparison.Ordinal)
            || text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickWitchGarden, lang), StringComparison.Ordinal))
        {
            return true;
        }

        if (text.Contains(gameText.Get(GameTextKeys.AutoPick.DoNotPickLunarArcana, lang), StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    public static Rect GetWhiteTextBoundingRect(Mat textMat)
    {
        // 预处理提取纯白色文字
        var processedMat = new Mat();
        // 提取白色文字 (255,255,255)
        Cv2.InRange(textMat, new Scalar(254, 254, 254), new Scalar(255, 255, 255), processedMat);
        // 形态学操作，先腐蚀后膨胀，去除噪点并保持文字完整
        var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2, 2));
        Cv2.MorphologyEx(processedMat, processedMat, MorphTypes.Open, kernel, iterations: 1);
        Cv2.Dilate(processedMat, processedMat, kernel, iterations: 1);
        // 寻找非零区域，即文字区域
        Rect boundingRect = Cv2.BoundingRect(processedMat);
        return boundingRect;
    }


    /// <summary>
    /// 判断是否有滚轮图标，有多个选项时才会出现
    /// </summary>
    /// <param name="captureRectArea">截图区域</param>
    /// <param name="scale">画面相对 1080p 的缩放比例</param>
    internal static bool HasScrollIcon(ImageRegion captureRectArea, double scale)
    {
        // 固定区域颜色判断
        // (1062,537)  (255,233,44) 黄色
        // (1062,524)  (255,255,255) 白色
        // (1062,554)  (255,255,255) 白色
        return IsColorAt(537, 255, 233, 44) && IsColorAt(524, 255, 255, 255) && IsColorAt(554, 255, 255, 255);

        // 判断 1080p 坐标 (1062, y) 处的颜色，缩放后的画面有轻微色差，允许少量误差
        bool IsColorAt(int y, int r, int g, int b)
        {
            const int tolerance = 10;
            var mat = captureRectArea.SrcMat;
            var row = (int)(y * scale);
            var column = (int)(1062 * scale);
            if (row >= mat.Rows || column >= mat.Cols)
            {
                return false;
            }

            // BGR 的格式
            var color = mat.At<Vec3b>(row, column);
            return Math.Abs(color.Item2 - r) <= tolerance && Math.Abs(color.Item1 - g) <= tolerance &&
                   Math.Abs(color.Item0 - b) <= tolerance;
        }
    }


    /// <summary>
    /// 相同文字前后3帧内只输出一次
    /// </summary>
    /// <param name="content"></param>
    /// <param name="text"></param>
    private void LogPick(CaptureContent content, string text)
    {
        if (ShouldLogPick(content, text))
        {
            _logger.LogInformation("交互或拾取：{Text}", text);
        }
    }

    /// <summary>
    /// 模糊匹配拾取的日志，按准确名称去重，去重规则与 <see cref="LogPick"/> 相同。
    /// 准确名称必须是第一个占位符：LogParse 按 交互或拾取："(.+?)" 统计拾取物品。
    /// </summary>
    /// <param name="content">截图内容</param>
    /// <param name="rule">命中的模糊匹配规则</param>
    /// <param name="ocrText">OCR 识别出的文字</param>
    private void LogFuzzyPick(CaptureContent content, AutoPickFuzzyRule rule, string ocrText)
    {
        if (ShouldLogPick(content, rule.Text))
        {
            _logger.LogInformation("交互或拾取：{Text}", rule.Text);
            _logger.LogInformation("模糊匹配成功，OCR 识别为 {OcrText}）",ocrText);
        }
    }

    /// <summary>
    /// 判断本次拾取是否需要输出日志，并记下本次拾取的文字和帧号
    /// </summary>
    /// <param name="content">截图内容</param>
    /// <param name="text">用于去重的文字</param>
    /// <returns>是否需要输出日志</returns>
    private bool ShouldLogPick(CaptureContent content, string text)
    {
        var shouldLog = _lastText != text || (_lastText == text && Math.Abs(content.FrameIndex - _prevClickFrameIndex) >= 5);
        _lastText = text;
        _prevClickFrameIndex = content.FrameIndex;
        return shouldLog;
    }

    /// <summary>
    /// 高性能处理OCR识别的文字结果
    /// 1. 替换【、[ 为「，替换】、] 为」
    /// 2. 清理左边非「字符和中文的字符
    /// 3. 清理右边非」字符和中文的字符  
    /// 4. 确保引号配对：有「必有」，有」必有「
    /// </summary>
    /// <param name="text">OCR识别的原始文字</param>
    /// <returns>处理后的文字</returns>
    private static string ProcessOcrText(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;

        // 0. 首先替换相似的括号字符并删除换行符、空格，使用Span<char>进行原地替换以获得最佳性能
        Span<char> chars = stackalloc char[text.Length];
        text.AsSpan().CopyTo(chars);

        int writeIndex = 0;
        bool hasChanges = false;

        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];

            // 跳过换行符、回车符、空格、制表符等空白字符
            if (char.IsWhiteSpace(c))
            {
                hasChanges = true;
                continue;
            }

            // 替换括号字符
            if (c == '【' || c == '[')
            {
                chars[writeIndex++] = '「';
                hasChanges = true;
            }
            else if (c == '】' || c == ']')
            {
                chars[writeIndex++] = '」';
                hasChanges = true;
            }
            else
            {
                chars[writeIndex++] = c;
            }
        }

        // 如果有变化，使用处理后的字符；否则使用原字符串的Span
        ReadOnlySpan<char> span = hasChanges ? chars.Slice(0, writeIndex) : text.AsSpan();
        int start = 0;
        int end = span.Length - 1;

        // 1. 从左边开始，删除非「字符和中文的字符
        while (start <= end)
        {
            char c = span[start];
            if (c == '「' || (c >= 0x4E00 && c <= 0x9FFF)) // 「字符或中文字符
                break;
            start++;
        }

        // 2. 从右边开始，删除非」字符和中文的字符
        while (end >= start)
        {
            char c = span[end];
            if (c == '」' || c == '！' || (c >= 0x4E00 && c <= 0x9FFF)) // 」字符或中文字符
                break;
            end--;
        }

        // 如果所有字符都被删除了
        if (start > end)
            return string.Empty;

        // 获取清理后的文字
        var cleanedSpan = span.Slice(start, end - start + 1);

        // 3. 检查并补充引号配对
        bool hasLeftQuote = false;
        bool hasRightQuote = false;

        // 快速扫描是否存在引号
        for (int i = 0; i < cleanedSpan.Length; i++)
        {
            if (cleanedSpan[i] == '「')
                hasLeftQuote = true;
            else if (cleanedSpan[i] == '」')
                hasRightQuote = true;
        }

        // 根据引号配对规则补充
        if (hasLeftQuote && !hasRightQuote)
        {
            // 有「但没有」，在末尾补充」
            Debug.WriteLine("补充缺失的右引号");
            return string.Concat(cleanedSpan, "」");
        }
        else if (hasRightQuote && !hasLeftQuote)
        {
            // 有」但没有「，在开头补充「
            Debug.WriteLine("补充缺失的左引号");
            return string.Concat("「", cleanedSpan);
        }

        return cleanedSpan.ToString();
    }
}
