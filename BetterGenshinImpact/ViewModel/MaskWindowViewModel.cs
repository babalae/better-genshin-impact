using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.Core.Mask;
using BetterGenshinImpact.GameTask.AutoSkip;
using BetterGenshinImpact.GameTask.SkillCd;
using BetterGenshinImpact.GuideRoute.Mask;
using BetterGenshinImpact.GuideRoute.Pointer;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.Helpers.Ui;
using System.ComponentModel;
using BetterGenshinImpact.Model;
using BetterGenshinImpact.Service.Interface;
using BetterGenshinImpact.View.Controls.Overlay;
using BetterGenshinImpact.GameTask.MapMask;
using BetterGenshinImpact.GameTask.Runtime;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using CommunityToolkit.Mvvm.Messaging.Messages;
using Microsoft.Extensions.Logging;
using PresentMonFps;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using BetterGenshinImpact.GameTask.Common.Element.Assets;
using BetterGenshinImpact.GameTask.Common.Map.Maps.Base;
using BetterGenshinImpact.Service;
using BetterGenshinImpact.Model.MaskMap;
using BetterGenshinImpact.Service.Model;
using BetterGenshinImpact.Service.Model.OverlayMetric;
using Vanara.PInvoke;
using MaskMapPoint = BetterGenshinImpact.Model.MaskMap.MaskMapPoint;
using MaskMapPointLabel = BetterGenshinImpact.Model.MaskMap.MaskMapPointLabel;
using Rect = System.Windows.Rect;

namespace BetterGenshinImpact.ViewModel
{
    public partial class MaskWindowViewModel : ObservableRecipient
    {
        /// <summary>
        /// 绘制层重绘上限约 30 fps
        /// </summary>
        private static readonly TimeSpan DrawingRefreshInterval = TimeSpan.FromMilliseconds(33);

        private readonly ILogger<MaskWindowViewModel> _logger;
        private readonly OverlayMetricsService _overlayMetricsService;
        private readonly IMaskMapPointService _maskMapPointService;

        /// <summary>
        /// 神瞳与宝箱的拾取记录，决定点位是否显示为已拾取
        /// </summary>
        private readonly MapPickupService _mapPickups;
        private readonly IMaskWindowSnapshotSource<MaskWindowDrawingSnapshot> _drawingSource;
        private readonly IMaskWindowSnapshotSource<MaskWindowMapSnapshot> _mapSource;
        private readonly UiCoalescer _drawingCoalescer;
        private readonly UiCoalescer _mapCoalescer;
        private readonly UiCoalescer _metricsCoalescer;

        /// <summary>
        /// 拾取记录变化或换了账号后，合并刷新点位的拾取状态
        /// </summary>
        private readonly UiCoalescer _pickupCoalescer;
        private OverlayMetricsSnapshot? _pendingMetricsSnapshot;
        private string? _pendingFps;

        [ObservableProperty] private Rect _windowRect;

        [ObservableProperty] private ObservableCollection<StatusItem> _statusList = [];

        public AllConfig Config { get; }

        /// <summary>
        /// 绘制层的快照，由 <see cref="IMaskWindowDrawingBoard"/> 写入后合并刷新
        /// </summary>
        [ObservableProperty] private MaskWindowDrawingSnapshot _drawing = MaskWindowDrawingSnapshot.Empty;

        /// <summary>
        /// 绘制层的全局样式，只在 Recognition* 配置或分辨率缩放变化时更新
        /// </summary>
        [ObservableProperty] private MaskWindowDrawingStyle _drawingStyle = MaskWindowDrawingStyle.Default;

        /// <summary>
        /// 大地图点位视口（<see cref="_pointsMapType"/> 的底图坐标）
        /// </summary>
        [ObservableProperty] private Rect _bigMapViewport;

        /// <summary>
        /// 小地图点位视口
        /// </summary>
        [ObservableProperty] private Rect _miniMapViewport;

        /// <summary>
        /// 视频跟跑的路线
        /// </summary>
        [ObservableProperty] private MapRouteScene _routeScene = MapRouteScene.Empty;

        /// <summary>
        /// 路线使用的大地图视口，不在大地图界面时为空
        /// </summary>
        [ObservableProperty] private MaskMapViewport _routeBigMapViewport;

        /// <summary>
        /// 路线使用的小地图视口，在大地图界面时为空
        /// </summary>
        [ObservableProperty] private MaskMapViewport _routeMiniMapViewport;

        /// <summary>
        /// 屏幕指引：视频人物的方向和距离
        /// </summary>
        [ObservableProperty] private VideoPointerScene _pointerScene = VideoPointerScene.Hidden;

        /// <summary>
        /// 布局编辑模式或大地图界面需要交互，其余时候鼠标穿透到游戏
        /// </summary>
        public bool IsClickThrough => !(Config.MaskWindowConfig.OverlayLayoutEditEnabled || IsInBigMapUi);

        /// <summary>
        /// 关闭点击穿透时分层窗口按像素命中测试，准星像素会拦截点击，所以此时隐藏准星
        /// </summary>
        public bool IsCrosshairVisible => Config.MaskWindowConfig.CrosshairEnabled && IsClickThrough;

        /// <summary>
        /// 剧情简介展示区域只在编辑模式下显示，供拖拽调整位置和大小；未开启剧情简介时不显示
        /// </summary>
        public bool IsSynopsisLayoutVisible => Config.MaskWindowConfig.OverlayLayoutEditEnabled && Config.AutoSkipConfig.SynopsisEnabled;

        /// <summary>
        /// 小地图点位遮罩：遮罩布局编辑模式下隐藏，避免干扰拖拽调整
        /// </summary>
        public bool IsMiniMapMaskVisible => Config.MapMaskConfig.MiniMapMaskEnabled && !Config.MaskWindowConfig.OverlayLayoutEditEnabled;

        /// <summary>
        /// 大地图点位遮罩（点位、点位选择器）：处于大地图界面且不在遮罩布局编辑模式时显示
        /// </summary>
        public bool IsBigMapMaskVisible => IsInBigMapUi && !Config.MaskWindowConfig.OverlayLayoutEditEnabled;

        /// <summary>
        /// 视频跟跑的路线和屏幕指引：遮罩布局编辑模式下隐藏。与地图遮罩是否开启无关
        /// </summary>
        public bool IsRouteVisible => !Config.MaskWindowConfig.OverlayLayoutEditEnabled;

        /// <summary>
        /// 点位加载提示：遮罩布局编辑模式下隐藏
        /// </summary>
        public bool IsMapPointsLoadingVisible => IsMapPointsLoading && !Config.MaskWindowConfig.OverlayLayoutEditEnabled;

        /// <summary>
        /// 技能冷却计时器只在编辑模式下显示示例，供拖拽调整位置；未开启冷却提示时不显示
        /// </summary>
        public bool IsSkillCdLayoutVisible => Config.MaskWindowConfig.OverlayLayoutEditEnabled && Config.SkillCdConfig.Enabled;

        /// <summary>
        /// 编辑模式下 4 个技能冷却计时器的外接矩形（遮罩窗口单位），即拖拽区域
        /// </summary>
        public Rect SkillCdLayoutRect { get; private set; }

        /// <summary>
        /// 技能冷却计时器整体允许移动的范围（遮罩窗口单位），限制在角色头像附近
        /// </summary>
        public Rect SkillCdDragArea { get; private set; }

        /// <summary>
        /// 编辑模式下的示例计时器，坐标相对 <see cref="SkillCdLayoutRect"/> 左上角
        /// </summary>
        public IReadOnlyList<MaskWindowDrawingBadge> SkillCdPreviewBadges { get; private set; } = [];

        [ObservableProperty] private string _fps = "0";

        [ObservableProperty] private string _overlayMetricsText = string.Empty;

        [ObservableProperty] private IReadOnlyList<OverlayMetricDisplayGroup> _overlayMetricDisplayGroups = [];

        public bool HasOverlayMetricsText => OverlayMetricDisplayGroups.Count > 0;

        public bool IsOverlayMetricsVisible => Config?.MaskWindowConfig.ShowOverlayMetrics == true && HasOverlayMetricsText;
        
