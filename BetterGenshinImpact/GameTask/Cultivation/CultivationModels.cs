using System;
using System.Collections.Generic;

namespace BetterGenshinImpact.GameTask.Cultivation;

/// <summary>
/// 一个角色的养成材料来源；资料页没有填写的项为 null 或空。
/// </summary>
/// <param name="Name">角色名称。</param>
/// <param name="Rarity">稀有度，4 或 5。</param>
/// <param name="Element">元素，例如“水”。</param>
/// <param name="WeaponType">武器类型，例如“单手剑”。</param>
/// <param name="TalentSeries">天赋书系列，例如“公平”。</param>
/// <param name="WeeklyMaterial">周本材料名称。</param>
/// <param name="MonsterSeries">怪物掉落系列；天赋与突破共用的只列一次。</param>
/// <param name="Specialty">突破特产名称。</param>
/// <param name="BossMaterial">突破首领材料名称。</param>
/// <param name="ReleaseDate">首次祈愿的日期；程序发布后才上线的角色为 null，按 <paramref name="Order"/> 排在最前。</param>
/// <param name="Order">词条编号，后上线的更大。</param>
/// <param name="Icon">头像地址。</param>
/// <param name="Region">所属地区，取自 <see cref="CultivationData.Regions"/>；资料没有填写时为空字符串。</param>
/// <param name="Banner">横幅图片地址；没有收录时为 null。</param>
public sealed record CultivationCharacter(string Name, int Rarity, string Element, string WeaponType, string? TalentSeries,
    string? WeeklyMaterial, IReadOnlyList<string> MonsterSeries, string? Specialty, string? BossMaterial,
    DateOnly? ReleaseDate, int Order, string? Icon, string Region = "", string? Banner = null);

/// <summary>
/// 一把武器的突破材料来源。
/// </summary>
/// <param name="Name">武器名称。</param>
/// <param name="Rarity">稀有度，1 到 5。</param>
/// <param name="WeaponType">武器类型，与角色的武器类型使用相同的文字。</param>
/// <param name="DomainSeries">秘境材料系列，是该系列各档材料名称的开头，例如“今昔剧画”。</param>
/// <param name="MonsterSeries">怪物掉落系列，依次为高级材料和普通材料。</param>
/// <param name="Order">词条编号，后上线的更大。</param>
/// <param name="Icon">图片地址。</param>
public sealed record CultivationWeapon(string Name, int Rarity, string WeaponType, string DomainSeries,
    IReadOnlyList<string> MonsterSeries, int Order, string? Icon);

/// <summary>
/// 一类怪物掉落与路线目录的对应关系，由 <c>monster-routes.json</c> 人工维护。
/// </summary>
/// <param name="Series">系列名称，例如“异海”。</param>
/// <param name="Items">系列内的材料名称，按稀有度从低到高。</param>
/// <param name="Directories">脚本仓库 <c>pathing/敌人与魔物</c> 下的目录名；没有路线时为空。</param>
/// <param name="Note">给维护者看的说明，可以为空。</param>
public sealed record CultivationMonsterSeries(string Series, IReadOnlyList<string> Items, IReadOnlyList<string> Directories,
    string? Note = null);
