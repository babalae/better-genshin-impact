using System.Diagnostics;
using BetterGenshinImpact.Core.Recognition.OCR;
using BetterGenshinImpact.Core.Recognition.OpenCv;
using OpenCvSharp;

namespace BetterGenshinImpact.Test.Simple;

public class OcrTest
{
    public static void TestYap()
    {
        // Yap 拾取文字识别已移入插件 yap_pick（bettergi-plugins 仓库），以下为旧的调用方式
        // Mat mat = Cv2.ImRead(@"E:\HuiTask\更好的原神\临时文件\fuben_jueyuan.png");
        // var text = TextInferenceFactory.Pick.Inference(TextInferenceFactory.PreProcessForInference(mat));
        // Debug.WriteLine(text);
        //
        // Mat mat2 = Cv2.ImRead(@"E:\HuiTask\更好的原神\临时文件\fuben_jueyuan.png");
        // var text2 = OcrFactory.Paddle.Ocr(mat2);
        // Debug.WriteLine(text2);
    }


}
