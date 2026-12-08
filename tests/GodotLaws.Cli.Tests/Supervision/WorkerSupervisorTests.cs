using System.Collections.Immutable;
using System.Diagnostics;
using GodotLaws.Cli.Supervision;
using GodotLaws.Core;

namespace GodotLaws.Cli.Tests.Supervision;

public class WorkerSupervisorTests
{
    private static readonly VerificationLimits Limits = new(100, 100, 2, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(2), 100, 1000, 10, 100, 1000);
    private static readonly WorkerRequest Request = new(WorkerProtocol.Version, "run-1", "fixture.dll", new(VerificationScopeKind.Suite, ImmutableArray<string>.Empty), Limits);

    private static ProcessCommand Fixture(string mode, string? marker = null) => new("dotnet", new[] { FixtureDll, mode }.Concat(marker is null ? Array.Empty<string>() : new[] { marker }).ToArray());
    private static string FixtureDll => Path.Combine(AppContext.BaseDirectory, "WorkerFixture", "GodotLaws.WorkerFixture.dll");

    [Fact]
    public async Task GoodWorkerSeparatesConsoleNoiseAndWaitsForExit()
    {
        var result = await WorkerSupervisor.RunAsync(Fixture("good"), Request, new SupervisionBudget(Limits.WallClockDuration, Limits.CleanupGracePeriod));
        Assert.Equal(VerificationOutcome.Passed, result.Report!.Outcome);
        Assert.Equal(3, result.AcknowledgedCases);
        Assert.Contains("stdout noise", result.StandardOutput);
        Assert.Contains("stderr noise", result.StandardError);
        Assert.True(result.ProcessExited);
    }

    [Theory]
    [InlineData("setup", 0)]
    [InlineData("execution", 2)]
    [InlineData("formatting", 2)]
    [InlineData("afterFinished", 3)]
    public async Task DeadlineKillsHungWorkerAndPreservesOnlyAcknowledgedCases(string mode, long cases)
    {
        var result = await WorkerSupervisor.RunAsync(Fixture(mode), Request, new SupervisionBudget(TimeSpan.FromSeconds(2), Limits.CleanupGracePeriod));
        Assert.Equal(VerificationOutcome.Incomplete, result.Report!.Outcome);
        Assert.Equal(cases, result.AcknowledgedCases);
        Assert.True(result.ProcessExited);
    }

    [Fact]
    public async Task CancellationKillsWorkerAndDescendant()
    {
        var marker = Path.Combine(Path.GetTempPath(), "godot-laws-child-" + Guid.NewGuid().ToString("N"));
        using var cts = new CancellationTokenSource();
        var run = WorkerSupervisor.RunAsync(Fixture("child", marker), Request, new SupervisionBudget(TimeSpan.FromSeconds(15), Limits.CleanupGracePeriod), cts.Token);
        try
        {
            await WaitForFile(marker, TimeSpan.FromSeconds(6));
            var childPid = int.Parse(await File.ReadAllTextAsync(marker));
            cts.Cancel();
            var result = await run;
            Assert.Equal(VerificationOutcome.Incomplete, result.Report!.Outcome);
            Assert.True(result.ProcessExited);
            await WaitForExit(childPid, TimeSpan.FromSeconds(2));
        }
        finally { if (File.Exists(marker)) File.Delete(marker); }
    }

