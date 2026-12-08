using System.Collections.Immutable;
using GodotLaws.Core;

namespace GodotLaws.Core.Tests.Execution;

public sealed class LawExecutorTests
{
    private static VerificationLimits Limits(long total = 100_000, long perLaw = 100_000, int depth = 8, int display = 200) =>
        new(total, perLaw, depth, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(1),
            10_000, display, 16, 10_000, 65_536);

    [Fact]
    public void T05S01_ExhaustsCartesianProductWithLastParameterFastest()
    {
        DamageLaw.Calls = 0;
        var report = LawExecutor.Run([typeof(DamageLaw)], Limits());

        Assert.Equal(VerificationOutcome.Passed, report.Outcome);
        Assert.Equal(10_201, DamageLaw.Calls);
        Assert.Equal(10_201, Assert.Single(report.Laws).Coverage.CheckedCases);
        Assert.Equal(10_201, report.Coverage.RequiredCases);
        Assert.True(report.Coverage.SelectedScopeExhausted);

        OrderingLaw.Seen.Clear();
        LawExecutor.Run([typeof(OrderingLaw)], Limits());
        Assert.Equal([(0, 0), (0, 1), (1, 0), (1, 1)], OrderingLaw.Seen);
    }

    [Fact]
    public void T05S02_FirstFalseAndExceptionStopOnlyTheirLaws()
    {
        FirstFailure.Calls = 0;
        LaterLaw.Calls = 0;
        var messages = new List<WorkerMessage>();
        var report = LawExecutor.Run([typeof(FirstFailure), typeof(LaterLaw)], Limits(), progress: messages.Add);

        Assert.Equal(VerificationOutcome.Failed, report.Outcome);
        Assert.Equal(3, FirstFailure.Calls);
        Assert.Equal(2, LaterLaw.Calls);
        var failed = report.Laws.Single(l => l.DisplayName == "first failure");
        Assert.Equal(3, failed.Coverage.CheckedCases);
        Assert.Equal(4, failed.Coverage.RequiredCases);
        Assert.Equal(VerificationOutcome.Failed, failed.Outcome);
        Assert.Equal("returned false", Assert.Single(failed.Diagnostics).Message);
        Assert.Equal("2", Assert.Single(failed.Counterexample!.Parameters).Value.Display.Split(':').Last());
        Assert.Null(failed.Counterexample.Exception);
        Assert.Equal(VerificationOutcome.Passed, report.Laws.Single(l => l.DisplayName == "later").Outcome);
        Assert.Equal(5, messages.OfType<CaseCompleted>().Count());
        Assert.IsType<WorkerReady>(messages[0]);
        Assert.IsType<WorkerFinished>(messages[^1]);

        var thrown = LawExecutor.Run([typeof(ThrowLaw)], Limits()).Laws.Single();
        Assert.Equal(VerificationOutcome.Failed, thrown.Outcome);
        Assert.Equal(2, thrown.Coverage.CheckedCases);
        Assert.Contains("InvalidOperationException", thrown.Counterexample!.Exception!.TypeName);
        Assert.Equal("boom", thrown.Counterexample.Exception.Message);
    }

    [Fact]
    public void T05S03_ExactAndShortLimitsDistinguishCompletion()
    {
        var exact = LawExecutor.Run([typeof(FourCases)], Limits(perLaw: 4));
        Assert.Equal(VerificationOutcome.Passed, exact.Outcome);
        Assert.Equal(4, exact.Coverage.CheckedCases);
        Assert.True(exact.Coverage.SelectedScopeExhausted);

        var shortRun = LawExecutor.Run([typeof(FourCases)], Limits(perLaw: 3));
        Assert.Equal(VerificationOutcome.Incomplete, shortRun.Outcome);
        Assert.Equal(3, shortRun.Coverage.CheckedCases);
        Assert.Equal(4, shortRun.Coverage.RequiredCases);
        Assert.False(shortRun.Coverage.SelectedScopeExhausted);
    }

