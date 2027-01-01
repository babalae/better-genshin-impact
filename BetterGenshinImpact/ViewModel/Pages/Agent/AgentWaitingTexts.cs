using BetterGenshinImpact.Helpers;
using System;

namespace BetterGenshinImpact.ViewModel.Pages.Agent;

/// <summary>执行某些操作时的文案。</summary>
/// <param name="Operations">操作 ID，或几个操作共同的开头，例如“logs.”。</param>
/// <param name="Texts">文案，随机显示其中一句。</param>
/// <param name="OnlyWhileRunning">做完后是否立即换掉；否则助手查看结果、想下一步时仍然显示。</param>
public sealed record AgentOperationTexts(string[] Operations, string[] Texts, bool OnlyWhileRunning = false);

/// <summary>某个时段或节日的文案。</summary>
/// <param name="IsNow">按本机时间判断现在是否合适。</param>
/// <param name="Text">文案。</param>
public sealed record AgentOccasionText(Func<DateTime, bool> IsNow, string Text);

/// <summary>
/// 等待助手回复时的文案，取材于绮良良、原神和本软件。增删文案和场景只改这个文件，怎样挑选和更换见 <see cref="AgentWaitingHint"/>。
/// 写文案时注意：不要让人误以为正在操作游戏或消耗资源，例如“正在传送”“正在祈愿”；一句不超过 20 个字，句尾不加省略号。
/// </summary>
public static class AgentWaitingTexts
{
    /// <summary>思考中，没有更具体的场景时使用。</summary>
    public static readonly string[] Thinking =
    [
        // 绮良良
        "让我看看订单",
        "正在核对收货地址",
        "好奇包裹里是什么，忍住没拆",
        "钻进箱子里想一想",
        "两条尾巴，两种思路",
        "尾巴晃了两下，有点头绪了",
        "趴在屋檐上想一会儿",
        "偷偷磨一下爪子",
        "盯上一只团雀……回来了，继续想",
        "问题有点烫，晾一晾",
        "推开一盘黄油蟹蟹，继续想",
        // 原神
        "问了派蒙，派蒙也不知道",
        "以普遍理性而论……",
        "开着元素视野找思路",
        "正在翻阅世界树",
        "正在转方碑，还差一面",
        "跟着仙灵走，应该快到了",
        "教令院正在审这个思路",
        "等体力条回满",
        // BetterGI
        "自动思考：已开启",
        "正在自动拾取灵感",
        "剧情可以跳过，思考不行",
        "答案咬钩了，正在收线",
        "正在模板匹配一个好答案",
        "正在给思路规划追踪路线",
        "没有掷骰子，真的在想"
    ];

