using GodotLaws.Cli.Supervision;
using GodotLaws.Core;

namespace GodotLaws.Cli.Tests.Supervision;

public sealed class InspectionSupervisorTests
{
    private static readonly VerificationLimits Limits = new(100, 100, 2, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(2), 100, 1000, 10, 100, 1000);
    private static WorkerRequest Request => new(WorkerProtocol.Version, "inspect-run", "fixture.dll", new(VerificationScopeKind.Suite, []), Limits, Mode: WorkerMode.Inspect);
    private static ProcessCommand Fixture(string mode) => new("dotnet", [Path.Combine(AppContext.BaseDirectory, "WorkerFixture", "GodotLaws.WorkerFixture.dll"), mode]);

    [Fact]
    public async Task InspectionHasSeparateReportNoAcknowledgementsAndDrainedConsole()
    {
        var result = await WorkerSupervisor.RunAsync(Fixture("inspectGood"), Request, new(Limits.WallClockDuration, Limits.CleanupGracePeriod));
        Assert.Null(result.Report);
        Assert.Equal(InspectionStatus.Ready, result.Inspection!.Status);
        Assert.Equal(2, result.Inspection.RequiredCases);
        Assert.Equal(0, result.AcknowledgedCases);
        Assert.True(result.ProcessExited);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("inspection stdout noise", result.StandardOutput);
    }

    [Theory]
    [InlineData("inspectForgedExecuted")]
    [InlineData("inspectForgedExceeds")]
    [InlineData("inspectMissingExecuted")]
    [InlineData("inspectMissingCount")]
    [InlineData("inspectMissingStatus")]
    [InlineData("inspectUnknownField")]
    [InlineData("inspectDuplicateField")]
    [InlineData("inspectProgress")]
    [InlineData("inspectLawCompleted")]
    [InlineData("inspectBadCount")]
    [InlineData("inspectBadLimits")]
    [InlineData("inspectBadScope")]
    [InlineData("inspectBadStatus")]
    [InlineData("inspectDroppedDiagnostic")]
    [InlineData("inspectCrashAfterFinished")]
    [InlineData("inspectExtraMessage")]
    [InlineData("good")]
    [InlineData("crashBeforeConnect")]
    public async Task InspectionRejectsMalformedProtocolAndVerificationMessages(string mode)
    {
        var result = await WorkerSupervisor.RunAsync(Fixture(mode), Request, new(Limits.WallClockDuration, Limits.CleanupGracePeriod));
        Assert.Null(result.Report);
        Assert.Equal(InspectionStatus.Error, result.Inspection!.Status);
        Assert.True(result.ProcessExited);
        Assert.Equal(0, result.AcknowledgedCases);
    }

    [Theory]
    [InlineData("inspectAfterFinished")]
    [InlineData("inspectAfterEof")]
    public async Task ReadyInspectionRemainsProvisionalUntilProcessExits(string mode)
    {
        var result = await WorkerSupervisor.RunAsync(Fixture(mode), Request, new(TimeSpan.FromSeconds(2), Limits.CleanupGracePeriod));
        Assert.Null(result.Report);
        Assert.Equal(InspectionStatus.Incomplete, result.Inspection!.Status);
        Assert.True(result.ProcessExited);
    }

    [Fact]
    public async Task VerificationRejectsInspectionCompletion()
    {
        var result = await WorkerSupervisor.RunAsync(Fixture("inspectGood"), Request with { Mode = WorkerMode.Verify }, new(Limits.WallClockDuration, Limits.CleanupGracePeriod));
        Assert.Equal(VerificationOutcome.Error, result.Report!.Outcome);
        Assert.Null(result.Inspection);
    }

    [Fact]
    public async Task FocusedInspectionRejectsUnrelatedLaw()
    {
        var request = Request with { Scope = new(VerificationScopeKind.Laws, ["Other"]) };
        var result = await WorkerSupervisor.RunAsync(Fixture("inspectGood"), request, new(Limits.WallClockDuration, Limits.CleanupGracePeriod));
        Assert.Equal(InspectionStatus.Error, result.Inspection!.Status);
    }
}
