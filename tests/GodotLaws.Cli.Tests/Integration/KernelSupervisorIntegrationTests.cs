using GodotLaws.Cli.Supervision;
using GodotLaws.Core;

namespace GodotLaws.Cli.Tests.Integration;

public sealed class KernelSupervisorIntegrationTests
{
    private static VerificationLimits Limits => new(100, 100, 2, TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(2), 1000, 1000, 10, 100, 4096);

    private static ProcessCommand Fixture(string mode) => new(
        Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet",
        [Path.Combine(AppContext.BaseDirectory, "WorkerFixture", "GodotLaws.WorkerFixture.dll"), mode]);

    [Fact]
    public async Task RealKernelFailureCrossesTheProcessBoundaryWithConsistentCoverage()
    {
        var request = new WorkerRequest(WorkerProtocol.Version, "kernel-integration", "fixture",
            new(VerificationScopeKind.Suite, []), Limits);
        var result = await WorkerSupervisor.RunAsync(Fixture("kernel"), request,
            new SupervisionBudget(Limits.WallClockDuration, Limits.CleanupGracePeriod));

        Assert.Null(result.Reason);
        Assert.True(result.ProcessExited);
        Assert.Equal(VerificationOutcome.Failed, result.Report!.Outcome);
        Assert.Equal(3, result.AcknowledgedCases);
        Assert.Equal(4, result.Report!.Coverage.RequiredCases);
        Assert.False(result.Report!.Coverage.FullSuiteExhausted);
        Assert.Equal(2, result.Report!.Laws.Length);
        Assert.NotNull(result.Report!.Laws[0].Counterexample);
        Assert.Equal(VerificationOutcome.Passed, result.Report!.Laws[1].Outcome);
    }

    [Fact]
    public async Task RealKernelSetupLimitIsIncompleteWithoutAnyAcknowledgedInvocation()
    {
        var limits = Limits with { ValuesPerDomain = 2 };
        var request = new WorkerRequest(WorkerProtocol.Version, "kernel-setup", "fixture",
            new(VerificationScopeKind.Suite, []), limits);
        var result = await WorkerSupervisor.RunAsync(Fixture("kernel-setup-limit"), request,
            new SupervisionBudget(limits.WallClockDuration, limits.CleanupGracePeriod));

        Assert.Null(result.Reason);
        Assert.True(result.ProcessExited);
        Assert.Equal(VerificationOutcome.Incomplete, result.Report!.Outcome);
        Assert.Equal(0, result.AcknowledgedCases);
        Assert.False(result.Report!.Coverage.FullSuiteExhausted);
        Assert.NotEmpty(result.Report!.Diagnostics);
    }

    [Fact]
    public async Task FocusedKernelRunResolvesShortSelectorWithoutClaimingSuiteCoverage()
    {
        var request = new WorkerRequest(WorkerProtocol.Version, "kernel-focused", "fixture",
            new(VerificationScopeKind.Laws, ["B_Passes"]), Limits);
        var result = await WorkerSupervisor.RunAsync(Fixture("kernel"), request,
            new SupervisionBudget(Limits.WallClockDuration, Limits.CleanupGracePeriod));

        Assert.Null(result.Reason);
        Assert.Equal(VerificationOutcome.Passed, result.Report!.Outcome);
        Assert.Equal(2, result.AcknowledgedCases);
        Assert.Single(result.Report!.Laws);
        Assert.Single(result.Report!.Scope.SelectedIdentifiers);
        Assert.Contains(".B_Passes(", result.Report!.Scope.SelectedIdentifiers[0]);
        Assert.True(result.Report!.Coverage.SelectedScopeExhausted);
        Assert.False(result.Report!.Coverage.FullSuiteExhausted);
    }
}
