using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.AutoFight.Config;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Config;
using BetterGenshinImpact.GameTask.AutoGeniusInvokation.Model;
using BetterGenshinImpact.GameTask.Runtime;
using BetterGenshinImpact.Helpers;
using BetterGenshinImpact.View.Windows;
using Microsoft.Extensions.Logging;
using System;
using System.Collections.Generic;
using System.Windows.Forms;

namespace BetterGenshinImpact.GameTask.AutoGeniusInvokation;

public class ScriptParser
{
    private static readonly ILogger<ScriptParser> MyLogger = App.GetLogger<ScriptParser>();

    /// <summary>
    /// 解析策略文本，生成绑定到本次运行的对局
    /// </summary>
    /// <param name="runtime">本次运行使用的运行环境</param>
    /// <param name="config">配置根</param>
    /// <param name="control">本次运行的游戏操控对象</param>
    /// <param name="script">策略文本</param>
    public static Duel Parse(GameRuntime runtime, AllConfig config, GeniusInvokationControl control, string script)
    {
        var lines = script.Split(["\r\n", "\r", "\n"], StringSplitOptions.None);
        var result = new List<string>();
        foreach (var line in lines)
        {
            string l = line.Trim();
            result.Add(l);
        }

        return Parse(runtime, config, control, result);
    }

    /// <summary>
    /// 解析已按行拆分的策略文本，生成绑定到本次运行的对局
    /// </summary>
    /// <param name="runtime">本次运行使用的运行环境</param>
    /// <param name="config">配置根</param>
    /// <param name="control">本次运行的游戏操控对象</param>
    /// <param name="lines">策略文本的各行</param>
    public static Duel Parse(GameRuntime runtime, AllConfig config, GeniusInvokationControl control, List<string> lines)
    {
        Duel duel = new(runtime, config, control);
        string stage = "";

        int i = 0;
        try
        {
            for (i = 0; i < lines.Count; i++)
            {
                var line = lines[i];
                if (line.Contains(':'))
                {
                    stage = line;
                    continue;
                }

                if (line == "---" || line.StartsWith("//") || string.IsNullOrEmpty(line))
                {
                    continue;
                }

                if (stage == "角色定义:")
                {
                    var character = ParseCharacter(line);
                    duel.Characters[character.Index] = character;
                }
                else if (stage == "策略定义:")
                {
                    MyAssert(duel.Characters[3] != null, "角色未定义");

                    // 部分别名包含空格（如 Raiden Shogun），以“使用”分隔角色名和技能。
                    var actionParts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var useIndex = Array.LastIndexOf(actionParts, "使用");
                    if (useIndex > 1)
                    {
                        actionParts = [string.Join(" ", actionParts, 0, useIndex), .. actionParts[useIndex..]];
                    }

                    MyAssert(actionParts.Length is 3 or 4 && actionParts[1] == "使用", "策略中的行动命令解析错误");
                    var actionCommand = new ActionCommand
                    {
                        Action = actionParts[1].ChineseToActionEnum(),
                        Character = ResolveActionCharacter(duel.Characters, actionParts[0])
                    };

                    int skillNum = int.Parse(RegexHelper.ExcludeNumberRegex().Replace(actionParts[2], ""));
                    MyAssert(skillNum < 5, "策略中的行动命令解析错误：技能编号错误");
                    actionCommand.TargetIndex = skillNum;
                    
                    // 解析骰子增减
                    actionCommand.DiceDelta = 0;
                    if (actionParts.Length >= 4)
                    {
                        if (actionParts[3].StartsWith("骰子增加"))
                        {
                            int delta = int.Parse(RegexHelper.ExcludeNumberRegex().Replace(actionParts[3], ""));
                            actionCommand.DiceDelta = delta;
                        }
                        else if (actionParts[3].StartsWith("骰子减少"))
                        {
                            int delta = int.Parse(RegexHelper.ExcludeNumberRegex().Replace(actionParts[3], ""));
                            actionCommand.DiceDelta = -delta;
                        }
                        else
                        {
                            MyAssert(false, $"策略中的行动命令解析错误：骰子增减参数格式不正确（应为 骰子增加N 或 骰子减少N ），实际：{actionParts[3]}");
                        }
                    }
                    duel.ActionCommandQueue.Add(actionCommand);
                }
                else
                {
                    throw new System.Exception($"未知的定义字段：{stage}");
                }
            }

            MyAssert(duel.Characters[3] != null, "角色未定义，请确认策略文本格式是否为UTF-8");
        }
        catch (System.Exception ex)
        {
            MyLogger.LogError($"解析脚本错误，行号：{i + 1}，错误信息：{ex}");
            ThemedMessageBox.Error($"解析脚本错误，行号：{i + 1}，错误信息：{ex}", "策略解析失败");
            return default!;
        }

        return duel;
    }