    [Fact]
    public void ParameterlessLawRunsOnceAndGlobalLimitLeavesLaterLawIncomplete()
    {
        Parameterless.Calls = 0;
        var once = LawExecutor.Run([typeof(Parameterless)], Limits());
        Assert.Equal(1, Parameterless.Calls);
        Assert.Equal(1, once.Coverage.CheckedCases);

        var report = LawExecutor.Run([typeof(FourCases), typeof(LaterLaw)], Limits(total: 5));
        Assert.Equal(VerificationOutcome.Incomplete, report.Outcome);
        Assert.Equal(5, report.Coverage.CheckedCases);
        Assert.Equal(6, report.Coverage.RequiredCases);
        Assert.Equal(1, report.Laws.Single(l => l.DisplayName == "later").Coverage.CheckedCases);

        var unstarted = LawExecutor.Run([typeof(FourCases), typeof(LaterLaw)], Limits(total: 4));
        Assert.Equal(VerificationOutcome.Incomplete, unstarted.Outcome);
        Assert.Equal(0, unstarted.Laws.Single(l => l.DisplayName == "later").Coverage.CheckedCases);
        Assert.Equal(4, unstarted.Coverage.CheckedCases);

        var perLaw = LawExecutor.Run([typeof(FourCases), typeof(LaterLaw)], Limits(perLaw: 1));
        Assert.Equal(2, perLaw.Coverage.CheckedCases);
        Assert.All(perLaw.Laws, law => Assert.Equal(VerificationOutcome.Incomplete, law.Outcome));
    }

    [Fact]
    public void InvalidDomainInUnselectedLawPreventsEveryInvocation()
    {
        FirstFailure.Calls = 0;
        var messages = new List<WorkerMessage>();
        var report = LawExecutor.Run([typeof(FirstFailure), typeof(InvalidDomainLaw)], Limits(),
            nameof(FirstFailure.FailOnThird), messages.Add);

        Assert.Equal(VerificationOutcome.Error, report.Outcome);
        Assert.All(report.Diagnostics, diagnostic => Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
        Assert.Equal(0, FirstFailure.Calls);
        Assert.Equal(0, report.Coverage.CheckedCases);
        Assert.DoesNotContain(messages, m => m is WorkerReady or CaseCompleted);

        var limited = LawExecutor.Run([typeof(FirstFailure)], Limits() with { ValuesPerDomain = 2 },
            progress: messages.Add);
        Assert.Equal(VerificationOutcome.Incomplete, limited.Outcome);
        Assert.All(limited.Diagnostics, diagnostic => Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity));
        Assert.Equal(0, limited.Coverage.CheckedCases);
        Assert.Equal(0, FirstFailure.Calls);
    }

    [Fact]
    public void T06S01_ShortestFailureWinsAcrossInitialStates()
    {
        ShortestTrace.Seen.Clear();
        var report = LawExecutor.Run([typeof(ShortestTrace)], Limits());
        var result = Assert.Single(report.Laws);

        Assert.Equal(VerificationOutcome.Failed, result.Outcome);
        Assert.Equal(6, result.Coverage.CheckedCases); // 2 empty + 3 length-one for A + 1 length-one for B
        Assert.Single(result.Counterexample!.Actions);
        Assert.Equal(1, result.Counterexample.Address.ParameterIndices[0]);
        Assert.Equal(0, result.Counterexample.Address.ActionIndices[0]);
        Assert.DoesNotContain(ShortestTrace.Seen, entry => entry.Depth == 2);
    }

