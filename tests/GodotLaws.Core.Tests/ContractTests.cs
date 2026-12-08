using System.Collections.Immutable;
using System.Text.Json;
using GodotLaws.Core;

namespace GodotLaws.Core.Tests;

public sealed class ContractTests
{
    [Fact]
    public void OutcomesUseDocumentedPrecedenceRegardlessOfOrder()
    {
        Assert.Equal(VerificationOutcome.Error, OutcomeRules.Aggregate([]));
        Assert.Equal(VerificationOutcome.Failed, OutcomeRules.Aggregate([
            VerificationOutcome.Incomplete, VerificationOutcome.Passed, VerificationOutcome.Failed]));
        Assert.Equal(VerificationOutcome.Error, OutcomeRules.Aggregate([
            VerificationOutcome.Error, VerificationOutcome.Failed, VerificationOutcome.Incomplete]));
        Assert.Equal(VerificationOutcome.Incomplete, OutcomeRules.Aggregate([
            VerificationOutcome.Passed, VerificationOutcome.Incomplete]));
        Assert.Equal(VerificationOutcome.Passed, OutcomeRules.Aggregate([VerificationOutcome.Passed]));
    }

    [Theory]
    [InlineData(VerificationOutcome.Passed, 0)]
    [InlineData(VerificationOutcome.Failed, 1)]
    [InlineData(VerificationOutcome.Error, 2)]
    [InlineData(VerificationOutcome.Incomplete, 3)]
    public void ExitCodesMatchContract(VerificationOutcome outcome, int code) =>
        Assert.Equal(code, OutcomeRules.ExitCode(outcome));

    [Fact]
    public void ProtocolRoundTripsStartupFailureWithoutAssemblyOrCase()
    {
        var report = new VerificationReport(1, "preview",
            new(VerificationScopeKind.Suite, []), VerificationOutcome.Error,
            DateTimeOffset.UnixEpoch, TimeSpan.Zero, null, [], null, [],
            new(0, null, false, false), [new("build.failed", "Build failed.")]);
        var envelope = new WorkerEnvelope(WorkerProtocol.Version, "run-1", 0,
            new WorkerFinished(report));
        var parsed = JsonSerializer.Deserialize<WorkerEnvelope>(JsonSerializer.Serialize(envelope));
        var finished = Assert.IsType<WorkerFinished>(parsed!.Message);
        Assert.Equal(VerificationOutcome.Error, finished.Report.Outcome);
        Assert.Null(finished.Report.LawAssembly);
        Assert.Empty(finished.Report.Laws);
        Assert.Equal("build.failed", Assert.Single(finished.Report.Diagnostics).Code);
    }

    [Fact]
    public void FocusedPassAndEarlyFailureHaveIndependentCoverage()
    {
        var focused = new LawResult("law", "example", VerificationOutcome.Passed,
            new(1, 1, true, false), []);
        var failed = focused with { Outcome = VerificationOutcome.Failed, Coverage = new(1, 10, false, false) };
        Assert.True(focused.Coverage.SelectedScopeExhausted);
        Assert.False(focused.Coverage.FullSuiteExhausted);
        Assert.False(failed.Coverage.SelectedScopeExhausted);
    }

    [Fact]
    public void LimitsPermitZeroDepthButRejectNonpositiveBudgets()
    {
        var limits = new VerificationLimits(100, 100, 0, TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(1), 100, 1024, 16, 100, 4096);
        limits.Validate();
        Assert.Throws<ArgumentOutOfRangeException>(() => (limits with { TotalCases = 0 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (limits with { TraceDepth = -1 }).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => (limits with { WallClockDuration = TimeSpan.Zero }).Validate());
    }

    [Fact]
    public void AuthoringExamplesCompileAgainstContracts()
    {
        Assert.True(ExampleLaws.DamageNeverHeals(100, 20));
        Assert.True(ExampleLaws.CounterNeverDecreases(new(0), [1, 2]));
        Assert.Single(new StateDomain().GetValues());
    }

    public sealed record State(int Value);
    public sealed class StateDomain : IFiniteDomain<State>
    {
        public IReadOnlyList<State> GetValues() => ImmutableArray.Create(new State(0));
    }
    public sealed class ActionDomain : IFiniteDomain<int>
    {
        public IReadOnlyList<int> GetValues() => ImmutableArray.Create(0, 1, 2);
    }
    public static class ExampleLaws
    {
        [Law("damage never heals")]
        public static bool DamageNeverHeals([IntRange(0, 100)] int hp, [IntRange(0, 100)] int damage)
            => Math.Max(0, hp - damage) <= hp;

        [TraceLaw("counter never decreases", MaxDepth = 3)]
        public static bool CounterNeverDecreases([FromDomain(typeof(StateDomain))] State initial,
            [FromDomain(typeof(ActionDomain))] IReadOnlyList<int> actions)
            => actions.Aggregate(initial.Value, (value, action) => value + action) >= initial.Value;
    }
}