    /// <summary>执行操作时，按顺序使用第一个符合的。没有列出的操作使用 <see cref="Thinking"/>；删除、关闭游戏等操作不显示文案。</summary>
    public static readonly AgentOperationTexts[] Operations =
    [
        // 查日志
        new(["logs."],
        [
            "正在查物流记录",
            "看看快递是在哪一站丢的",
            "顺着日志往回嗅",
            "请了鹿野院平藏来看日志",
            "正在还原案发现场",
            "日志不会说谎，就是话有点多"
        ]),
        // 翻源码
        new(["code."],
        [
            "钻进源码里了，只剩尾巴在外面",
            "拆开包装，看看里面怎么写的",
            "在智慧宫翻源码",
            "顺着调用关系往上爬，爪子抓稳",
            "正在拜读作者的注释",
            "看看自己是怎么被写出来的"
        ]),
        // 看游戏画面
        new(["screen.", "runtime.screenshot"],
        [
            "瞳孔放大，正在看画面",
            "扒着屏幕看一眼",
            "举起留影机看一眼",
            "凑近一点看小字",
            "看看画面里有没有混进丘丘人"
        ]),
        // 找任务、路线和计划
        new(["quickRun.search", "scripts.list", "scripts.get", "soloTasks.", "taskTypes.", "plans.list", "plans.get", "plans.preview"],
        [
            "在货架上找合适的任务",
            "问问凯瑟琳有什么任务",
            "挑一条不会弄湿毛的路线"
        ]),
        // 查背包
        new(["accounts.getInventory"], ["正在清点包裹"]),
        // 查看设置和队伍
        new(["settings.list", "settings.describe", "settings.get", "triggers.list", "combatTeams.get"], ["只看设置，先不伸爪子"]),
        // 修改设置、计划和队伍
        new(["settings.update", "triggers.update", "combatTeams.update", "accounts.setPlace", "plans.create", "plans.update", "keyMacros.create", "keyMacros.update"],
        [
            "正在改运单",
            "换一张新的快递单",
            "收起爪子，轻轻改一下",
            "正在拧机关，等那声咔哒"
        ]),
        // 打开游戏
        new(["runtime.start"],
        [
            "原神，启动！",
            "站在那扇大门前，等它打开"
        ]),
        // 启动任务
        new(["runs.start", "quickRun.start", "scripts.run", "soloRuns.start"],
        [
            "公费出游？我去我去！",
            "已经揽件，马上出发",
            "向着星辰与深渊！"
        ]),
        // 操作键鼠：会占用用户的鼠标，每句都要提醒
        new(["input.perform"],
        [
            "爪子放在键盘上了，先别动鼠标",
            "正在用肉垫按键盘，先别动鼠标",
            "鼠标借我一下，马上还你"
        ], OnlyWhileRunning: true),
        // 等任务跑完
        new(["runs.wait"],
        [
            "包裹在路上，跑完在这里告诉你",
            "在终点等着，先晒会儿太阳",
            "任务还在跑，先啃条鱼",
            "趴在屋顶上看任务跑",
            "翻了个身，任务还在跑"
        ], OnlyWhileRunning: true)
    ];

    /// <summary>在桌面分身或网页版云原神里操作键鼠：不占用用户的鼠标，不用提醒。</summary>
    public static readonly string[] RemoteInput = ["正在用肉垫按键盘"];

    /// <summary>用户在回复途中又发了一句，助手停下来先处理它。</summary>
    public static readonly string[] Redirected =
    [
        "收到改派，正在掉头",
        "收货地址变了，换条路走",
        "耳朵转过来了"
    ];

    /// <summary>停止或出错后，用户点了继续。</summary>
    public static readonly string[] Continued =
    [
        "重新派送中",
        "掸掸灰，再跑一趟",
        "从上一个传送锚点继续"
    ];

    /// <summary>想得有点久。</summary>
    public static readonly string[] LongWait =
    [
        "路有点远，但没有送不到的快递",
        "听见有人说「快递要超时了」，跑起来了",
        "拿出「半天之内送货上门」的气势",
        "前面的区域，正在探索",
        "问题有点深，已经挖到层岩巨渊了",
        "绕了点路，前面有遗迹守卫",
        "又路过了同一个丘丘人营地",
        "换了个更大的箱子，继续想",
        "没有睡着，真的"
    ];

    /// <summary>想得很久：可能是模型服务没有回应，直接说明能怎么办，不开玩笑。</summary>
    public static readonly string[] VeryLongWait = ["想得比平时久，可以继续等或停止后重试"];

    /// <summary>时段和节日，偶尔代替 <see cref="Thinking"/>。</summary>
    public static readonly AgentOccasionText[] Occasions =
    [
        new(now => now is { Month: 1, Day: 1 }, "新年第一单，认真送"),
        new(now => now is { Month: 1, Day: 22 }, "绮良良今天过生日，分你半条鱼"),
        // 原神的开服日
        new(now => now is { Month: 9, Day: 28 }, "提瓦特又长了一岁"),
        new(now => now.Hour is >= 5 and < 9, "昨晚的鱼啃干净了，开工"),
        new(now => now.Hour is 12 or 13, "尾巴抬不起来了，但还在想"),
        new(now => now.Hour is >= 23 or < 4, "夜里看得更清楚，正在想"),
        new(now => now.Hour is >= 23 or < 4, "夜里路上人少，跑得快"),
        // 委托在服务器时间 4 点刷新，其他服的玩家那时可能是白天
        new(now => now.Hour < 6 && ServerTimeHelper.GetServerTimeNow().Hour == 4, "委托刚刷新，你还没睡？")
    ];
}
