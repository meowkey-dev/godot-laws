using System.Collections.Immutable;
using System.Diagnostics;
using GodotLaws.Core;
namespace GodotLaws.Core.Tests.Planning;
public sealed class CoverageInspectionTests
{
    private static VerificationLimits Limits => new(10000, 10000, 3, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(1), 100, 2048, 16, 100, 8192);
    [Fact]
    public void InspectionCountsWithoutInvokingThrowingLawBodies()
    {
        var report = CoverageInspector.Inspect([typeof(Throwing)], Limits);
        Assert.Equal(InspectionStatus.Ready, report.Status);
        Assert.False(report.LawsExecuted);
        Assert.Equal(15, report.RequiredCases);
        Assert.Equal(new long?[] { 6, 9 }, report.Laws.Select(l => l.RequiredCases).ToArray());
    }
    [Fact]
    public void CountsAndFingerprintMatchFullVerification()
    {
        var planned = CoverageInspector.Inspect([typeof(Valid)], Limits);
        var executed = LawExecutor.Run([typeof(Valid)], Limits);
        Assert.Equal(executed.Coverage.RequiredCases, planned.RequiredCases);
        Assert.Equal(executed.CoverageFingerprint, planned.CoverageFingerprint);
        Assert.Equal(32, planned.RequiredCases);
    }
    [Fact]
    public void CapsWarnButDoNotChangeRequiredCoverageOrReadyStatus()
    {
        var report = CoverageInspector.Inspect([typeof(Valid)], Limits with
        {
            TotalCases = 2,
            CasesPerLaw = 2,
            TraceDepth = 0
        });
        Assert.Equal(InspectionStatus.Ready, report.Status);
        Assert.Equal(32, report.RequiredCases);
        Assert.True(report.ExceedsTotalCases);
        var trace = Assert.Single(report.Laws.Where(l => l.Kind == DiscoveredLawKind.Trace));
        Assert.Equal(0, trace.EffectiveTraceDepth);
        Assert.Equal(2, trace.DepthLimitedCases);
        Assert.Equal(30, trace.RequiredCases);
        Assert.True(trace.ExceedsCasesPerLaw);
        Assert.Contains(report.Diagnostics, d => d.Code == "TraceDepthLimit");
    }
    [Fact]
    public void SingleActionIntMaxDepthUsesBoundedArithmetic()
    {
        var timer = Stopwatch.StartNew();
        var report = CoverageInspector.Inspect([typeof(Single)], Limits);
        Assert.Equal(4294967296L, report.RequiredCases);
        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(1));
    }
    [Fact]
    public void ExponentialOverflowReturnsNullAndWarningPromptly()
    {
        var report = CoverageInspector.Inspect([typeof(Huge)], Limits);
        Assert.Equal(InspectionStatus.Ready, report.Status);
        Assert.Null(report.RequiredCases);
        Assert.Null(report.Laws[0].RequiredCases);
        Assert.Equal(15, report.Laws[0].DepthLimitedCases);
        Assert.Contains(report.Diagnostics, d => d.Code == "CountOverflow");
    }
    [Fact]
    public void InvalidUnselectedDomainCannotBeHidden()
    {
        var report = CoverageInspector.Inspect([typeof(BadDomainLaw), typeof(Valid)], Limits, "Zero");
        Assert.Equal(InspectionStatus.Error, report.Status);
        Assert.Empty(report.Laws);
        Assert.Contains(report.Diagnostics, d => d.Code == "DomainInvalid");
    }
    [Fact]
    public void UnknownSelectorErrorsAndPreCancelledSetupIsIncomplete()
    {
        var error = CoverageInspector.Inspect([typeof(Valid)], Limits, "missing");
        Assert.Equal(InspectionStatus.Error, error.Status);
        Assert.Equal(new[] { "missing" }, error.Scope.SelectedIdentifiers);
        Assert.Equal(InspectionStatus.Incomplete, CoverageInspector.Inspect([typeof(Valid)], Limits, cancellationToken: new CancellationToken(true)).Status);
    }
    [Fact]
    public void FocusedPlanRetainsWholeSuiteFingerprint()
    {
        var all = CoverageInspector.Inspect([typeof(Valid)], Limits);
        var one = CoverageInspector.Inspect([typeof(Valid)], Limits, "Zero");
        Assert.Equal(all.CoverageFingerprint, one.CoverageFingerprint);
        Assert.Equal(1, one.RequiredCases);
        Assert.Equal(VerificationScopeKind.Laws, one.Scope.Kind);
    }
    [Fact]
    public void ExactBudgetsFitAndDomainLimitsRemainIncomplete()
    {
        var fitting = CoverageInspector.Inspect([typeof(Valid)], Limits with { TotalCases = 32, CasesPerLaw = 30 });
        Assert.False(fitting.ExceedsTotalCases);
        Assert.All(fitting.Laws, law => Assert.False(law.ExceedsCasesPerLaw));
        var limited = CoverageInspector.Inspect([typeof(Valid)], Limits with { ValuesPerDomain = 1 }, "Zero");
        Assert.Equal(InspectionStatus.Incomplete, limited.Status);
        Assert.Equal(new[] { "Zero" }, limited.Scope.SelectedIdentifiers);
        Assert.Null(limited.RequiredCases);
        Assert.Contains(limited.Diagnostics, diagnostic => diagnostic.Code == "DomainIncomplete");
    }

    [Fact]
    public void AggregateOverflowWarnsWhileIndividualCountsRemainExact()
    {
        var report = CoverageInspector.Inspect([typeof(AggregateHuge)], Limits);
        Assert.Null(report.RequiredCases);
        Assert.All(report.Laws, law => Assert.Equal(9223372036854775806L, law.RequiredCases));
        Assert.Contains(report.Diagnostics, diagnostic => diagnostic.Code == "CountOverflow" && diagnostic.LawId == null);
        Assert.Equal(InspectionStatus.Ready, InspectionRenderer.FromJson(InspectionRenderer.ToJson(report)).Status);
    }

    public static class AggregateHuge
    {
        [TraceLaw("first", MaxDepth = 61)] public static bool First(bool state, IReadOnlyList<bool> actions) => throw new Exception();
        [TraceLaw("second", MaxDepth = 61)] public static bool Second(bool state, IReadOnlyList<bool> actions) => throw new Exception();
    }

    public static class Throwing
    {
        [Law("law")] public static bool Finite(bool a, [IntRange(0, 2)] int b) => throw new Exception("must never invoke");
        [TraceLaw("trace", MaxDepth = 1)] public static bool Trace([IntRange(0, 2)] int s, IReadOnlyList<bool> actions) => throw new Exception("must never invoke");
    }
    public static class Valid
    {
        [Law("law")] public static bool Zero() => true;
        [Law("law")] public static bool One() => true;
        [TraceLaw("trace", MaxDepth = 3)] public static bool Trace(bool s, IReadOnlyList<bool> actions) => true;
    }
    public sealed class OneAction : IFiniteDomain<int>
    {
        public IReadOnlyList<int> GetValues() => new[] { 1 };
    }
    public static class Single
    {
        [TraceLaw("trace", MaxDepth = int.MaxValue)] public static bool Trace(bool s, [FromDomain(typeof(OneAction))] IReadOnlyList<int> a) => throw new Exception();
    }
    public static class Huge
    {
        [TraceLaw("trace", MaxDepth = int.MaxValue)] public static bool Trace([IntRange(0, 0)] int s, IReadOnlyList<bool> a) => throw new Exception();
    }
    public sealed class BadDomain : IFiniteDomain<int>
    {
        public IReadOnlyList<int> GetValues() => new[] { 1, 1 };
    }
    public static class BadDomainLaw
    {
        [Law("law")] public static bool Bad([FromDomain(typeof(BadDomain))] int x) => true;
    }
}
