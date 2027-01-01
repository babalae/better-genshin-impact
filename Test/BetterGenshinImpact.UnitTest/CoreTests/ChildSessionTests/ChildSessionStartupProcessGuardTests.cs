using BetterGenshinImpact.Service.ChildSession;
using Microsoft.Extensions.Logging.Abstractions;

namespace BetterGenshinImpact.UnitTest.CoreTests.ChildSessionTests;

public class ChildSessionStartupProcessGuardTests
{
    private const string GhubTrayPath =
        @"C:\Program Files\LGHUB\system_tray\lghub_system_tray.exe";

    [Theory]
    [InlineData(
        "\"C:\\Program Files\\LGHUB\\system_tray\\lghub_system_tray.exe\" --minimized",
        @"C:\Program Files\LGHUB\system_tray\lghub_system_tray.exe")]
    [InlineData(
        "C:\\Program Files (x86)\\Internet Download Manager\\IDMan.exe /onboot",
        @"C:\Program Files (x86)\Internet Download Manager\IDMan.exe")]
    [InlineData(
        "D:\\APP\\Weixin\\Weixin.exe -autorun",
        @"D:\APP\Weixin\Weixin.exe")]
    [InlineData(
        "C:\\Tools.exe\\Agent.exe --startup",
        @"C:\Tools.exe\Agent.exe")]
    public void TryParseExecutablePath_ParsesQuotedAndUnquotedCommands(
        string commandLine,
        string expected)
    {
        Assert.Equal(expected, ChildSessionStartupProcessGuard.TryParseExecutablePath(commandLine));
    }

    [Theory]
    [InlineData("cmd /c echo hello")]
    [InlineData("rundll32.exe shell32.dll,Control_RunDLL")]
    [InlineData("notepad.exe")]
    [InlineData("")]
    public void TryParseExecutablePath_RejectsNonExeOrRelativeCommands(string commandLine)
    {
        Assert.Null(ChildSessionStartupProcessGuard.TryParseExecutablePath(commandLine));
    }

    [Fact]
    public void TryParseExecutablePath_ExpandsEnvironmentVariables()
    {
        var programFiles = Environment.GetEnvironmentVariable("ProgramFiles");
        Assert.False(string.IsNullOrWhiteSpace(programFiles));

        var path = ChildSessionStartupProcessGuard.TryParseExecutablePath(
            "\"%ProgramFiles%\\LGHUB\\system_tray\\lghub_system_tray.exe\" --minimized");

        Assert.Equal(
            Path.Combine(programFiles!, "LGHUB", "system_tray", "lghub_system_tray.exe"),
            path);
    }

    [Fact]
    public void GetStartupTargetPath_KeepsNormalApplicationPath()
    {
        Assert.Equal(
            GhubTrayPath,
            ChildSessionStartupProcessGuard.GetStartupTargetPath(
                GhubTrayPath,
                @"C:\Windows",
                @"C:\BetterGI\BetterGI.exe"));
    }

    [Fact]
    public void GetStartupTargetPath_SkipsWindowsDirectory()
    {
        Assert.Null(ChildSessionStartupProcessGuard.GetStartupTargetPath(
            @"C:\Windows\System32\SecurityHealthSystray.exe",
            @"C:\Windows",
            @"C:\BetterGI\BetterGI.exe"));
    }

