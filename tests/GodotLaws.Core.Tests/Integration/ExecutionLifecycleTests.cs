using GodotLaws.Core;

namespace GodotLaws.Core.Tests.Integration;

public sealed class ExecutionLifecycleTests
{
    private static VerificationLimits Limits => new(100, 100, 4,
        TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(2), 100, 1024, 16, 100, 4096);

    [Fact]
    public void ProgressAndReportAgreeWhenOneLawFailsAndAnotherPasses()
    {
        // SPEC Failures; PLAN T05/T07 integration contract.
        var messages = new List<WorkerMessage>();
        var report = LawExecutor.Run([typeof(MixedLaws)], Limits, progress: messages.Add);

        Assert.Equal(VerificationOutcome.Failed, report.Outcome);
        Assert.Equal(3, report.Coverage.CheckedCases);
        Assert.Equal(4, report.Coverage.RequiredCases);
        Assert.False(report.Coverage.SelectedScopeExhausted);
        var ready = Assert.IsType<WorkerReady>(messages[0]);
        Assert.Equal(report.Laws.Select(law => law.LawId), ready.LawIds);
        Assert.Equal(new long[] { 1, 1, 2 }, messages.OfType<CaseCompleted>().Select(m => m.CheckedCases));
        Assert.Equal(report.Laws, messages.OfType<LawCompleted>().Select(m => m.Result));
        Assert.Equal(report, Assert.IsType<WorkerFinished>(messages[^1]).Report);
        Assert.Single(messages.OfType<WorkerReady>());
        Assert.Single(messages.OfType<WorkerFinished>());
        Assert.Equal(VerificationOutcome.Failed, report.Laws[0].Outcome);
        Assert.Equal(VerificationOutcome.Passed, report.Laws[1].Outcome);
        Assert.StartsWith("glc1.", report.Laws[0].Counterexample!.StableCaseId);
    }

    [Fact]
    public void InvalidDomainPreventsReadyOrAnyCaseEvenForSelectedValidLaw()
    {
        // SPEC requires full validation before executing; focused scope cannot hide bad domains.
        var messages = new List<WorkerMessage>();
        var report = LawExecutor.Run([typeof(MixedLaws), typeof(InvalidDomainLaw)], Limits,
            selector: nameof(MixedLaws.B_Passes), progress: messages.Add);

        Assert.Equal(VerificationOutcome.Error, report.Outcome);
        Assert.Equal(0, report.Coverage.CheckedCases);
        Assert.Empty(messages.OfType<WorkerReady>());
        Assert.Empty(messages.OfType<CaseCompleted>());
        Assert.Equal(report, Assert.IsType<WorkerFinished>(messages[^1]).Report);
    }

    [Fact]
    public void HugeDeclaredTraceSpaceStopsAtBudgetWithoutOverflowOrEagerEnumeration()
    {
        var report = LawExecutor.Run([typeof(HugeTraceLaw)], Limits with { CasesPerLaw = 2 });

        Assert.Equal(VerificationOutcome.Incomplete, report.Outcome);
        Assert.Equal(2, report.Coverage.CheckedCases);
        Assert.Null(report.Coverage.RequiredCases);
        Assert.False(report.Coverage.SelectedScopeExhausted);
        var law = Assert.Single(report.Laws);
        Assert.Equal(int.MaxValue, law.DeclaredTraceDepth);
        Assert.Equal(4, law.ExecutionTraceDepthLimit);
    }

    public static class MixedLaws
    {
        [Law("fails on first input")]
        public static bool A_Fails(bool value) => value;
        [Law("all inputs pass")]
        public static bool B_Passes(bool value) => true;
    }

    public static class InvalidDomainLaw
    {
        [Law("empty domain")]
        public static bool Empty([FromDomain(typeof(EmptyDomain))] int value) => true;
    }

    public sealed class EmptyDomain : IFiniteDomain<int>
    {
        public IReadOnlyList<int> GetValues() => [];
    }

    public static class HugeTraceLaw
    {
        [TraceLaw("huge bounded search", MaxDepth = int.MaxValue)]
        public static bool Check(bool initial, IReadOnlyList<bool> actions) => true;
    }
}
