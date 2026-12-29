using BetterGenshinImpact.GameTask.Model.Area;
using OpenCvSharp;

namespace BetterGenshinImpact.UnitTest.GameTaskTests.AutoFishingTests
{
    /// <summary>
    /// 不产生实际鼠标操作的桌面区域，只记录点击位置。
    /// 作为截图区域树的根传入后，从截图派生的所有区域的点击都会记录在这里
    /// </summary>
    internal class FakeDesktopRegion(int width, int height) : DesktopRegion(width, height)
    {
        /// <summary>
        /// 按先后顺序记录的点击位置，坐标原点为截图左上角
        /// </summary>
        public List<Point> Clicks { get; } = [];

        /// <summary>
        /// 记录矩形中心，不点击
        /// </summary>
        public override void DesktopRegionClick(int x, int y, int w, int h) => Clicks.Add(new Point(x + w / 2, y + h / 2));

        /// <summary>
        /// 不移动鼠标
        /// </summary>
        public override void DesktopRegionMove(int x, int y, int w, int h)
        {
        }
    }
}
