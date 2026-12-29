using BetterGenshinImpact.GameTask.AutoFishing;
using BetterGenshinImpact.GameTask.AutoFishing.Model;
using BetterGenshinImpact.GameTask.Model.Area;
using BetterGenshinImpact.GameTask.Model.Area.Converter;
using BetterGenshinImpact.Helpers.Extensions;
using CsTrees;
using CsTrees.Blackboard;
using Microsoft.Extensions.Time.Testing;
using OpenCvSharp;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoFishingTests
{
    public partial class BehavioursTests
    {
        [Fact]
        /// <summary>
        /// 测试识别数量不足的鱼饵，由于图标变灰，识别应失败
        /// </summary>
        public void FindBaitTest_RecognitionShouldFail()
        {
            //
            Mat mat = new Mat(@$"..\..\..\Assets\AutoFishing\202509141339218213_ChooseBait.png");
            var imageRegion = new ImageRegion(mat, 0, 0, new DesktopRegion(), converter: new ScaleConverter(1d));

            FakeSystemInfo systemInfo = new FakeSystemInfo(new Vanara.PInvoke.RECT(0, 0, mat.Width, mat.Height), 1);

            //
            ChooseBait sut = new ChooseBait("-", new FakeLogger(), systemInfo, new FakeInputChannel(), itemRecognizer, new Blackboard());
            var result = sut.FindBait(imageRegion).OrderBy(r => r.Item1.X).ToArray();

            //
            Assert.Equal(3, result.Length);
            Assert.Equal(BaitType.FruitPasteBait.GetDescription(), result[0].Item2);
            Assert.Equal(BaitType.BerryBait.GetDescription(), result[1].Item2);
            Assert.Null(result[2].Item2);
        }

        [Theory]
        [InlineData(@"20250225101300361_ChooseBait_Succeeded.png", new string[] { "medaka", "butterflyfish", "butterflyfish", "pufferfish" }, 1029)]
        [InlineData(@"20250226161354285_ChooseBait_Succeeded.png", new string[] { "medaka" }, 820)]  // 不稳定的测试用例，因未学习被照亮的场景
        [InlineData(@"202503160917566615@900p.png", new string[] { "pufferfish" }, 1169)]
        [InlineData(@"202509141339218213_ChooseBait.png", new string[] { "axehead" }, 960)]
        [InlineData(@"202509141339218213_ChooseBait.png", new string[] { "mauler shark", "crystal eye", "medaka", "medaka", "medaka" }, 820)]
        /// <summary>
        /// 测试各种选取鱼饵，结果为成功，并且依次点击了目标鱼饵、空白处、确认按钮
        /// </summary>
        /// <param name="baitCenterX">目标鱼饵卡片中心的横坐标，人工在截图上标注，换算为 1080p</param>
        public async Task ChooseBaitTest_VariousBait_ShouldSuccess(string screenshot1080p, IEnumerable<string> fishNames, int baitCenterX)
        {
            //
            Mat mat = new Mat(@$"..\..\..\Assets\AutoFishing\{screenshot1080p}");
            if (screenshot1080p == "202509141339218213_ChooseBait.png")
            {
                // 这张截图来自“钓鱼准备”界面，对话框背后变灰的“开始钓鱼”会被识别成确认按钮。
                // 实际选鱼饵时已进入钓鱼模式，画面上没有这个按钮，所以先涂白
                mat.Rectangle(new Rect(1273, 980, 453, 74), Scalar.White, -1);
            }
            var desktop = new FakeDesktopRegion(mat.Width, mat.Height);
            var imageRegion = new ImageRegion(mat, 0, 0, desktop, converter: new ScaleConverter(1d));

            FakeSystemInfo systemInfo = new FakeSystemInfo(new Vanara.PInvoke.RECT(0, 0, mat.Width, mat.Height), 1);

            CsTrees.Blackboard.Blackboard blackboard = new CsTrees.Blackboard.Blackboard();
            var access = blackboard.GrantWrite<Fishpond>(null!, "Fishpond");
            access.Set(new Fishpond(fishNames.Select(n => new OneFish(n, default, 0)).ToList()));

            //
            var sut = new AutoFishingBuilder()
                .WithBlackboard(blackboard)
                    .Sequence("用例", false)
                        .SetSleep("设置sleep方法", _ => { })
                        .LeafWithBlackboard(bb => new ScreenshotQueue("用例", [imageRegion, imageRegion], bb!))
                        .ChooseBait("-", new FakeLogger(), systemInfo, new FakeInputChannel(), itemRecognizer)
                    .End()
                .End()
                .Build();

            Status actual = await sut.TickOnce();

            //
            Assert.Equal(Status.Running, actual);

            //
            actual = await sut.TickOnce();

            //
            Assert.Equal(Status.Success, actual);
            AssertBaitChosenByClicks(desktop.Clicks, mat, baitCenterX);
        }

        /// <summary>
        /// 断言选鱼饵时依次点击了目标鱼饵、空白处、确认按钮，且没有多余的点击
        /// </summary>
        /// <param name="clicks">记录到的点击位置，截图坐标</param>
        /// <param name="mat">截图</param>
        /// <param name="baitCenterX">目标鱼饵卡片中心的横坐标（1080p）</param>
        private static void AssertBaitChosenByClicks(IEnumerable<Point> clicks, Mat mat, int baitCenterX)
        {
            // 以下范围都是人工在截图上标注的 1080p 坐标，其他分辨率的点击位置先换算再比较
            double scale = 1080d / mat.Height;
            Assert.Collection(clicks.Select(p => new Point((int)(p.X * scale), (int)(p.Y * scale))),
                p => AssertInside("目标鱼饵的图标", new Rect(baitCenterX - 40, 475, 80, 80), p),    // 相邻卡片间距约 139，不会误判成旁边的鱼饵
                p => AssertInside("鱼饵右上方的空白处", new Rect(1240, 345, 150, 80), p),
                p => AssertInside("确认按钮", new Rect(979, 727, 370, 63), p));
        }

        /// <summary>
        /// 断言点击位置在指定范围内
        /// </summary>
        private static void AssertInside(string target, Rect expected, Point actual)
        {
            Assert.True(expected.Contains(actual), $"应点击{target} {expected}，实际点击 {actual}");
        }

        [Theory]
        [InlineData(@"20250226161354285_ChooseBait_Succeeded.png", new string[] { "koi" })]
        [InlineData(@"202509141339218213_ChooseBait.png", new string[] { "mauler shark", "crystal eye" })]
        /// <summary>
        /// 测试各种选取鱼饵，结果为失败
        /// </summary>
        public async Task ChooseBaitTest_VariousBait_ShouldFail(string screenshot1080p, IEnumerable<string> fishNames)
        {
            //
            Mat mat = new Mat(@$"..\..\..\Assets\AutoFishing\{screenshot1080p}");
            var desktop = new FakeDesktopRegion(mat.Width, mat.Height);
            var imageRegion = new ImageRegion(mat, 0, 0, desktop, converter: new ScaleConverter(1d));

            FakeSystemInfo systemInfo = new FakeSystemInfo(new Vanara.PInvoke.RECT(0, 0, mat.Width, mat.Height), 1);

            CsTrees.Blackboard.Blackboard blackboard = new CsTrees.Blackboard.Blackboard();
            var fishpondAccess = blackboard.GrantWrite<Fishpond>(null!, "Fishpond");
            fishpondAccess.Set(new Fishpond(fishNames.Select(n => new OneFish(n, default, 0)).ToList()));
            var selectedBaitAccess = blackboard.GrantRead<BaitType?>(null!, "SelectedBait");
            var chooseBaitUIOpeningAccess = blackboard.GrantRead<bool>(null!, "ChooseBaitUIOpening");

            DateTimeOffset dateTime = new DateTimeOffset(2025, 2, 26, 16, 13, 54, 285, TimeSpan.FromHours(8));
            FakeTimeProvider fakeTimeProvider = new FakeTimeProvider(dateTime);

            //
            var sut = new AutoFishingBuilder()
                .WithBlackboard(blackboard)
                    .Sequence("用例", false)
                        .SetSleep("设置sleep方法", _ => { })
                        .LeafWithBlackboard(bb => new ScreenshotQueue("用例", [imageRegion, imageRegion, imageRegion], bb!))
                        .ChooseBait("-", new FakeLogger(), systemInfo, new FakeInputChannel(), itemRecognizer, fakeTimeProvider)
                    .End()
                .End()
                .Build();

            Status actual = await sut.TickOnce();

            //
            Assert.False(selectedBaitAccess.Exists());
            Assert.True(chooseBaitUIOpeningAccess.Get());
            Assert.Equal(Status.Running, actual);

            //
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(1));

            //
            actual = await sut.TickOnce();

            //
            Assert.True(selectedBaitAccess.Exists());
            Assert.True(chooseBaitUIOpeningAccess.Get());
            Assert.Equal(Status.Running, actual);

            //
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(3));

            //
            actual = await sut.TickOnce();

            //
            Assert.Null(selectedBaitAccess.Get());
            Assert.False(chooseBaitUIOpeningAccess.Get());
            Assert.Equal(Status.Failure, actual);
            Assert.Empty(desktop.Clicks);
        }

        /// <summary>
        /// 测试选鱼饵失败若干次，失败列表应符合预期
        /// 这个测试侧重连续选鱼饵失败、两次选鱼饵失败之间穿插一次选鱼饵成功的情况
        /// </summary>
        [Fact]
        public async Task ChooseBaitTest_AllBaitIgnored_Case1_FailureListShouldBeExpected()
        {
            //
            Mat mat = new Mat(@$"..\..\..\Assets\AutoFishing\20250226161354285_ChooseBait_Succeeded.png");
            var desktop = new FakeDesktopRegion(mat.Width, mat.Height);
            var imageRegion = new ImageRegion(mat, 0, 0, desktop, converter: new ScaleConverter(1d));

            FakeSystemInfo systemInfo = new FakeSystemInfo(new Vanara.PInvoke.RECT(0, 0, mat.Width, mat.Height), 1);

            CsTrees.Blackboard.Blackboard blackboard = new CsTrees.Blackboard.Blackboard();
            var fishpondAccess = blackboard.GrantWrite<Fishpond>(null!, "Fishpond");
            IEnumerable<string> fishNames = new string[] { "sunfish", "koi", "koi head", "medaka" };
            fishpondAccess.Set(new Fishpond(fishNames.Select(n => new OneFish(n, default, 0)).ToList()));
            var selectedBaitAccess = blackboard.GrantRead<BaitType?>(null!, "SelectedBait");
            var chooseBaitFailuresAccess = blackboard.GrantRead<List<BaitType>>(null!, "ChooseBaitFailures");
            var abortAccess = blackboard.GrantRead<bool>(null!, "Abort");

            DateTimeOffset dateTime = new DateTimeOffset(2025, 2, 26, 16, 13, 54, 285, TimeSpan.FromHours(8));
            FakeTimeProvider fakeTimeProvider = new FakeTimeProvider(dateTime);

            #region 第1次失败
            //
            var sut = new AutoFishingBuilder()
                .WithBlackboard(blackboard)
                    .Sequence("用例", false)
                        .SetSleep("设置sleep方法", _ => { })
                        .LeafWithBlackboard(bb => new ScreenshotQueue("用例", Enumerable.Repeat(imageRegion, 10), bb!))
                        .ChooseBait("-", new FakeLogger(), systemInfo, new FakeInputChannel(), itemRecognizer, fakeTimeProvider)
                    .End()
                .End()
                .Build();

            await sut.TickOnce();
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(3));
            Status actual = await sut.TickOnce();

            //
            Assert.Null(selectedBaitAccess.Get());
            Assert.Equal(Status.Failure, actual);
            Assert.Single(chooseBaitFailuresAccess.Get().Where(f => f == BaitType.FakeFlyBait));
            #endregion

            #region 第2次失败
            //
            //blackboard.Clear();
            fishpondAccess.Set(new Fishpond(fishNames.Select(n => new OneFish(n, default, 0)).ToList()));
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(10));

            //
            await sut.TickOnce();
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(13));
            actual = await sut.TickOnce();

            //
            Assert.Null(selectedBaitAccess.Get());
            Assert.Equal(Status.Failure, actual);
            Assert.Equal(2, chooseBaitFailuresAccess.Get().Where(f => f == BaitType.FakeFlyBait).Count());
            Assert.False(abortAccess.Exists());
            #endregion

            #region medaka受到遮挡，第3次失败
            //
            //blackboard.Clear();
            fishNames = new string[] { "koi", "koi head", "sunfish" };
            fishpondAccess.Set(new Fishpond(fishNames.Select(n => new OneFish(n, default, 0)).ToList()));

            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(20));

            //
            await sut.TickOnce();
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(23));
            actual = await sut.TickOnce();

            //
            Assert.Null(selectedBaitAccess.Get());
            Assert.Equal(Status.Failure, actual);
            Assert.Single(chooseBaitFailuresAccess.Get().Where(f => f == BaitType.SpinelgrainBait));
            Assert.Empty(desktop.Clicks);    // 前3次都失败，不应点击任何鱼饵
            #endregion

            #region sunfish受到遮挡，medaka再次出现，第4次成功，并钓起medaka
            //
            //blackboard.Clear();
            fishNames = new string[] { "koi", "koi head", "medaka" };
            fishpondAccess.Set(new Fishpond(fishNames.Select(n => new OneFish(n, default, 0)).ToList()));
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(30));

            //
            await sut.TickOnce();
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(33));
            actual = await sut.TickOnce();

            //
            Assert.True(selectedBaitAccess.Exists());    // todo 更新用例
            Assert.Equal(Status.Success, actual);
            Assert.Single(chooseBaitFailuresAccess.Get().Where(f => f == BaitType.SpinelgrainBait));
            AssertBaitChosenByClicks(desktop.Clicks, mat, 820);    // medaka 对应的果酿饵
            desktop.Clicks.Clear();
            #endregion

            #region sunfish再次出现，第5次失败
            //
            //blackboard.Clear();
            fishNames = new string[] { "koi", "koi head", "sunfish" };
            fishpondAccess.Set(new Fishpond(fishNames.Select(n => new OneFish(n, default, 0)).ToList()));
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(40));

            //
            await sut.TickOnce();
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(43));
            actual = await sut.TickOnce();

            //
            Assert.Null(selectedBaitAccess.Get());
            Assert.Equal(Status.Failure, actual);
            Assert.Equal(2, chooseBaitFailuresAccess.Get().Where(f => f == BaitType.SpinelgrainBait).Count());
            Assert.Empty(desktop.Clicks);
            #endregion
        }

        /// <summary>
        /// 测试选鱼饵失败若干次，失败列表应符合预期
        /// 这个测试侧重两种鱼饵交替失败的情况
        /// </summary>
        [Fact]
        public async Task ChooseBaitTest_AllBaitIgnored_Case2_FailureListShouldBeExpected()
        {
            //
            Mat mat = new Mat(@$"..\..\..\Assets\AutoFishing\20250226161354285_ChooseBait_Succeeded.png");
            var desktop = new FakeDesktopRegion(mat.Width, mat.Height);
            var imageRegion = new ImageRegion(mat, 0, 0, desktop, converter: new ScaleConverter(1d));

            FakeSystemInfo systemInfo = new FakeSystemInfo(new Vanara.PInvoke.RECT(0, 0, mat.Width, mat.Height), 1);

            CsTrees.Blackboard.Blackboard blackboard = new CsTrees.Blackboard.Blackboard();
            var fishpondAccess = blackboard.GrantWrite<Fishpond>(null!, "Fishpond");
            IEnumerable<string> fishNames = new string[] { "koi", "koi head", "sunfish" };
            fishpondAccess.Set(new Fishpond(fishNames.Select(n => new OneFish(n, default, 0)).ToList()));
            var selectedBaitAccess = blackboard.GrantRead<BaitType?>(null!, "SelectedBait");
            var chooseBaitFailuresAccess = blackboard.GrantRead<List<BaitType>>(null!, "ChooseBaitFailures");
            var abortAccess = blackboard.GrantRead<bool>(null!, "Abort");

            DateTimeOffset dateTime = new DateTimeOffset(2025, 2, 26, 16, 13, 54, 285, TimeSpan.FromHours(8));
            FakeTimeProvider fakeTimeProvider = new FakeTimeProvider(dateTime);

            #region 第1次失败
            //
            var sut = new AutoFishingBuilder()
                .WithBlackboard(blackboard)
                    .Sequence("用例", false)
                        .SetSleep("设置sleep方法", _ => { })
                        .LeafWithBlackboard(bb => new ScreenshotQueue("用例", Enumerable.Repeat(imageRegion, 8), bb!))
                        .ChooseBait("-", new FakeLogger(), systemInfo, new FakeInputChannel(), itemRecognizer, fakeTimeProvider)
                    .End()
                .End()
                .Build();

            await sut.TickOnce();
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(3));
            var actual = await sut.TickOnce();

            //
            Assert.Null(selectedBaitAccess.Get());
            Assert.Equal(Status.Failure, actual);
            Assert.Single(chooseBaitFailuresAccess.Get().Where(f => f == BaitType.FakeFlyBait));
            #endregion

            #region koi受到遮挡，第2次失败
            //
            fishNames = new string[] { "sunfish" };
            fishpondAccess.Set(new Fishpond(fishNames.Select(n => new OneFish(n, default, 0)).ToList()));
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(10));

            //
            await sut.TickOnce();
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(13));
            actual = await sut.TickOnce();

            //
            Assert.Null(selectedBaitAccess.Get());
            Assert.Equal(Status.Failure, actual);
            Assert.Single(chooseBaitFailuresAccess.Get().Where(f => f == BaitType.SpinelgrainBait));
            Assert.False(abortAccess.Exists());
            #endregion

            #region koi再次出现，第3次失败
            //
            fishNames = new string[] { "koi", "koi head", "sunfish" };
            fishpondAccess.Set(new Fishpond(fishNames.Select(n => new OneFish(n, default, 0)).ToList()));
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(20));

            //
            await sut.TickOnce();
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(23));
            actual = await sut.TickOnce();

            //
            Assert.Null(selectedBaitAccess.Get());
            Assert.Equal(Status.Failure, actual);
            Assert.Equal(2, chooseBaitFailuresAccess.Get().Where(f => f == BaitType.FakeFlyBait).Count());
            #endregion

            #region 第4次失败
            //
            fishNames = new string[] { "koi", "koi head", "sunfish" };
            fishpondAccess.Set(new Fishpond(fishNames.Select(n => new OneFish(n, default, 0)).ToList()));
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(40));

            //
            await sut.TickOnce();
            fakeTimeProvider.SetUtcNow(dateTime.AddSeconds(43));
            actual = await sut.TickOnce();

            //
            Assert.Null(selectedBaitAccess.Get());
            Assert.Equal(Status.Failure, actual);
            Assert.Equal(2, chooseBaitFailuresAccess.Get().Where(f => f == BaitType.SpinelgrainBait).Count());
            Assert.Empty(desktop.Clicks);
            #endregion
        }
    }
}
