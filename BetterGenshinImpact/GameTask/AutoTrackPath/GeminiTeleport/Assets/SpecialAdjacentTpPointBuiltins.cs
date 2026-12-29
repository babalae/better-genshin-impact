using System.Collections.Generic;

namespace BetterGI.Plugin.GeminiTeleport;

/// <summary>
/// 内置特殊相邻传送点清单（手动维护与 tp.json 近邻分析条目）。
/// </summary>
public static class SpecialAdjacentTpPointBuiltins
{
    public static readonly IReadOnlyList<SpecialAdjacentTpPoint> List = new List<SpecialAdjacentTpPoint>
    {
        new() { X = -796.32, Y = 1037.22 }, // 雪山
        new() { X = 1184.09, Y = 622.63 },
        new() { X = 3383.84, Y = 2692.99 }, // E045 枫丹卡布狄斯堡
        new() { X = -2469.92, Y = 4300.78 }, // 莫尔泰区
        new() { X = 3887.81, Y = 1235.82 }, // 佩可莉镇
        new() { X = 2777.39, Y = 1525.53 }, // 赤望台
        new() { X = 9605.335, Y = -1852.241 },
        new() { X = 828.93, Y = -582.76 },
        new() { X = 522.56, Y = 528.84 }, // ZB006 璃月层岩地下无名遗迹
        new() { X = 117.9796, Y = 2651.545 }, // 传送锚点(蒙德) 最近邻 14.0
        new() { X = 131.9534, Y = 2651.928 }, // 深入风龙废墟(蒙德) 最近邻 14.0
        new() { X = -825.87, Y = 1039.45 }, // 芬德尼尔之顶(蒙德) 最近邻 29.8
        new() { X = -4378.864, Y = -2501.427 }, // 传送锚点(稻妻) 最近邻 30.5
        new() { X = -4404.72, Y = -2485.26 }, // 梦想乐土之殁(稻妻) 最近邻 30.5
        new() { X = 9691.779, Y = -1624.362 }, // 传送锚点(纳塔) 最近邻 30.8
        new() { X = 9709.071, Y = -1649.9 }, // 曜石图腾柱·「烟谜主」(纳塔) 最近邻 30.8
        new() { X = 9724.226, Y = 5445.849 }, // 传送锚点(挪德卡莱) 最近邻 35.7
        new() { X = 9715.974, Y = 5480.602 }, // 「聚所·魔女的花园」(挪德卡莱) 最近邻 35.7
        new() { X = 9643.603, Y = -1857.9 }, // 传送锚点(纳塔) 最近邻 38.7
    };
}
