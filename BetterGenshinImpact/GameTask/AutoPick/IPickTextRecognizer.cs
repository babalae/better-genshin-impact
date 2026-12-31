using OpenCvSharp;

namespace BetterGenshinImpact.GameTask.AutoPick;

/// <summary>
/// 自动拾取的文字识别，也是可插拔能力“拾取文字识别”：内置实现使用全局 OCR，插件可以提供专门训练的模型（如 Yap）。
/// 只用于识别当前选中行的文字；滚轮拾取要对比多行的结果，固定使用内置实现。
/// </summary>
/// <remarks>
/// 自动拾取触发器在截图循环中逐帧同步调用，耗时会直接拖慢触发器。可能有多个截图会话，实现必须线程安全。
/// 实现的构造函数可以加载模型，实例在被切换后、进行中的调用结束时释放。
/// </remarks>
[Pluggable("pick_text", "拾取文字识别", Description = "自动拾取识别拾取键旁边的文字使用的模型。")]
public interface IPickTextRecognizer
{
    /// <summary>
    /// 识别拾取键右侧的一行文字。
    /// </summary>
    /// <param name="textMat">
    /// 文字区域的 BGR 图像，范围由自动拾取的文字偏移配置决定，尺寸随画面缩放；文字靠左，右侧可能有大片背景。
    /// 图像是截图的一部分，由调用方持有，只能读取，不能修改或在调用结束后保留。
    /// </param>
    /// <returns>识别到的原始文字，不需要清理无效字符；没有文字时返回空字符串。</returns>
    string Recognize(Mat textMat);
}