    /// <summary>
    /// 优先使用七圣召唤卡牌正式名称，再通过自动战斗别名表查找对应的角色卡。
    /// </summary>
    private static CharacterCard? FindCharacterCard(string name)
    {
        var cards = DefaultTcgConfig.CharacterCardMap;
        if (cards.TryGetValue(name, out var card))
        {
            return card;
        }

        return DefaultAutoFightConfig.CombatAvatarAliasToNameMap.TryGetValue(name, out var standardName)
            && cards.TryGetValue(standardName, out card) ? card : null;
    }

    /// <summary>
    /// 先按策略原名匹配，保留自定义名称。只有唯一对应同一张卡时才允许混用正式名称和别名。
    /// </summary>
    private static Character ResolveActionCharacter(Character[] characters, string name)
    {
        var exact = Array.Find(characters, c => c?.Name == name);
        if (exact != null)
        {
            return exact;
        }

        var card = FindCharacterCard(name);
        if (card != null)
        {
            var matches = Array.FindAll(characters, c => c != null && FindCharacterCard(c.Name) == card);
            MyAssert(matches.Length <= 1, $"角色【{name}】匹配到多个角色，请使用角色定义中的名称");
            if (matches.Length == 1)
            {
                return matches[0];
            }
        }

        throw new System.Exception($"策略中的行动命令解析错误：角色【{name}】无法从角色定义中匹配到");
    }

    /// <summary>
    /// 解析示例
    /// 角色1=刻晴|雷{技能3消耗=1雷骰子+2任意,技能2消耗=3雷骰子,技能1消耗=4雷骰子}
    /// 角色2=雷神|雷{技能3消耗=1雷骰子+2任意,技能2消耗=3雷骰子,技能1消耗=4雷骰子}
    /// 角色3=甘雨|冰{技能4消耗=1冰骰子+2任意,技能3消耗=1冰骰子,技能2消耗=5冰骰子,技能1消耗=3冰骰子}
    /// </summary>
    /// <param name="line"></param>
    /// <returns></returns>
    public static Character ParseCharacter(string line)
    {
        var character = new Character();

        var characterAndSkill = line.Split('{');

        var parts = characterAndSkill[0].Split('=');
        character.Index = int.Parse(RegexHelper.ExcludeNumberRegex().Replace(parts[0].Trim(), ""));
        MyAssert(character.Index >= 1 && character.Index <= 3, "角色序号必须在1-3之间");

        var nameAndElement = parts[1].Split('|');
        character.Name = nameAndElement[0].Trim();
        // 自定义骰子消耗仍可使用卡牌的充能要求。未收录的自定义角色保留原行为。
        var characterCard = FindCharacterCard(character.Name);
        character.Energy = characterCard?.Energy ?? 0;
        if (nameAndElement.Length > 1)
        {
            if (characterCard == null)
            {
                MyLogger.LogWarning("自定义角色【{Name}】未匹配到角色卡，将跳过充能检查和元素爆发施放确认。建议使用七圣召唤卡牌的正式名称。", character.Name);
            }

            character.Element = nameAndElement[1][..1].ChineseToElementalType();

            // 技能
            string skillStr = characterAndSkill[1].Replace("}", "");
            var skillParts = skillStr.Split(',');
            var skills = new Skill[skillParts.Length + 1];
            for (int i = 0; i < skillParts.Length; i++)
            {
                var skill = ParseSkill(skillParts[i]);
                skills[skill.Index] = skill;
            }

            character.Skills = [.. skills];
        }
        else
        {
            // 没有配置直接使用默认配置
            if (characterCard == null)
            {
                throw new System.Exception($"角色【{character.Name}】暂无默认卡牌定义配置，请自行进行角色定义");
            }

            CharacterCard.CopyCardProperty(character, characterCard);
        }

        return character;
    }

    /// <summary>
    /// 技能3消耗=1雷骰子+2任意
    /// 技能2消耗=3雷骰子
    /// 技能1消耗=4雷骰子
    /// </summary>
    /// <param name="oneSkillStr"></param>
    /// <returns></returns>
    public static Skill ParseSkill(string oneSkillStr)
    {
        var skill = new Skill();
        var parts = oneSkillStr.Split('=');
        skill.Index = short.Parse(RegexHelper.ExcludeNumberRegex().Replace(parts[0], ""));
        MyAssert(skill.Index >= 1 && skill.Index <= 5, "技能序号必须在1-5之间");
        var costStr = parts[1];
        var costParts = costStr.Split('+');
        skill.SpecificElementCost = int.Parse(costParts[0][..1]);
        skill.Type = costParts[0].Substring(1, 1).ChineseToElementalType();
        // 杂色骰子在+号右边
        if (costParts.Length > 1)
        {
            skill.AnyElementCost = int.Parse(costParts[1][..1]);
        }

        skill.AllCost = skill.SpecificElementCost + skill.AnyElementCost;
        return skill;
    }

    private static void MyAssert(bool b, string msg)
    {
        if (!b)
        {
            throw new System.Exception(msg);
        }
    }
}