        [ObservableProperty] private double _maskWindowWidth;

        [ObservableProperty] private double _maskWindowHeight;

        /// <summary>
        /// 游戏分辨率相对于 1080P 的运行时缩放比例。
        /// </summary>
        [ObservableProperty] private double _scaleTo1080PRatio = 1.0;

        /// <summary>
        /// 遮罩窗口所在显示器的运行时 DPI 缩放比例。
        /// </summary>
        [ObservableProperty] private double _displayDpiScale = 1.0;

        /// <summary>
        /// 是否处于大地图界面，且需要显示大地图遮罩。地图遮罩或大地图遮罩关闭时始终为 false，鼠标保持穿透
        /// </summary>
        [ObservableProperty] private bool _isInBigMapUi;

        [ObservableProperty] private bool _isMapPointPickerOpen;

        [ObservableProperty] private bool _isMapLabelTreeLoading;

        [ObservableProperty] private bool _isMapLabelItemsLoading;

        [ObservableProperty] private string _mapLabelSearchText = string.Empty;

        [ObservableProperty] private ObservableCollection<MapLabelCategoryVm> _mapLabelCategories = [];

        [ObservableProperty] private ObservableCollection<MapLabelItemVm> _mapLabelItems = [];

        [ObservableProperty] private MapLabelCategoryVm? _selectedMapLabelCategory;

        [ObservableProperty] private ObservableCollection<MapLabelItemVm> _selectedMapLabelItems = [];

        [ObservableProperty] private ObservableCollection<MaskMapPoint> _mapPoints = [];

        [ObservableProperty] private ObservableCollection<MaskMapPointLabel> _mapPointLabels = [];

        [ObservableProperty] private bool _isMapPointsLoading;

        [ObservableProperty] private string _mapPointsLoadingText = "正在加载点位...";

        public int MapPointTotalCount => MapPoints.Count;

        public int VisibleMapPointCount => MapPoints.Count(x => !x.IsHidden);

        public int HiddenMapPointCount => MapPoints.Count(IsMapPointHidden);

        public bool HasMapPoints => MapPointTotalCount > 0;

        public bool HasHiddenMapPoints => HiddenMapPointCount > 0;

        public string MapPointVisibilitySummary => HasMapPoints
            ? $"{VisibleMapPointCount}/{MapPointTotalCount}"
            : "0/0";

        public double MiniMapOverlayLeftRatio => MapAssets.MimiMapRect1080P.X / 1920d;

        public double MiniMapOverlayTopRatio => MapAssets.MimiMapRect1080P.Y / 1080d;

        public double MiniMapOverlaySizeRatio => MapAssets.MimiMapRect1080P.Width / 1080d;

        public sealed record MapPointApiProviderOption(MapPointApiProvider Provider, string DisplayName);

        public sealed record MapLanguageOption(string Code, string DisplayName);

        public IReadOnlyList<MapPointApiProviderOption> MapPointApiProviderOptions { get; } =
        [
            new(MapPointApiProvider.MihoyoMap, "米游社大地图"),
            new(MapPointApiProvider.KongyingTavern, "空荧酒馆"),
            new(MapPointApiProvider.HoYoLab, "HoYoLab")
        ];

        public IReadOnlyList<MapLanguageOption> HoYoLabLanguageOptions { get; } =
        [
            new(MapMaskConfig.HoYoLabLanguageEnUs, "English (en-us)"),
            new(MapMaskConfig.HoYoLabLanguagePtPt, "Português (pt-pt)"),
            new(MapMaskConfig.HoYoLabLanguageEsEs, "Español (es-es)")
        ];

        [ObservableProperty] private MapPointApiProviderOption? _selectedMapPointApiProviderOption;

        [ObservableProperty] private MapLanguageOption? _selectedHoYoLabLanguageOption;

        public bool IsHoYoLabProviderSelected => SelectedMapPointApiProviderOption?.Provider == MapPointApiProvider.HoYoLab;

        public MaskMapPointInfoPopupViewModel PointInfoPopup { get; } = new();

        private bool _isMapLabelTreeLoaded;
        private int _mapLabelTreeLoadVersion;
        private CancellationTokenSource? _mapLabelItemsCts;
        private CancellationTokenSource? _mapPointListCts;
        private int _mapLabelItemsLoadVersion;
        private int _mapPointsLoadVersion;

        /// <summary>
        /// <see cref="MapPoints"/> 所属的地图。跟随当前界面的视口切换，只在 UI 线程上读写
        /// </summary>
        private MapTypes _pointsMapType = MapTypes.Teyvat;

        private readonly HashSet<string> _hiddenMapPointIds = new(StringComparer.Ordinal);

        /// <summary>
        /// 已拾取的点位编号及其对应的拾取记录，取消标记时删除这些记录
        /// </summary>
        private Dictionary<string, List<MapPickupRecord>> _pickupsByPointId = [];

        private readonly SemaphoreSlim _iconLoadSemaphore = new(10, 10);
        private bool _isRestoringMapMaskState;
        private bool _metricsSubscribed;

        /// <summary>
        /// 用户是否已开启游戏帧率采样（勾选后保持开启，随截图器启停切换进程）
        /// </summary>
        private bool _fpsStarted;

        /// <summary>
        /// 当前 FPS 采样会话的取消源；截图器停止或重新绑定时取消。只在 UI 线程上读写
        /// </summary>
        private CancellationTokenSource? _fpsCts;

        /// <summary>
        /// 当前 FPS 采样会话的任务。重新开始前等待它结束，避免同名 ETW 会话冲突
        /// </summary>
        private Task _fpsTask = Task.CompletedTask;

        /// <summary>
        /// 游戏运行环境服务。读取当前游戏窗口时取 <see cref="GameRuntimeService.Current"/>，不缓存
        /// </summary>
        private readonly GameRuntimeService _runtimeService;

        /// <summary>
        /// 遮罩绘制层，遮罩配置变化时清空旧的识别结果
        /// </summary>
        private readonly IMaskWindowDrawingBoard _drawingBoard;

        public MaskWindowViewModel(
            IConfigService configService,
            OverlayMetricsService overlayMetricsService,
            IMaskMapPointService maskMapPointService,
            MapPickupService mapPickups,
            IMaskWindowSnapshotSource<MaskWindowDrawingSnapshot> drawingSource,
            IMaskWindowSnapshotSource<MaskWindowMapSnapshot> mapSource,
            IMaskWindowSnapshotSource<MapRouteScene> routeSource,
            IMaskWindowSnapshotSource<VideoPointerScene> pointerSource,
            ILogger<MaskWindowViewModel> logger,
            GameRuntimeService runtimeService,
            IMaskWindowDrawingBoard drawingBoard)
        {
            // 遮罩反映正在运行的触发器，任务运行期间不随界面切换账号
            Config = configService.Runtime;
            _overlayMetricsService = overlayMetricsService;
            _maskMapPointService = maskMapPointService;
            _mapPickups = mapPickups;
            _drawingSource = drawingSource;
            _mapSource = mapSource;
            _logger = logger;
            _runtimeService = runtimeService;
            _drawingBoard = drawingBoard;
            // 遮罩缩放、DPI 与 FPS 进程号跟随绑定变化（Started / Stopped 在 UI 线程上触发）
            _runtimeService.Started += OnRuntimeStarted;
            _runtimeService.Stopped += OnRuntimeStopped;

            _drawingCoalescer = new UiCoalescer(() => Drawing = _drawingSource.Current, DrawingRefreshInterval);
            _mapCoalescer = new UiCoalescer(ApplyMapSnapshot);
            _metricsCoalescer = new UiCoalescer(ApplyPendingMetrics, priority: DispatcherPriority.Background);
            _pickupCoalescer = new UiCoalescer(ApplyMapPointPickupStates);
            _mapPickups.Changed += _pickupCoalescer.Request;
            _drawingSource.Changed += _drawingCoalescer.Request;
            _mapSource.Changed += _mapCoalescer.Request;
            // 路线由跟跑服务限频写入，这里只切换到界面线程
            var routeCoalescer = new UiCoalescer(() => RouteScene = routeSource.Current);
            routeSource.Changed += routeCoalescer.Request;
            var pointerCoalescer = new UiCoalescer(() => PointerScene = pointerSource.Current);
            pointerSource.Changed += pointerCoalescer.Request;
            Config.MaskWindowConfig.PropertyChanged += OnMaskWindowConfigPropertyChanged;
            Config.ObserveAccount(account => account.AutoSkipConfig, OnAutoSkipConfigPropertyChanged);
            Config.ObserveAccount(account => account.SkillCdConfig, OnSkillCdConfigPropertyChanged);
            Config.ObserveAccount(account => account.MapMaskConfig, OnMapMaskConfigPropertyChanged);
            DrawingStyle = CreateDrawingStyle();

            PointInfoPopup.ToggleHiddenRequested += (_, point) => ToggleMapPointHidden(point);
            PointInfoPopup.TogglePickedUpRequested += (_, point) => ToggleMapPointPickedUp(point);

            WeakReferenceMessenger.Default.Register<PropertyChangedMessage<object>>(this, (sender, msg) =>
            {
                if (msg.PropertyName == "RefreshSettings")
                {
                    UIDispatcherHelper.Invoke(RefreshSettings);
                }
            });

            // VM 创建前可能已经有写入，先同步一次
            _drawingCoalescer.Request();
            _mapCoalescer.Request();
        }