    [Fact]
    public void GetStartupTargetPath_SkipsExcludedExecutable()
    {
        Assert.Null(ChildSessionStartupProcessGuard.GetStartupTargetPath(
            @"C:\BetterGI\BetterGI.exe",
            @"C:\Windows",
            @"C:\BetterGI\BetterGI.exe"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"C:\Tools\script.bat")]
    public void GetStartupTargetPath_RejectsNonExe(string? path)
    {
        Assert.Null(ChildSessionStartupProcessGuard.GetStartupTargetPath(
            path,
            @"C:\Windows",
            null));
    }

    [Fact]
    public void ShouldTerminateStartupProcess_MatchesSameSessionAndPath()
    {
        Assert.True(ChildSessionStartupProcessGuard.ShouldTerminateStartupProcess(
            processSessionId: 25,
            targetSessionId: 25,
            mainSessionId: 1,
            processId: 100,
            currentProcessId: 2,
            processPath: GhubTrayPath,
            executablePath: GhubTrayPath));
    }

    [Fact]
    public void ShouldTerminateStartupProcess_DoesNotTouchMainSession()
    {
        Assert.False(ChildSessionStartupProcessGuard.ShouldTerminateStartupProcess(
            processSessionId: 1,
            targetSessionId: 25,
            mainSessionId: 1,
            processId: 100,
            currentProcessId: 2,
            processPath: GhubTrayPath,
            executablePath: GhubTrayPath));
    }

    [Fact]
    public void ShouldTerminateStartupProcess_RejectsMainSessionAsTarget()
    {
        Assert.False(ChildSessionStartupProcessGuard.ShouldTerminateStartupProcess(
            processSessionId: 1,
            targetSessionId: 1,
            mainSessionId: 1,
            processId: 100,
            currentProcessId: 2,
            processPath: GhubTrayPath,
            executablePath: GhubTrayPath));
    }

    [Fact]
    public void ShouldTerminateStartupProcess_RequiresExactPath()
    {
        Assert.False(ChildSessionStartupProcessGuard.ShouldTerminateStartupProcess(
            processSessionId: 25,
            targetSessionId: 25,
            mainSessionId: 1,
            processId: 100,
            currentProcessId: 2,
            processPath: @"C:\Tools\lghub_system_tray.exe",
            executablePath: GhubTrayPath));
    }

    [Fact]
    public void ShouldTerminateStartupProcess_IgnoresPathCase()
    {
        Assert.True(ChildSessionStartupProcessGuard.ShouldTerminateStartupProcess(
            processSessionId: 25,
            targetSessionId: 25,
            mainSessionId: 1,
            processId: 100,
            currentProcessId: 2,
            processPath: @"c:\program files\lghub\system_tray\LGHUB_SYSTEM_TRAY.EXE",
            executablePath: GhubTrayPath));
    }

    [Fact]
    public void ShouldTerminateStartupProcess_NeverTerminatesCurrentProcess()
    {
        Assert.False(ChildSessionStartupProcessGuard.ShouldTerminateStartupProcess(
            processSessionId: 25,
            targetSessionId: 25,
            mainSessionId: 1,
            processId: 100,
            currentProcessId: 100,
            processPath: GhubTrayPath,
            executablePath: GhubTrayPath));
    }

    [Fact]
    public void ShouldTerminateStartupProcess_IgnoresUnreadablePath()
    {
        Assert.False(ChildSessionStartupProcessGuard.ShouldTerminateStartupProcess(
            processSessionId: 25,
            targetSessionId: 25,
            mainSessionId: 1,
            processId: 100,
            currentProcessId: 2,
            processPath: null,
            executablePath: GhubTrayPath));
    }

    [Fact]
    public void CanKillStartupItem_StopsAfterTwoKills()
    {
        var killCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        Assert.True(ChildSessionStartupProcessGuard.CanKillStartupItem(GhubTrayPath, killCounts));
        Assert.Equal(1, ChildSessionStartupProcessGuard.RecordStartupItemKill(GhubTrayPath, killCounts));
        Assert.True(ChildSessionStartupProcessGuard.CanKillStartupItem(GhubTrayPath, killCounts));
        Assert.Equal(2, ChildSessionStartupProcessGuard.RecordStartupItemKill(GhubTrayPath, killCounts));

        Assert.False(ChildSessionStartupProcessGuard.CanKillStartupItem(GhubTrayPath, killCounts));
    }

    [Fact]
    public void RecordStartupItemKill_MultipleProcessesInOneScanCountOnce()
    {
        var killCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(
            1,
            ChildSessionStartupProcessGuard.RecordStartupItemKill(
                GhubTrayPath,
                killCounts,
                terminatedProcessCount: 3));
        Assert.True(ChildSessionStartupProcessGuard.CanKillStartupItem(GhubTrayPath, killCounts));

        Assert.Equal(
            2,
            ChildSessionStartupProcessGuard.RecordStartupItemKill(
                GhubTrayPath,
                killCounts,
                terminatedProcessCount: 2));
        Assert.False(ChildSessionStartupProcessGuard.CanKillStartupItem(GhubTrayPath, killCounts));
    }

    [Fact]
    public void CanKillStartupItem_CountsEachStartupItemSeparately()
    {
        const string weixinPath = @"D:\APP\Weixin\Weixin.exe";
        var killCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        _ = ChildSessionStartupProcessGuard.RecordStartupItemKill(GhubTrayPath, killCounts);
        _ = ChildSessionStartupProcessGuard.RecordStartupItemKill(GhubTrayPath, killCounts);

        Assert.False(ChildSessionStartupProcessGuard.CanKillStartupItem(GhubTrayPath, killCounts));
        Assert.True(ChildSessionStartupProcessGuard.CanKillStartupItem(weixinPath, killCounts));
    }

    [Fact]
    public void ShouldPreserveGuardState_SameStartedSessionKeepsBudget()
    {
        Assert.True(ChildSessionStartupProcessGuard.ShouldPreserveGuardState(
            guardedSessionId: 25,
            guardStartedForCurrentSession: true,
            existingSessionId: 25));
    }

    [Fact]
    public void ShouldPreserveGuardState_ReusedSessionIdAfterResetStartsNewBudget()
    {
        Assert.False(ChildSessionStartupProcessGuard.ShouldPreserveGuardState(
            guardedSessionId: 25,
            guardStartedForCurrentSession: false,
            existingSessionId: 25));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(26u)]
    public void ShouldPreserveGuardState_DifferentOrMissingSessionDoesNotKeepBudget(uint? existingSessionId)
    {
        Assert.False(ChildSessionStartupProcessGuard.ShouldPreserveGuardState(
            guardedSessionId: 25,
            guardStartedForCurrentSession: true,
            existingSessionId));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("02", true)]
    [InlineData("04", true)]
    [InlineData("06", true)]
    [InlineData("01", false)]
    [InlineData("03", false)]
    [InlineData("07", false)]
    public void IsEnabledByStartupApproval_RecognizesEnabledAndDisabledStates(
        string? approvalStateHex,
        bool expected)
    {
        var approvalState = approvalStateHex is null
            ? null
            : Convert.FromHexString(approvalStateHex);

        Assert.Equal(
            expected,
            ChildSessionStartupProcessGuard.IsEnabledByStartupApproval(approvalState));
    }

    [Fact]
    public void MarkSessionAdopted_SkipsGuardForAdoptedSessionUntilItEnds()
    {
        using var guard = new ChildSessionStartupProcessGuard(
            NullLogger<ChildSessionStartupProcessGuard>.Instance);

        guard.MarkSessionAdopted(25);

        Assert.True(guard.IsSessionGuardStarted(25));
        Assert.False(guard.IsSessionGuardStarted(26));

        guard.EndSession();

        Assert.False(guard.IsSessionGuardStarted(25));
    }

    [Fact]
    public void EndSession_WithStaleRoundDoesNotClearNewSessionState()
    {
        using var guard = new ChildSessionStartupProcessGuard(
            NullLogger<ChildSessionStartupProcessGuard>.Instance);
        guard.MarkSessionAdopted(25);
        var staleRound = guard.CaptureGuardRound();

        guard.MarkSessionAdopted(26);
        guard.EndSession(staleRound);

        Assert.False(guard.IsSessionGuardStarted(25));
        Assert.True(guard.IsSessionGuardStarted(26));
    }
}