    [Fact]
    public void T06S02_EmptyTraceCountsAndDeclaredDepthSurvivesCap()
    {
        TraceCounts.EmptyCalls = 0;
        var full = LawExecutor.Run([typeof(TraceCounts)], Limits());
        Assert.Equal(VerificationOutcome.Passed, full.Outcome);
        Assert.Equal(14, full.Coverage.CheckedCases);
        Assert.Equal(2, TraceCounts.EmptyCalls);
        Assert.Equal(2, Assert.Single(full.Laws).DeclaredTraceDepth);

        var capped = LawExecutor.Run([typeof(TraceCounts)], Limits(depth: 1));
        Assert.Equal(VerificationOutcome.Incomplete, capped.Outcome);
        Assert.Equal(6, capped.Coverage.CheckedCases);
        Assert.Equal(14, capped.Coverage.RequiredCases);
        Assert.Equal(2, Assert.Single(capped.Laws).DeclaredTraceDepth);
        Assert.Equal(1, Assert.Single(capped.Laws).ExecutionTraceDepthLimit);

        var zero = LawExecutor.Run([typeof(ZeroTrace)], Limits(depth: 0));
        Assert.Equal(2, zero.Coverage.CheckedCases);
        Assert.Equal(VerificationOutcome.Passed, zero.Outcome);

        TraceOrder.Seen.Clear();
        var ordered = LawExecutor.Run([typeof(TraceOrder)], Limits());
        Assert.Equal(VerificationOutcome.Passed, ordered.Outcome);
        Assert.Equal(new[] { "0:", "1:", "0:0", "0:1", "1:0", "1:1" }, TraceOrder.Seen);
    }

    [Fact]
    public void TraceApplyUsesReducerAndRejectedActionsPreserveStateAndEvents()
    {
        var result = LawExecutor.Run([typeof(RejectionLaw)], Limits());
        Assert.Equal(VerificationOutcome.Passed, result.Outcome);
        Assert.Equal(3, result.Coverage.CheckedCases);
        Assert.Equal(new RejectionState(0), Trace.Apply(new RejectionState(0), new[] { 1, 1 }, RejectionLaw.Reduce));
    }

    [Fact]
    public void CounterexampleFormattingTruncatesWithinTinyBudget()
    {
        var report = LawExecutor.Run([typeof(LongValueLaw)], Limits(display: 8));
        var value = Assert.Single(Assert.Single(report.Laws).Counterexample!.Parameters).Value;
        Assert.True(value.Truncated);
        Assert.True(value.Display.Length <= 8);
        Assert.Equal(VerificationOutcome.Failed, report.Outcome);
    }

    [Fact]
    public void SharedDisplayBudgetBoundsTraceValuesAndThrownMessage()
    {
        var report = LawExecutor.Run([typeof(LongTraceException)], Limits(display: 9));
        var law = Assert.Single(report.Laws);
        var example = law.Counterexample!;
        var displayed = example.Parameters.Sum(p => p.Value.Display.Length) +
            example.Actions.Sum(a => a.Display.Length) + example.Exception!.Message.Length;
        Assert.True(displayed <= 9);
        Assert.True(example.DisplayTruncated);
        Assert.All(example.Parameters, p => Assert.True(p.Value.Truncated));
        Assert.All(example.Actions, a => Assert.True(a.Truncated));
        Assert.DoesNotContain(new string('x', 30), Assert.Single(law.Diagnostics).Message);
        Assert.Equal(VerificationOutcome.Failed, law.Outcome);
    }