        private void ApplyMapSnapshot()
        {
            var located = _mapSource.Current;
            RouteBigMapViewport = located.IsInBigMap ? located.BigMapViewport : default;
            RouteMiniMapViewport = located.IsInBigMap ? default : located.MiniMapViewport;

            // 只开启视频跟跑时也有定位结果，此时不显示点位，也不能让点位选择器拦截鼠标
            // 大地图遮罩关闭时，在大地图界面同样按没有定位结果处理
            var mapMaskConfig = Config.MapMaskConfig;
            var isMaskEnabled = mapMaskConfig.Enabled && (mapMaskConfig.BigMapMaskEnabled || !located.IsInBigMap);
            var snapshot = isMaskEnabled ? located : MaskWindowMapSnapshot.Empty;
            IsInBigMapUi = snapshot.IsInBigMap;

            // 没有定位结果时保留原来的点位，避免识别偶尔失败时反复加载
            var active = snapshot.ActiveViewport;
            if (active.HasArea && active.MapType != _pointsMapType)
            {
                SwitchPointsMap(active.MapType);
            }

            BigMapViewport = GetViewportOnPointsMap(snapshot.BigMapViewport);
            MiniMapViewport = GetViewportOnPointsMap(snapshot.MiniMapViewport);
        }

        /// <summary>
        /// 切换点位所属的地图：先清空旧地图的点位，再按已勾选的类型重新加载
        /// </summary>
        private void SwitchPointsMap(MapTypes mapType)
        {
            _pointsMapType = mapType;
            PointInfoPopup.Close();
            ReplaceMapPoints([]);
            if (SelectedMapLabelItems.Count > 0)
            {
                StartRefreshSelectedMapPoints();
            }

            _ = RefreshMapLabelPointCountsAsync();
        }

        /// <summary>
        /// 大、小地图共用一份点位，视口与点位不在同一张地图时返回空矩形
        /// </summary>
        private Rect GetViewportOnPointsMap(MaskMapViewport viewport)
        {
            return viewport.MapType == _pointsMapType ? viewport.Rect : default;
        }

        private void OnMaskWindowConfigPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            // 遮罩配置任一属性变化时清掉旧的识别结果（原逻辑在 AllConfig.OnConfigChanged，见 task-context-removal.md 第 6.2 节）
            _drawingBoard.ClearAll();

            switch (e.PropertyName)
            {
                case nameof(MaskWindowConfig.OverlayLayoutEditEnabled):
                    OnPropertyChanged(nameof(IsClickThrough));
                    OnPropertyChanged(nameof(IsCrosshairVisible));
                    OnPropertyChanged(nameof(IsSynopsisLayoutVisible));
                    OnPropertyChanged(nameof(IsSkillCdLayoutVisible));
                    OnLayoutEditModeChangedForMap();
                    break;
                case nameof(MaskWindowConfig.CrosshairEnabled):
                    OnPropertyChanged(nameof(IsCrosshairVisible));
                    break;
                case nameof(MaskWindowConfig.RecognitionUseDrawableStyle):
                case nameof(MaskWindowConfig.RecognitionRectStrokeColor):
                case nameof(MaskWindowConfig.RecognitionRectStrokeThickness):
                case nameof(MaskWindowConfig.RecognitionLineStrokeColor):
                case nameof(MaskWindowConfig.RecognitionLineStrokeThickness):
                case nameof(MaskWindowConfig.RecognitionTextColor):
                case nameof(MaskWindowConfig.RecognitionTextFontSize):
                    DrawingStyle = CreateDrawingStyle();
                    break;
            }
        }

