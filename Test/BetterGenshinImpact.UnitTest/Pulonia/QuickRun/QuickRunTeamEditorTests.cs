using BetterGenshinImpact.GameTask.Common.Combat;
using BetterGenshinImpact.Pulonia.Models;
using BetterGenshinImpact.Pulonia.QuickRun;

namespace BetterGenshinImpact.UnitTest.Pulonia.QuickRun;

/// <summary>在战斗队伍目录上登记游戏内队伍和默认队伍的规则。</summary>
public sealed class QuickRunTeamEditorTests
{
    /// <summary>队伍名要能被准确识别：至少两个字，不含空格；首尾空格忽略。</summary>
    [Theory]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("采", false)]
    [InlineData("采 集队", false)]
    [InlineData(" 采集队 ", true)]
    public void Validate_RequiresRecognizableName(string partyName, bool isValid)
        => Assert.Equal(isValid, QuickRunTeamEditor.Validate(partyName) is null);

    /// <summary>已登记的队伍直接使用；目录里有同名但切换到别处的队伍时改用新名称。</summary>
    [Fact]
    public void GetOrAddParty_ReusesExistingParty()
    {
        var teams = PuloniaCombatTeamSettings.CreateInitial();
        var added = QuickRunTeamEditor.GetOrAddParty(teams, " 采集队 ");
        Assert.Equal(("采集队", "采集队", new CombatSetup().Strategy), (added.Name, added.Setup.PartyName, added.Setup.Strategy));
        Assert.Same(added, QuickRunTeamEditor.GetOrAddParty(teams, "采集队"));

        added.Setup = added.Setup with { PartyName = "别的队" };
        var renamed = QuickRunTeamEditor.GetOrAddParty(teams, "采集队", new CombatSetup { Strategy = "示例策略" });
        Assert.Equal(("采集队 2", "示例策略"), (renamed.Name, renamed.Setup.Strategy));
        Assert.Equal(3, teams.Teams.Count);
    }

    /// <summary>选“当前队伍”时使用一支不切换的战斗队伍，没有时新增，不修改原来的默认队伍。</summary>
    [Fact]
    public void SetDefault_CurrentKeepsExistingTeams()
    {
        var teams = PuloniaCombatTeamSettings.CreateInitial();
        var current = new QuickRunTeamChoice(QuickRunTeamMode.Current);
        Assert.False(QuickRunTeamEditor.SetDefault(teams, current));

        var party = QuickRunTeamEditor.GetOrAddParty(teams, "国家队");
        Assert.True(QuickRunTeamEditor.SetDefault(teams, new QuickRunTeamChoice(QuickRunTeamMode.Team, party.Id)));
        Assert.Equal("国家队", teams.DefaultTeam.Setup.PartyName);
        teams.Teams.RemoveAll(team => team.Id != party.Id);
        Assert.True(QuickRunTeamEditor.SetDefault(teams, current));
        Assert.Equal((2, "", "国家队"), (teams.Teams.Count, teams.DefaultTeam.Setup.PartyName, party.Setup.PartyName));

        Assert.Throws<InvalidOperationException>(() => QuickRunTeamEditor.SetDefault(teams, new QuickRunTeamChoice(QuickRunTeamMode.Team, "cbt_missing")));
    }
}