    [Fact]
    public void CancellationInLastInvocationIsIncompleteAndPreCancellationSkipsProviders()
    {
        using var during = new CancellationTokenSource();
        CancellationFinal.TokenSource = during;
        var final = LawExecutor.Run([typeof(CancellationFinal)], Limits(), cancellationToken: during.Token);
        Assert.Equal(VerificationOutcome.Incomplete, final.Outcome);
        Assert.Equal(1, final.Coverage.CheckedCases);
        Assert.False(final.Coverage.SelectedScopeExhausted);

        CountingProvider.Calls = 0;
        using var before = new CancellationTokenSource();
        before.Cancel();
        var preCancelled = LawExecutor.Run([typeof(ProviderLaw)], Limits(), cancellationToken: before.Token);
        Assert.Equal(VerificationOutcome.Incomplete, preCancelled.Outcome);
        Assert.All(preCancelled.Diagnostics, diagnostic => Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity));
        Assert.Equal(0, CountingProvider.Calls);
    }

    [Fact]
    public void HugeDeclaredTraceCountDoesNotOverflowOrAllocateSequences()
    {
        var report = LawExecutor.Run([typeof(HugeTrace)], Limits(total: 1, perLaw: 1));
        Assert.Equal(VerificationOutcome.Incomplete, report.Outcome);
        Assert.Equal(1, report.Coverage.CheckedCases);
        Assert.Null(report.Coverage.RequiredCases);
        Assert.Null(Assert.Single(report.Laws).Coverage.RequiredCases);
        Assert.Equal(int.MaxValue, Assert.Single(report.Laws).DeclaredTraceDepth);
    }

    [Fact]
    public void FailedLawCannotHideIncompleteFinalLawAtAggregateCoverage()
    {
        using var cancel = new CancellationTokenSource();
        MixedFinalCancellation.TokenSource = cancel;
        var report = LawExecutor.Run([typeof(MixedFinalCancellation)], Limits(), cancellationToken: cancel.Token);

        Assert.Equal(VerificationOutcome.Failed, report.Outcome);
        Assert.Equal(2, report.Coverage.CheckedCases);
        Assert.Equal(2, report.Coverage.RequiredCases);
        Assert.Equal(VerificationOutcome.Incomplete, report.Laws[1].Outcome);
        Assert.False(report.Laws[1].Coverage.SelectedScopeExhausted);
        Assert.False(report.Coverage.SelectedScopeExhausted);
        Assert.False(report.Coverage.FullSuiteExhausted);
    }

    public static class DamageLaw
    {
        public static int Calls;
        [Law("damage")]
        public static bool Check([IntRange(0, 100)] int hp, [IntRange(0, 100)] int damage)
        { Calls++; return Math.Max(0, hp - damage) <= hp; }
    }
    public static class OrderingLaw
    {
        public static readonly List<(int, int)> Seen = [];
        [Law("order")]
        public static bool Check([IntRange(0, 1)] int a, [IntRange(0, 1)] int b)
        { Seen.Add((a, b)); return true; }
    }
    public static class FirstFailure
    {
        public static int Calls;
        [Law("first failure")]
        public static bool FailOnThird([IntRange(0, 3)] int value) { Calls++; return value != 2; }
    }
    public static class LaterLaw
    {
        public static int Calls;
        [Law("later")]
        public static bool Check([IntRange(0, 1)] int value) { Calls++; return true; }
    }
    public static class ThrowLaw
    {
        [Law("throw")]
        public static bool Check([IntRange(0, 2)] int value) => value == 1 ? throw new InvalidOperationException("boom") : true;
    }
    public static class FourCases
    {
        [Law("four")]
        public static bool Check([IntRange(0, 3)] int value) => true;
    }
    public static class Parameterless
    {
        public static int Calls;
        [Law("once")]
        public static bool Check() { Calls++; return true; }
    }
    public sealed class EmptyProvider : IFiniteDomain<int>
    {
        public IReadOnlyList<int> GetValues() => [];
    }
    public static class InvalidDomainLaw
    {
        [Law("invalid")]
        public static bool Check([FromDomain(typeof(EmptyProvider))] int value) => true;
    }
    public sealed class States : IFiniteDomain<int>
    {
        public IReadOnlyList<int> GetValues() => [0, 1];
    }
    public static class ShortestTrace
    {
        public static readonly List<(int State, int Depth)> Seen = [];
        [TraceLaw("shortest", MaxDepth = 2)]
        public static bool Check([FromDomain(typeof(States))] int initial,
            [IntRange(0, 2)] IReadOnlyList<int> actions)
        {
            Seen.Add((initial, actions.Count));
            return !(initial == 1 && actions.Count == 1 && actions[0] == 0) &&
                   !(initial == 0 && actions.Count == 2);
        }
    }
    public static class TraceCounts
    {
        public static int EmptyCalls;
        [TraceLaw("counts", MaxDepth = 2)]
        public static bool Check([FromDomain(typeof(States))] int initial,
            [IntRange(0, 1)] IReadOnlyList<int> actions)
        { if (actions.Count == 0) EmptyCalls++; return true; }
    }
    public static class ZeroTrace
    {
        [TraceLaw("zero", MaxDepth = 0)]
        public static bool Check([FromDomain(typeof(States))] int initial,
            [IntRange(0, 1)] IReadOnlyList<int> actions) => actions.Count == 0;
    }
    public static class TraceOrder
    {
        public static readonly List<string> Seen = [];
        [TraceLaw("trace order", MaxDepth = 1)]
        public static bool Check([FromDomain(typeof(States))] int initial,
            [IntRange(0, 1)] IReadOnlyList<int> actions)
        {
            Assert.IsType<ImmutableArray<int>>(actions);
            Seen.Add($"{initial}:{string.Join(",", actions)}");
            return true;
        }
    }
    public sealed record RejectionState(int Value);
    public sealed record RejectionEvent(string Name);
    public static class RejectionLaw
    {
        public static TransitionResult<RejectionState, RejectionEvent> Reduce(RejectionState state, int action) =>
            action == 1 ? new(state, []) : new(new RejectionState(state.Value + 1), [new("accepted")]);

        [TraceLaw("rejections", MaxDepth = 2)]
        public static bool Check([FromDomain(typeof(RejectionStates))] RejectionState initial,
            [FromDomain(typeof(RejectionActions))] IReadOnlyList<int> actions)
        {
            var state = initial;
            foreach (var action in actions)
            {
                var transition = Reduce(state, action);
                if (action == 1 && (transition.State != state || !transition.Events.IsEmpty)) return false;
                state = transition.State;
            }
            return Trace.Apply(initial, actions, Reduce) == state;
        }
    }
    public sealed class RejectionStates : IFiniteDomain<RejectionState>
    { public IReadOnlyList<RejectionState> GetValues() => [new(0)]; }
    public sealed class RejectionActions : IFiniteDomain<int>
    { public IReadOnlyList<int> GetValues() => [1]; }
    public sealed class StringDomain : IFiniteDomain<string>
    { public IReadOnlyList<string> GetValues() => ["abcdefghijklmnopqrstuvwxyz"]; }
    public static class LongValueLaw
    {
        [Law("long")]
        public static bool Check([FromDomain(typeof(StringDomain))] string value) => false;
    }
    public static class LongTraceException
    {
        [TraceLaw("long trace exception", MaxDepth = 2)]
        public static bool Check([FromDomain(typeof(StringDomain))] string initial,
            [FromDomain(typeof(StringDomain))] IReadOnlyList<string> actions)
        {
            if (actions.Count == 2) throw new InvalidOperationException(new string('x', 1000));
            return true;
        }
    }
    public static class CancellationFinal
    {
        public static CancellationTokenSource TokenSource = null!;
        [Law("cancel final")]
        public static bool Check() { TokenSource.Cancel(); return true; }
    }
    public static class HugeTrace
    {
        [TraceLaw("huge", MaxDepth = int.MaxValue)]
        public static bool Check([FromDomain(typeof(States))] int initial,
            [IntRange(0, 1)] IReadOnlyList<int> actions) => true;
    }
    public static class MixedFinalCancellation
    {
        public static CancellationTokenSource TokenSource = null!;
        [Law("fails")]
        public static bool A_Fails() => false;
        [Law("cancels")]
        public static bool B_Cancels() { TokenSource.Cancel(); return true; }
    }
    public sealed class CountingProvider : IFiniteDomain<int>
    {
        public static int Calls;
        public IReadOnlyList<int> GetValues() { Calls++; return [1]; }
    }
    public static class ProviderLaw
    {
        [Law("provider")]
        public static bool Check([FromDomain(typeof(CountingProvider))] int value) => true;
    }
}