        /// <summary>
        /// 剧情简介开关变化时刷新编辑模式下展示区域的可见性
        /// </summary>
        private void OnAutoSkipConfigPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(AutoSkipConfig.SynopsisEnabled))
            {
                OnPropertyChanged(nameof(IsSynopsisLayoutVisible));
            }
        }

        /// <summary>
        /// 进入或退出遮罩布局编辑模式时刷新地图遮罩的可见性；进入时关闭点位选择器与点位详情弹窗
        /// </summary>
        private void OnLayoutEditModeChangedForMap()
        {
            OnPropertyChanged(nameof(IsMiniMapMaskVisible));
            OnPropertyChanged(nameof(IsBigMapMaskVisible));
            OnPropertyChanged(nameof(IsRouteVisible));
            OnPropertyChanged(nameof(IsMapPointsLoadingVisible));

            if (Config.MaskWindowConfig.OverlayLayoutEditEnabled)
            {
                IsMapPointPickerOpen = false;
                PointInfoPopup.Close();
            }
        }

        /// <summary>
        /// 小地图点位遮罩开关变化时刷新可见性；地图遮罩、大地图遮罩开关变化时重新决定是否显示点位
        /// </summary>
        private void OnMapMaskConfigPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName))
            {
                // 换了账号；可能在任务线程上触发，点位随合并刷新在界面线程上重新决定
                OnPropertyChanged(nameof(IsMiniMapMaskVisible));
                _mapCoalescer.Request();
                _pickupCoalescer.Request();
            }
            else if (e.PropertyName == nameof(MapMaskConfig.MiniMapMaskEnabled))
            {
                OnPropertyChanged(nameof(IsMiniMapMaskVisible));
                RestoreMapPointsForMiniMap();
            }
            else if (e.PropertyName is nameof(MapMaskConfig.Enabled) or nameof(MapMaskConfig.BigMapMaskEnabled))
            {
                _mapCoalescer.Request();
            }
        }

        partial void OnIsMapPointsLoadingChanged(bool value)
        {
            OnPropertyChanged(nameof(IsMapPointsLoadingVisible));
        }

        /// <summary>
        /// 技能冷却提示的开关、位置或大小变化时，刷新编辑模式下的计时器示例
        /// </summary>
        private void OnSkillCdConfigPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            switch (e.PropertyName)
            {
                case null or "":
                    OnPropertyChanged(nameof(IsSkillCdLayoutVisible));
                    UpdateSkillCdLayout();
                    break;
                case nameof(SkillCdConfig.Enabled):
                    OnPropertyChanged(nameof(IsSkillCdLayoutVisible));
                    break;
                case nameof(SkillCdConfig.OffsetX):
                case nameof(SkillCdConfig.OffsetY):
                case nameof(SkillCdConfig.Scale):
                    UpdateSkillCdLayout();
                    break;
            }
        }

        /// <summary>
        /// 按当前遮罩尺寸与技能冷却配置重新计算编辑模式下的计时器位置、可移动范围与示例。
        /// 每次都通知绑定刷新：拖拽提交后即使结果不变，也要把拖拽中临时设置的位置校正回配置对应的位置
        /// </summary>
        private void UpdateSkillCdLayout()
        {
            var area = new Size(Math.Max(0, MaskWindowWidth), Math.Max(0, MaskWindowHeight));
            var config = Config.SkillCdConfig;
            var group = SkillCdOverlayLayout.GetGroupBounds(area, config.OffsetX, config.OffsetY, config.Scale);

            SkillCdLayoutRect = group;
            SkillCdDragArea = SkillCdOverlayLayout.GetDragArea(area, config.Scale);
            // 示例徽标换算为相对外接矩形左上角的坐标，随拖拽区域一起移动
            SkillCdPreviewBadges = SkillCdOverlayRenderer.CreatePreviewBadges(area, config)
                .Select(b => b with { Bounds = new Rect(b.Bounds.X - group.X, b.Bounds.Y - group.Y, b.Bounds.Width, b.Bounds.Height) })
                .ToArray();

            OnPropertyChanged(nameof(SkillCdLayoutRect));
            OnPropertyChanged(nameof(SkillCdDragArea));
            OnPropertyChanged(nameof(SkillCdPreviewBadges));
        }

        private MaskWindowDrawingStyle CreateDrawingStyle()
        {
            var config = Config.MaskWindowConfig;
            return new MaskWindowDrawingStyle(
                config.RecognitionUseDrawableStyle,
                new MaskWindowDrawingStroke(
                    OverlayStyleHelper.ParseColorOrDefault(config.RecognitionRectStrokeColor, Colors.Red),
                    Math.Max(0, config.RecognitionRectStrokeThickness)),
                new MaskWindowDrawingStroke(
                    OverlayStyleHelper.ParseColorOrDefault(config.RecognitionLineStrokeColor, Colors.Red),
                    Math.Max(0, config.RecognitionLineStrokeThickness)),
                OverlayStyleHelper.ParseColorOrDefault(config.RecognitionTextColor, Colors.Black),
                Math.Max(1, config.RecognitionTextFontSize) * ScaleTo1080PRatio);
        }

        partial void OnScaleTo1080PRatioChanged(double value)
        {
            DrawingStyle = CreateDrawingStyle();
        }

        /// <summary>
        /// 遮罩隐藏、最小化或地图视口变化时，关闭点位信息弹窗和点位选择器
        /// </summary>
        [RelayCommand]
        private void CloseTransientPopups()
        {
            PointInfoPopup.CloseCommand.Execute(null);
            IsMapPointPickerOpen = false;
        }

        private void InitializeStatusList()
        {
            // VM 是单例，窗口重建后 Loaded 会再次触发，避免重复添加
            if (StatusList.Count == 0)
            {
                StatusList.Add(new StatusItem("\uf256 拾取", Config, account => account.AutoPickConfig));
                StatusList.Add(new StatusItem("\uf075 剧情", Config, account => account.AutoSkipConfig));
                StatusList.Add(new StatusItem("\ue5c8 邀约", Config, account => account.AutoSkipConfig, "AutoHangoutEventEnabled"));
                StatusList.Add(new StatusItem("\uf578 钓鱼", Config, account => account.AutoFishingConfig));
                StatusList.Add(new StatusItem("\uf3c5 传送", Config, account => account.QuickTeleportConfig));
            }
        }

        [RelayCommand]
        private void OnLoaded()
        {
            RefreshSettings();
            InitializeStatusList();
            InitMetrics();
        }

        [RelayCommand]
        private async Task ToggleMapPointPickerAsync()
        {
            if (!IsInBigMapUi)
            {
                IsMapPointPickerOpen = false;
                return;
            }

            IsMapPointPickerOpen = !IsMapPointPickerOpen;
            if (IsMapPointPickerOpen)
            {
                await EnsureLabelTreeLoadedAsync();
                await RefreshMapLabelPointCountsAsync();
            }
        }

        [RelayCommand(AllowConcurrentExecutions = true)]
        private async Task SelectMapLabelCategory(MapLabelCategoryVm? category)
        {
            SelectedMapLabelCategory = category;
            await StartPopulateRightListAsync(category, MapLabelSearchText);
        }

        [RelayCommand]
        private async Task SelectMapLabelItem(MapLabelItemVm? item)
        {
            if (item == null)
            {
                return;
            }

            var existing = SelectedMapLabelItems.FirstOrDefault(x => x.Id == item.Id);
            if (existing != null)
            {
                SelectedMapLabelItems.Remove(existing);
            }
            else
            {
                SelectedMapLabelItems.Add(item);
                await EnsureIconLoadedAsync(item, CancellationToken.None);
            }

            SaveSelectedMapLabelItemsToStorage();
            StartRefreshSelectedMapPoints();
        }

        [RelayCommand]
        private void ResetSelectedMapLabelSelection()
        {
            if (SelectedMapLabelItems.Count == 0)
            {
                return;
            }

            SelectedMapLabelItems.Clear();
            SaveSelectedMapLabelItemsToStorage();
            StartRefreshSelectedMapPoints();
        }

        private void RefreshSettings()
        {
            Config.MaskWindowConfig.EnsureOverlayMetricItems();
            RecalculateScaleTo1080PRatio();
            RefreshDisplayDpiScale();
            OnPropertyChanged(nameof(Config));
            OnPropertyChanged(nameof(IsOverlayMetricsVisible));
            DrawingStyle = CreateDrawingStyle();

            SyncSelectedMapPointApiProviderFromConfig();
            SyncSelectedHoYoLabLanguageFromConfig();
            LoadHiddenMapPointKeysFromStorage();
            InitMetrics();
        }

        /// <summary>
        /// 当显示器 DPI 发生变化时调用，刷新遮罩 UI 的运行时缩放比例。
        /// </summary>
        [RelayCommand]
        private void OnDpiChanged(double dpiScale)
        {
            DisplayDpiScale = double.IsFinite(dpiScale) && dpiScale > 0 ? dpiScale : 1.0;
        }

        private void RefreshDisplayDpiScale()
        {
            try
            {
                OnDpiChanged(DpiHelper.GetScaleY(_runtimeService.Current?.Window.Handle ?? 0));
            }
            catch
            {
                OnDpiChanged(1.0);
            }
        }

        /// <summary>
        /// 实时获取游戏窗口分辨率，计算相对于 1080P 的缩放比例。
        /// 当游戏窗口句柄短暂无效时，保留上次有效值，避免遮罩文字缩到极小。
        /// </summary>
        private void RecalculateScaleTo1080PRatio()
        {
            // 截图器未启动时没有游戏窗口，保留上次的值
            if (_runtimeService.Current?.Window.Viewport is { Width: > 0, Height: > 0 } gameScreenRect)
            {
                // 取宽高缩放比中的较小值，与 SystemInfo.ScaleTo1080PRatio / GameCaptureRegion.DeriveTo1080P 保持一致
                ScaleTo1080PRatio = Math.Min(gameScreenRect.Width / 1920d, gameScreenRect.Height / 1080d);
            }
        }

        private void SyncSelectedMapPointApiProviderFromConfig()
        {
            var provider = Config.MapMaskConfig.MapPointApiProvider;
            SelectedMapPointApiProviderOption = MapPointApiProviderOptions.FirstOrDefault(x => x.Provider == provider)
                                                ?? MapPointApiProviderOptions.FirstOrDefault();
        }

        partial void OnSelectedMapPointApiProviderOptionChanged(MapPointApiProviderOption? value)
        {
            OnPropertyChanged(nameof(IsHoYoLabProviderSelected));
            if (value == null)
            {
                return;
            }

            _ = SwitchMapPointApiProviderAsync(value.Provider);
        }

        partial void OnSelectedHoYoLabLanguageOptionChanged(MapLanguageOption? value)
        {
            if (value == null)
            {
                return;
            }

            _ = SwitchHoYoLabLanguageAsync(value.Code);
        }

        private void SyncSelectedHoYoLabLanguageFromConfig()
        {
            var lang = HoYoLabMapApiService.NormalizeLanguage(Config.MapMaskConfig.HoYoLabLanguage);
            SelectedHoYoLabLanguageOption = HoYoLabLanguageOptions.FirstOrDefault(x => x.Code == lang)
                                         ?? HoYoLabLanguageOptions.FirstOrDefault();
        }

        private async Task SwitchHoYoLabLanguageAsync(string language)
        {
            try
            {
                var normalized = HoYoLabMapApiService.NormalizeLanguage(language);
                var mapMaskConfig = Config.MapMaskConfig;
                if (mapMaskConfig.HoYoLabLanguage == normalized)
                {
                    return;
                }

                mapMaskConfig.HoYoLabLanguage = normalized;
                if (Config != null)
                {
                    Config.MapMaskConfig.HoYoLabLanguage = normalized;
                }

                if (mapMaskConfig.MapPointApiProvider == MapPointApiProvider.HoYoLab)
                {
                    await ResetAndReloadMapPointPickerAsync();
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "切换HoYoLab语言时发生异常");
            }
        }

        private async Task SwitchMapPointApiProviderAsync(MapPointApiProvider provider)
        {
            try
            {
                var mapMaskConfig = Config.MapMaskConfig;
                if (mapMaskConfig.MapPointApiProvider == provider)
                {
                    return;
                }

                mapMaskConfig.MapPointApiProvider = provider;
                if (Config != null)
                {
                    Config.MapMaskConfig.MapPointApiProvider = provider;
                }

                await ResetAndReloadMapPointPickerAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "切换地图点位来源时发生异常");
            }
        }

        private async Task ResetAndReloadMapPointPickerAsync()
        {
            _mapLabelItemsCts?.Cancel();
            _mapPointListCts?.Cancel();
            PointInfoPopup.Close();

            Interlocked.Increment(ref _mapLabelTreeLoadVersion);
            _isMapLabelTreeLoaded = false;
            MapLabelSearchText = string.Empty;

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                SelectedMapLabelItems.Clear();
                SelectedMapLabelCategory = null;
                MapLabelCategories = [];
                MapLabelItems = [];
                MapPointLabels = [];
                ReplaceMapPoints(Array.Empty<MaskMapPoint>());
            }, DispatcherPriority.Background);

            if (IsMapPointPickerOpen)
            {
                await EnsureLabelTreeLoadedAsync();
            }
        }

        private void InitMetrics()
        {
            if (!_metricsSubscribed)
            {
                _overlayMetricsService.MetricsUpdated += OverlayMetricsServiceOnMetricsUpdated;
                _metricsSubscribed = true;
                OverlayMetricDisplayGroups = _overlayMetricsService.CurrentSnapshot.Groups;
                OverlayMetricsText = _overlayMetricsService.CurrentSnapshot.CombinedText;
            }

            if (Config?.MaskWindowConfig.ShowOverlayMetrics == true
                && Config.MaskWindowConfig.IsOverlayMetricEnabled(OverlayMetricItem.GameFps) == true
                && !_fpsStarted)
            {
                // FPS 由 PresentMon 长任务持续采样，只有用户勾选游戏帧率时才启动，避免无意义后台采样。
                // 之后随截图器的启动 / 停止切换采样的游戏进程
                _fpsStarted = true;
                RestartFpsSampling();
            }

            _overlayMetricsService.Refresh();
        }

        /// <summary>
        /// 截图器启动后：按新绑定的游戏窗口刷新缩放与 DPI，并切换 FPS 采样的进程。
        /// 遮罩窗口可能在绑定完成前就已加载，这里补一次
        /// </summary>
        private void OnRuntimeStarted(object? sender, EventArgs e)
        {
            RecalculateScaleTo1080PRatio();
            RefreshDisplayDpiScale();
            RestartFpsSampling();
        }

        /// <summary>
        /// 截图器停止后：结束 FPS 采样。未绑定就等于没有游戏，不再沿用旧进程
        /// </summary>
        private void OnRuntimeStopped(object? sender, EventArgs e)
        {
            StopFpsSampling();
        }

        /// <summary>
        /// 按当前运行环境的游戏进程重新开始 FPS 采样。用户未开启游戏帧率或截图器未启动时只停止旧会话。
        /// 只在 UI 线程上调用
        /// </summary>
        private void RestartFpsSampling()
        {
            StopFpsSampling();
            var pid = _runtimeService.Current?.Window.ProcessId ?? 0;
            if (!_fpsStarted || pid <= 0)
            {
                return;
            }

            var cts = new CancellationTokenSource();
            _fpsCts = cts;
            var token = cts.Token;
            var previous = _fpsTask;
            _fpsTask = Task.Run(async () =>
            {
                try
                {
                    // PresentMon 的 ETW 会话名固定，等上一轮会话完全退出后再开始
                    await previous;
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }

                    await FpsInspector.StartForeverAsync(new FpsRequest((uint)pid), result =>
                    {
                        // PresentMon 回调在后台线程，只记录最新值，合并后在 UI 线程更新
                        Volatile.Write(ref _pendingFps, $"{result.Fps:0}");
                        _metricsCoalescer.Request();
                        _overlayMetricsService.UpdateGameFps(result.Fps);
                    }, token);
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "游戏帧率采样结束");
                }
            });
        }

        /// <summary>
        /// 停止当前 FPS 采样会话。会话任务只读取取消令牌，取消源在这里直接释放
        /// </summary>
        private void StopFpsSampling()
        {
            var cts = _fpsCts;
            _fpsCts = null;
            if (cts == null)
            {
                return;
            }

            cts.Cancel();
            cts.Dispose();
        }

        private void OverlayMetricsServiceOnMetricsUpdated(object? sender, OverlayMetricsSnapshot snapshot)
        {
            // OverlayMetricsService 可能在计时器线程发布事件：只记录最新快照，不阻塞发布方
            Volatile.Write(ref _pendingMetricsSnapshot, snapshot);
            _metricsCoalescer.Request();
        }

        private void ApplyPendingMetrics()
        {
            var snapshot = Interlocked.Exchange(ref _pendingMetricsSnapshot, null);
            if (snapshot != null)
            {
                OverlayMetricDisplayGroups = snapshot.Groups;
                OverlayMetricsText = snapshot.CombinedText;
            }

            var fps = Interlocked.Exchange(ref _pendingFps, null);
            if (fps != null)
            {
                Fps = fps;
            }
        }

        [RelayCommand]
        private void OnOverlayLayoutCommitted(OverlayLayoutCommittedEventArgs args)
        {
            if (Config == null)
            {
                return;
            }

            if (args.Width <= 0 || args.Height <= 0)
            {
                return;
            }

            if (MaskWindowWidth <= 0 || MaskWindowHeight <= 0)
            {
                return;
            }

            var leftRatio = ToRatio(args.Left, MaskWindowWidth);
            var topRatio = ToRatio(args.Top, MaskWindowHeight);
            var widthRatio = ToRatio(args.Width, MaskWindowWidth);
            var heightRatio = ToRatio(args.Height, MaskWindowHeight);

            switch (args.LayoutKey)
            {
                case "LogTextBox":
                    Config.MaskWindowConfig.LogTextBoxLeftRatio = leftRatio;
                    Config.MaskWindowConfig.LogTextBoxTopRatio = topRatio;
                    Config.MaskWindowConfig.LogTextBoxWidthRatio = widthRatio;
                    Config.MaskWindowConfig.LogTextBoxHeightRatio = heightRatio;
                    break;
                case "StatusList":
                    Config.MaskWindowConfig.StatusListLeftRatio = leftRatio;
                    Config.MaskWindowConfig.StatusListTopRatio = topRatio;
                    Config.MaskWindowConfig.StatusListWidthRatio = widthRatio;
                    Config.MaskWindowConfig.StatusListHeightRatio = heightRatio;
                    break;
                case "Synopsis":
                    Config.MaskWindowConfig.SynopsisLeftRatio = leftRatio;
                    Config.MaskWindowConfig.SynopsisTopRatio = topRatio;
                    Config.MaskWindowConfig.SynopsisWidthRatio = widthRatio;
                    Config.MaskWindowConfig.SynopsisHeightRatio = heightRatio;
                    break;
                case "SkillCd":
                    // 技能冷却计时器只保存相对头像的偏移，大小由缩放配置决定
                    var skillCdConfig = Config.SkillCdConfig;
                    var (offsetX, offsetY) = SkillCdOverlayLayout.ToOffset(
                        new Size(MaskWindowWidth, MaskWindowHeight), new Point(args.Left, args.Top), skillCdConfig.Scale);
                    skillCdConfig.OffsetX = offsetX;
                    skillCdConfig.OffsetY = offsetY;
                    UpdateSkillCdLayout();
                    break;
            }
        }

        [RelayCommand]
        private void OnWindowSizeChanged(Size size)
        {
            MaskWindowWidth = size.Width;
            MaskWindowHeight = size.Height;
            UpdateSkillCdLayout();

            // 游戏分辨率变化时，重新计算 ScaleTo1080PRatio
            // 使日志字号实时适配新的游戏分辨率
            RecalculateScaleTo1080PRatio();
        }

        [RelayCommand]
        private void OnExitOverlayLayoutEditMode()
        {
            if (Config == null)
            {
                return;
            }

            Config.MaskWindowConfig.OverlayLayoutEditEnabled = false;
            _runtimeService.Current?.Window.Activate();
        }

        private static double ToRatio(double value, double baseSize)
        {
            if (double.IsNaN(value) || double.IsNaN(baseSize) || baseSize <= 0)
            {
                return 0;
            }

            var ratio = value / baseSize;
            return ratio switch
            {
                < 0 => 0,
                > 1 => 1,
                _ => ratio
            };
        }

        partial void OnOverlayMetricsTextChanged(string value)
        {
            OnPropertyChanged(nameof(IsOverlayMetricsVisible));
        }

        partial void OnOverlayMetricDisplayGroupsChanged(IReadOnlyList<OverlayMetricDisplayGroup> value)
        {
            OnPropertyChanged(nameof(HasOverlayMetricsText));
            OnPropertyChanged(nameof(IsOverlayMetricsVisible));
        }

        partial void OnIsInBigMapUiChanged(bool value)
        {
            OnPropertyChanged(nameof(IsClickThrough));
            OnPropertyChanged(nameof(IsCrosshairVisible));
            OnPropertyChanged(nameof(IsBigMapMaskVisible));

            if (!value)
            {
                IsMapPointPickerOpen = false;
                PointInfoPopup.Close();
                return;
            }

            RestoreSavedMapPoints();
        }

        /// <summary>
        /// 小地图从没有定位结果变为有结果时，加载已勾选的点位
        /// </summary>
        partial void OnMiniMapViewportChanged(Rect oldValue, Rect newValue)
        {
            if (oldValue.Width <= 0)
            {
                RestoreMapPointsForMiniMap();
            }
        }

        /// <summary>
        /// 小地图需要显示点位时加载已勾选的点位。大地图遮罩关闭时不会进入大地图的加载流程，只能由小地图触发
        /// </summary>
        private void RestoreMapPointsForMiniMap()
        {
            if (Config.MapMaskConfig.MiniMapMaskEnabled && MiniMapViewport.Width > 0)
            {
                RestoreSavedMapPoints();
            }
        }

        /// <summary>
        /// 程序启动后首次需要显示点位时，恢复上次勾选的点位。没有勾选过则不请求数据
        /// </summary>
        private void RestoreSavedMapPoints()
        {
            if (!_isMapLabelTreeLoaded && HasSavedMapLabelSelection())
            {
                _ = EnsureLabelTreeLoadedAsync();
            }
        }

        partial void OnMapLabelSearchTextChanged(string value)
        {
            _ = StartPopulateRightListAsync(SelectedMapLabelCategory, value);
        }

        private async Task EnsureLabelTreeLoadedAsync()
        {
            if (_isMapLabelTreeLoaded || IsMapLabelTreeLoading)
            {
                return;
            }

            var loadVersion = _mapLabelTreeLoadVersion;
            IsMapLabelTreeLoading = true;
            try
            {
                var service = _maskMapPointService;
                if (service == null)
                {
                    MapLabelCategories = [];
                    MapLabelItems = [];
                    SelectedMapLabelCategory = null;
                    return;
                }

                var categories = await service.GetLabelCategoriesAsync();
                if (loadVersion != _mapLabelTreeLoadVersion)
                {
                    return;
                }
                if (categories.Count == 0)
                {
                    MapLabelCategories = [];
                    MapLabelItems = [];
                    SelectedMapLabelCategory = null;
                    return;
                }

                var vms = categories.Select(x => new MapLabelCategoryVm(x)).ToList();
                MapLabelCategories = new ObservableCollection<MapLabelCategoryVm>(vms);
                await SelectMapLabelCategory(MapLabelCategories.FirstOrDefault());
                await RestoreSelectedMapLabelItemsFromStorageAsync();
                _isMapLabelTreeLoaded = true;
                // 加载期间用户可能已经打开选择列表
                _ = RefreshMapLabelPointCountsAsync();
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "加载地图点位树时发生异常");
            }
            finally
            {
                IsMapLabelTreeLoading = false;
                // if (!_isMapLabelTreeLoaded && IsMapPointPickerOpen && loadVersion != _mapLabelTreeLoadVersion)
                // {
                //     _ = EnsureLabelTreeLoadedAsync();
                // }
            }
        }

        /// <summary>
        /// 把选择列表中的点位数刷新为当前地图的数量。选择列表打开时才查询
        /// </summary>
        private async Task RefreshMapLabelPointCountsAsync()
        {
            if (!_isMapLabelTreeLoaded || !IsMapPointPickerOpen)
            {
                return;
            }

            var mapType = _pointsMapType;
            var loadVersion = _mapLabelTreeLoadVersion;
            try
            {
                var counts = await _maskMapPointService.GetPointCountsAsync(mapType);
                // 查询期间切换了地图或数据源，结果作废
                if (mapType != _pointsMapType || loadVersion != _mapLabelTreeLoadVersion)
                {
                    return;
                }

                foreach (var item in MapLabelCategories.SelectMany(x => x.Items))
                {
                    item.PointCount = item.LabelIds.Sum(id => counts.GetValueOrDefault(id));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "查询地图 {MapType} 的点位数时发生异常", mapType);
            }
        }

        private bool HasSavedMapLabelSelection()
        {
            return MapMaskStateStorage.Read(GetMapMaskDataSourceKey()).SelectedLabelItems.Count > 0;
        }

        private async Task RestoreSelectedMapLabelItemsFromStorageAsync()
        {
            var savedItems = MapMaskStateStorage.Read(GetMapMaskDataSourceKey()).SelectedLabelItems;
            if (savedItems.Count == 0)
            {
                return;
            }

            _isRestoringMapMaskState = true;
            try
            {
                SelectedMapLabelItems.Clear();
                foreach (var savedItem in savedItems)
                {
                    var item = FindMapLabelItem(savedItem.Id)
                               ?? new MapLabelItemVm(new MaskMapPointLabel
                               {
                                   LabelId = savedItem.Id,
                                   LabelIds = savedItem.LabelIds ?? [],
                                   ParentId = savedItem.ParentId,
                                   Name = savedItem.Name,
                                   IconUrl = savedItem.IconUrl,
                                   PointCount = savedItem.PointCount
                               });

                    if (SelectedMapLabelItems.Any(x => x.Id == item.Id))
                    {
                        continue;
                    }

                    SelectedMapLabelItems.Add(item);
                    await EnsureIconLoadedAsync(item, CancellationToken.None);
                }
            }
            finally
            {
                _isRestoringMapMaskState = false;
            }

            if (SelectedMapLabelItems.Count > 0)
            {
                StartRefreshSelectedMapPoints();
            }
        }

        private MapLabelItemVm? FindMapLabelItem(string id)
        {
            if (string.IsNullOrWhiteSpace(id))
            {
                return null;
            }

            // 空荧酒馆的合并项以组内最小的物品 ID 为标识，新增地区后标识可能变小，此时按组内包含的 ID 查找
            var items = MapLabelCategories.SelectMany(x => x.Items).ToList();
            return items.FirstOrDefault(x => x.Id == id)
                   ?? items.FirstOrDefault(x => x.LabelIds.Contains(id));
        }

        private void SaveSelectedMapLabelItemsToStorage()
        {
            if (_isRestoringMapMaskState)
            {
                return;
            }

            var selectedItems = SelectedMapLabelItems
                .Select(x => new MapMaskSelectedLabelState
                {
                    Id = x.Id,
                    LabelIds = x.LabelIds.ToList(),
                    ParentId = x.ParentId,
                    Name = x.Name,
                    IconUrl = x.IconUrl,
                    PointCount = x.PointCount
                })
                .ToList();
            MapMaskStateStorage.Update(GetMapMaskDataSourceKey(), state => state.SelectedLabelItems = selectedItems);
        }

        private void StartRefreshSelectedMapPoints()
        {
            var loadVersion = Interlocked.Increment(ref _mapPointsLoadVersion);
            _mapPointListCts?.Cancel();
            _mapPointListCts = new CancellationTokenSource();
            var ct = _mapPointListCts.Token;
            _ = RefreshSelectedMapPointsAsync(_pointsMapType, loadVersion, ct);
        }

        private async Task RefreshSelectedMapPointsAsync(MapTypes mapType, int loadVersion, CancellationToken ct)
        {
            try
            {
                if (loadVersion == _mapPointsLoadVersion)
                {
                    IsMapPointsLoading = true;
                }

                var selectedItems = await Application.Current.Dispatcher.InvokeAsync(
                    () => SelectedMapLabelItems.ToList(),
                    DispatcherPriority.Background);
                ct.ThrowIfCancellationRequested();
                if (selectedItems.Count == 0)
                {
                    await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        MapPointLabels = [];
                        ReplaceMapPoints(Array.Empty<MaskMapPoint>());
                    }, DispatcherPriority.Background);
                    return;
                }

                var service = _maskMapPointService;
                if (service == null)
                {
                    return;
                }

                var selectedModels = selectedItems.Select(x => x.ToModel()).ToList();
                var result = await service.GetPointsAsync(mapType, selectedModels, ct);
                ct.ThrowIfCancellationRequested();

                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    // 排队等待 UI 线程期间可能又切换了地图或勾选，旧结果不能覆盖新点位
                    if (ct.IsCancellationRequested)
                    {
                        return;
                    }

                    MapPointLabels = new ObservableCollection<MaskMapPointLabel>(result.Labels);
                    ReplaceMapPoints(result.Points);
                }, DispatcherPriority.Background);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "刷新地图点位列表时发生异常");
            }
            finally
            {
                if (loadVersion == _mapPointsLoadVersion)
                {
                    IsMapPointsLoading = false;
                }
            }
        }

        private Task StartPopulateRightListAsync(MapLabelCategoryVm? category, string? searchText)
        {
            var loadVersion = Interlocked.Increment(ref _mapLabelItemsLoadVersion);
            _mapLabelItemsCts?.Cancel();
            _mapLabelItemsCts?.Dispose();
            _mapLabelItemsCts = new CancellationTokenSource();
            var ct = _mapLabelItemsCts.Token;
            return PopulateRightListAsync(loadVersion, category, searchText, ct);
        }

        private async Task PopulateRightListAsync(int loadVersion, MapLabelCategoryVm? category, string? searchText, CancellationToken ct)
        {
            try
            {
                if (loadVersion == _mapLabelItemsLoadVersion)
                {
                    IsMapLabelItemsLoading = true;
                }
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (loadVersion == _mapLabelItemsLoadVersion)
                    {
                        MapLabelItems = [];
                    }
                }, DispatcherPriority.Background);

                if (category?.Items == null)
                {
                    return;
                }

                var src = category.Items.AsEnumerable();
                if (!string.IsNullOrWhiteSpace(searchText))
                {
                    var q = searchText.Trim();
                    src = src.Where(x => x.Name.Contains(q, StringComparison.OrdinalIgnoreCase));
                }

                const int batchSize = 24;
                var batch = new List<MapLabelItemVm>(batchSize);

                foreach (var item in src)
                {
                    ct.ThrowIfCancellationRequested();
                    if (loadVersion != _mapLabelItemsLoadVersion)
                    {
                        return;
                    }
                    batch.Add(item);
                    if (batch.Count < batchSize)
                    {
                        continue;
                    }

                    var snapshot = batch.ToArray();
                    batch.Clear();
                    await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        if (loadVersion != _mapLabelItemsLoadVersion)
                        {
                            return;
                        }
                        foreach (var it in snapshot)
                        {
                            MapLabelItems.Add(it);
                        }
                    }, DispatcherPriority.Background);

                    foreach (var it in snapshot)
                    {
                        _ = EnsureIconLoadedAsync(it, ct);
                    }

                    await Task.Delay(1, ct);
                }

                if (batch.Count > 0)
                {
                    var snapshot = batch.ToArray();
                    await Application.Current.Dispatcher.InvokeAsync(() =>
                    {
                        if (loadVersion != _mapLabelItemsLoadVersion)
                        {
                            return;
                        }
                        foreach (var it in snapshot)
                        {
                            MapLabelItems.Add(it);
                        }
                    }, DispatcherPriority.Background);

                    foreach (var it in snapshot)
                    {
                        _ = EnsureIconLoadedAsync(it, ct);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            finally
            {
                if (loadVersion == _mapLabelItemsLoadVersion)
                {
                    IsMapLabelItemsLoading = false;
                }
            }
        }

        private async Task EnsureIconLoadedAsync(MapLabelItemVm item, CancellationToken ct)
        {
            if (item.IconImage != null || string.IsNullOrEmpty(item.IconUrl))
            {
                return;
            }


            try
            {
                await _iconLoadSemaphore.WaitAsync(ct);
                try
                {
                    await item.LoadIconAsync(ct);
                }
                finally
                {
                    _iconLoadSemaphore.Release();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "加载地图点位图标失败");
            }
        }

        [RelayCommand]
        private async Task OnPointClick(MaskMapPointClickArgs? args)
        {
            var point = args?.Point;
            if (point == null || !IsInBigMapUi)
            {
                return;
            }

            UpdatePointInfoPopupPickupState(point);
            await PointInfoPopup.ShowAsync(point, args!.AnchorPosition, ResolvePointTitle(point), IsMapPointHidden(point));
        }

        private string ResolvePointTitle(MaskMapPoint point)
        {
            var labelName = MapPointLabels.FirstOrDefault(x => x.LabelId == point.LabelId)?.Name;
            if (!string.IsNullOrWhiteSpace(labelName))
            {
                return labelName;
            }

            return $"点位 {point.Id}";
        }

        [RelayCommand]
        private Task OnPointRightClick(MaskMapPoint? point)
        {
            ToggleMapPointHidden(point);
            return Task.CompletedTask;
        }

        [RelayCommand]
        private Task OnPointHover(MaskMapPoint? point)
        {
            if (point != null)
            {
                // 悬停逻辑
            }

            return Task.CompletedTask;
        }

        [RelayCommand]
        private void ToggleMapPointHidden(MaskMapPoint? point)
        {
            if (point == null)
            {
                return;
            }

            var key = GetMapPointKey(point);
            if (!_hiddenMapPointIds.Add(key))
            {
                _hiddenMapPointIds.Remove(key);
            }

            ApplyMapPointHiddenStates();
            SaveHiddenMapPointKeysToStorage();
            SyncPointInfoPopupHiddenState();
        }

        [RelayCommand]
        private void HideAllMapPoints()
        {
            if (MapPoints.Count == 0)
            {
                return;
            }

            _hiddenMapPointIds.Clear();
            foreach (var point in MapPoints)
            {
                _hiddenMapPointIds.Add(GetMapPointKey(point));
            }

            ApplyMapPointHiddenStates();
            SaveHiddenMapPointKeysToStorage();
            SyncPointInfoPopupHiddenState();
        }

        [RelayCommand]
        private void ShowAllMapPoints()
        {
            if (_hiddenMapPointIds.Count == 0)
            {
                return;
            }

            _hiddenMapPointIds.Clear();
            ApplyMapPointHiddenStates();
            SaveHiddenMapPointKeysToStorage();
            SyncPointInfoPopupHiddenState();
        }

        private void ReplaceMapPoints(IEnumerable<MaskMapPoint> points)
        {
            LoadHiddenMapPointKeysFromStorage();
            var pointList = points.ToList();
            var provider = Config.MapMaskConfig.MapPointApiProvider;
            var pickupItems = MapPointLabels.ToDictionary(x => x.LabelId, x => MapPickupItem.FromLabel(x, provider)?.Name);
            foreach (var point in pointList)
            {
                point.IsHidden = IsMapPointHidden(point);
                point.PickupItem = pickupItems.GetValueOrDefault(point.LabelId);
            }

            UpdatePickupStates(pointList);
            MapPoints = new ObservableCollection<MaskMapPoint>(pointList);
            NotifyMapPointVisibilityPropertiesChanged();
            SyncPointInfoPopupHiddenState();
        }

        /// <summary>
        /// 拾取记录变化或换了账号后，更新点位的拾取状态并重绘
        /// </summary>
        private void ApplyMapPointPickupStates()
        {
            var pointList = MapPoints.ToList();
            UpdatePickupStates(pointList);
            MapPoints = new ObservableCollection<MaskMapPoint>(pointList);
            UpdatePointInfoPopupPickupState(PointInfoPopup.CurrentPoint);
        }

        /// <summary>
        /// 按当前账号的拾取记录，设置点位是否已拾取
        /// </summary>
        private void UpdatePickupStates(IReadOnlyCollection<MaskMapPoint> points)
        {
            _pickupsByPointId = [];
            if (points.Any(x => x.PickupItem != null))
            {
                try
                {
                    _pickupsByPointId = MapPickupService.Match(_mapPickups.Load(Config.Account), _pointsMapType, points);
                }
                catch (Exception e)
                {
                    _logger.LogWarning(e, "读取拾取记录失败");
                }
            }

            foreach (var point in points)
            {
                point.IsPickedUp = _pickupsByPointId.ContainsKey(point.Id);
            }
        }

        /// <summary>
        /// 手动切换点位的拾取标记：标记时在点位的位置新增一条记录，取消时删除对应到该点位的全部记录
        /// </summary>
        private void ToggleMapPointPickedUp(MaskMapPoint? point)
        {
            if (point?.PickupItem == null)
            {
                return;
            }

            try
            {
                if (_pickupsByPointId.TryGetValue(point.Id, out var records))
                {
                    _mapPickups.Remove(Config.Account, records);
                }
                else
                {
                    _mapPickups.Add(Config.Account, new MapPickupRecord(point.PickupItem, _pointsMapType,
                        [new MapPickupPosition(point.GameX, point.GameY)], DateTimeOffset.Now));
                }
            }
            catch (Exception e)
            {
                _logger.LogError(e, "保存拾取标记失败");
            }
        }

        /// <summary>
        /// 更新点位详情弹窗中的拾取状态，以及同类点位的拾取数量
        /// </summary>
        private void UpdatePointInfoPopupPickupState(MaskMapPoint? point)
        {
            if (point == null)
            {
                return;
            }

            var sameItemPoints = MapPoints.Where(x => x.PickupItem == point.PickupItem).ToList();
            PointInfoPopup.CanMarkPickup = point.PickupItem != null;
            PointInfoPopup.IsCurrentPointPickedUp = _pickupsByPointId.ContainsKey(point.Id);
            PointInfoPopup.PickupSummary = $"{sameItemPoints.Count(x => x.IsPickedUp)}/{sameItemPoints.Count}";
        }

        private void ApplyMapPointHiddenStates()
        {
            var pointList = MapPoints.ToList();
            foreach (var point in pointList)
            {
                point.IsHidden = IsMapPointHidden(point);
            }

            MapPoints = new ObservableCollection<MaskMapPoint>(pointList);
            NotifyMapPointVisibilityPropertiesChanged();
        }

        private bool IsMapPointHidden(MaskMapPoint point)
        {
            return _hiddenMapPointIds.Contains(GetMapPointKey(point));
        }

        private string GetMapPointKey(MaskMapPoint point)
        {
            var mapMaskConfig = Config.MapMaskConfig;
            var provider = mapMaskConfig.MapPointApiProvider.ToString();
            if (mapMaskConfig.MapPointApiProvider != MapPointApiProvider.HoYoLab)
            {
                return $"{provider}:{point.Id}";
            }

            var language = HoYoLabMapApiService.NormalizeLanguage(mapMaskConfig.HoYoLabLanguage);
            return $"{provider}:{language}:{point.Id}";
        }

        private string GetMapMaskDataSourceKey()
        {
            var mapMaskConfig = Config.MapMaskConfig;
            var provider = mapMaskConfig.MapPointApiProvider.ToString();
            if (mapMaskConfig.MapPointApiProvider != MapPointApiProvider.HoYoLab)
            {
                return provider;
            }

            var language = HoYoLabMapApiService.NormalizeLanguage(mapMaskConfig.HoYoLabLanguage);
            return $"{provider}_{language}";
        }

        private void LoadHiddenMapPointKeysFromStorage()
        {
            _hiddenMapPointIds.Clear();

            var keys = MapMaskStateStorage.Read(GetMapMaskDataSourceKey()).HiddenMapPointKeys;
            foreach (var key in keys)
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    _hiddenMapPointIds.Add(key);
                }
            }
        }

        private void SaveHiddenMapPointKeysToStorage()
        {
            if (_isRestoringMapMaskState)
            {
                return;
            }

            var hiddenMapPointKeys = _hiddenMapPointIds
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();
            MapMaskStateStorage.Update(GetMapMaskDataSourceKey(), state => state.HiddenMapPointKeys = hiddenMapPointKeys);
        }

        private void SyncPointInfoPopupHiddenState()
        {
            var currentPoint = PointInfoPopup.CurrentPoint;
            if (currentPoint != null)
            {
                PointInfoPopup.SetHiddenState(IsMapPointHidden(currentPoint));
            }
        }

        partial void OnMapPointsChanged(ObservableCollection<MaskMapPoint> value)
        {
            NotifyMapPointVisibilityPropertiesChanged();
        }

        private void NotifyMapPointVisibilityPropertiesChanged()
        {
            OnPropertyChanged(nameof(MapPointTotalCount));
            OnPropertyChanged(nameof(VisibleMapPointCount));
            OnPropertyChanged(nameof(HiddenMapPointCount));
            OnPropertyChanged(nameof(HasMapPoints));
            OnPropertyChanged(nameof(HasHiddenMapPoints));
            OnPropertyChanged(nameof(MapPointVisibilitySummary));
        }
    }

    public partial class MapLabelCategoryVm : ObservableObject
    {
        public string Id { get; }
        public string Name { get; }
        public string IconUrl { get; }
        public ObservableCollection<MapLabelItemVm> Items { get; }

        public MapLabelCategoryVm(MaskMapPointLabel category)
        {
            Id = category.LabelId;
            Name = category.Name;
            IconUrl = category.IconUrl;
            Items = new ObservableCollection<MapLabelItemVm>((category.Children ?? Array.Empty<MaskMapPointLabel>()).Select(x => new MapLabelItemVm(x)));
        }
    }

    public partial class MapLabelItemVm : ObservableObject
    {
        public string Id { get; }
        public IReadOnlyList<string> LabelIds { get; }
        public string Name { get; }
        public string IconUrl { get; }
        public string ParentId { get; }

        /// <summary>
        /// 当前地图上的点位数
        /// </summary>
        [ObservableProperty] private int _pointCount;

        [ObservableProperty] private ImageSource? _iconImage;

        public MapLabelItemVm(MaskMapPointLabel item)
        {
            Id = item.LabelId;
            LabelIds = item.LabelIds is { Count: > 0 } ? item.LabelIds : new[] { item.LabelId };
            Name = item.Name;
            IconUrl = item.IconUrl;
            PointCount = item.PointCount;
            ParentId = item.ParentId;
        }

        public MaskMapPointLabel ToModel()
        {
            return new MaskMapPointLabel
            {
                LabelId = Id,
                LabelIds = LabelIds,
                ParentId = ParentId,
                Name = Name,
                IconUrl = IconUrl,
                PointCount = PointCount
            };
        }

        public async Task LoadIconAsync(CancellationToken ct)
        {
            if (IconImage != null || string.IsNullOrEmpty(IconUrl))
            {
                return;
            }

            var img = await MapIconImageCache.GetAsync(IconUrl, ct);
            if (img == null)
            {
                return;
            }

            await Application.Current.Dispatcher.InvokeAsync(() => { IconImage = img; }, DispatcherPriority.Background);
        }
    }
}