    [Theory]
    [InlineData("badVersion")]
    [InlineData("badSequence")]
    [InlineData("badRunId")]
    [InlineData("badCount")]
    [InlineData("badFinal")]
    [InlineData("badPassedCoverage")]
    [InlineData("badAggregateCoverage")]
    [InlineData("crash")]
    [InlineData("crashBeforeConnect")]
    [InlineData("oversizeFrame")]
    [InlineData("droppedErrorDiagnostic")]
    public async Task MalformedOrMissingProtocolIsError(string mode)
    {
        var clock = Stopwatch.StartNew();
        var result = await WorkerSupervisor.RunAsync(Fixture(mode), Request, new SupervisionBudget(Limits.WallClockDuration, Limits.CleanupGracePeriod));
        Assert.Equal(VerificationOutcome.Error, result.Report!.Outcome);
        Assert.True(result.ProcessExited);
        if (mode == "crashBeforeConnect") Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task BuildSharesDeadlineAndTerminatesHang()
    {
        var budget = new SupervisionBudget(TimeSpan.FromSeconds(2), Limits.CleanupGracePeriod);
        var build = await BuildSupervisor.RunAsync(Fixture("buildHang"), budget);
        Assert.Equal(VerificationOutcome.Incomplete, build.Outcome);
        Assert.True(build.ProcessExited);
        Assert.True(budget.Remaining <= TimeSpan.Zero);
    }

    [Fact]
    public async Task ConsoleCaptureHasHardBound()
    {
        var result = await WorkerSupervisor.RunAsync(Fixture("noisy"), Request, new SupervisionBudget(Limits.WallClockDuration, Limits.CleanupGracePeriod));
        Assert.Equal(VerificationOutcome.Passed, result.Report!.Outcome);
        Assert.True(result.StandardOutput.Length <= 65_536);
        Assert.True(result.StandardError.Length <= 65_536);
    }

    [Fact]
    public async Task BuildAndWorkerConsumeSameBudget()
    {
        var budget = new SupervisionBudget(Limits.WallClockDuration, Limits.CleanupGracePeriod);
        var build = await BuildSupervisor.RunAsync(Fixture("buildOk"), budget);
        Assert.Equal(VerificationOutcome.Passed, build.Outcome);
        var worker = await WorkerSupervisor.RunAsync(Fixture("good"), Request, budget);
        Assert.Equal(VerificationOutcome.Passed, worker.Report!.Outcome);
        Assert.True(budget.Remaining < Limits.WallClockDuration);
    }

    [Fact]
    public async Task SetupLimitMayFinishIncompleteBeforeReady()
    {
        var result = await WorkerSupervisor.RunAsync(Fixture("setupIncomplete"), Request, new SupervisionBudget(Limits.WallClockDuration, Limits.CleanupGracePeriod));
        Assert.Equal(VerificationOutcome.Incomplete, result.Report!.Outcome);
        Assert.Equal(0, result.AcknowledgedCases);
    }

    [Fact]
    public async Task FocusedScopeRoundTripsWithoutReferenceEquality()
    {
        var request = Request with { Scope = new(VerificationScopeKind.Laws, ImmutableArray.Create("law.a")) };
        var result = await WorkerSupervisor.RunAsync(Fixture("good"), request, new SupervisionBudget(Limits.WallClockDuration, Limits.CleanupGracePeriod));
        Assert.Equal(VerificationOutcome.Passed, result.Report!.Outcome);
        Assert.False(result.Report!.Coverage.FullSuiteExhausted);
        Assert.Equal(new[] { "law.a" }, result.Report!.Scope.SelectedIdentifiers);
        Assert.Single(result.Report!.Laws);
    }

    [Theory]
    [InlineData("failedThenHang", VerificationOutcome.Failed)]
    [InlineData("errorThenHang", VerificationOutcome.Error)]
    public async Task EarlierOutcomeTakesPrecedenceOnDeadline(string mode, VerificationOutcome expected)
    {
        var result = await WorkerSupervisor.RunAsync(Fixture(mode), Request,
            new SupervisionBudget(TimeSpan.FromSeconds(2), Limits.CleanupGracePeriod));
        Assert.Equal(expected, result.Report!.Outcome);
        Assert.Equal(2, result.AcknowledgedCases);
        Assert.Equal(VerificationOutcome.Incomplete, result.Report!.Laws[1].Outcome);
    }

    [Fact]
    public async Task FocusedReportCannotClaimFullSuite()
    {
        var request = Request with { Scope = new(VerificationScopeKind.Laws, ImmutableArray.Create("law.a")) };
        var result = await WorkerSupervisor.RunAsync(Fixture("badFullSuiteFocused"), request,
            new SupervisionBudget(Limits.WallClockDuration, Limits.CleanupGracePeriod));
        Assert.Equal(VerificationOutcome.Error, result.Report!.Outcome);
    }

    [Fact]
    public async Task InterruptedCaseRetainsCaseIdAndKnownLawTotals()
    {
        var request = Request with { Scope = new(VerificationScopeKind.Case, [], "case-token") };
        var result = await WorkerSupervisor.RunAsync(Fixture("afterFinished"), request,
            new SupervisionBudget(TimeSpan.FromSeconds(2), Limits.CleanupGracePeriod));
        Assert.Equal(VerificationOutcome.Incomplete, result.Report!.Outcome);
        Assert.Equal("case-token", result.Report!.Scope.CaseId);
        Assert.Equal(2, result.Report!.Coverage.RequiredCases);
    }

    [Fact]
    public async Task FocusedRequestRejectsUnrelatedReadyLaw()
    {
        var request = Request with { Scope = new(VerificationScopeKind.Laws, ImmutableArray.Create("law.a")) };
        var result = await WorkerSupervisor.RunAsync(Fixture("wrongSelection"), request,
            new SupervisionBudget(Limits.WallClockDuration, Limits.CleanupGracePeriod));
        Assert.Equal(VerificationOutcome.Error, result.Report!.Outcome);
    }

    [Fact]
    public async Task AcknowledgedDiagnosticErrorSurvivesDeadline()
    {
        var result = await WorkerSupervisor.RunAsync(Fixture("diagnosticErrorThenHang"), Request,
            new SupervisionBudget(TimeSpan.FromSeconds(2), Limits.CleanupGracePeriod));
        Assert.Equal(VerificationOutcome.Error, result.Report!.Outcome);
        Assert.Contains(result.Report!.Diagnostics, d => d.Code == "FixtureError");
        Assert.Equal(2, result.AcknowledgedCases);
    }

    private static async Task WaitForFile(string path, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (!File.Exists(path)) { cts.Token.ThrowIfCancellationRequested(); await Task.Delay(20, cts.Token); }
    }

    private static bool ProcessAlive(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }

    private static async Task WaitForExit(int pid, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        while (ProcessAlive(pid)) { cts.Token.ThrowIfCancellationRequested(); await Task.Delay(20, cts.Token); }
    }
}
