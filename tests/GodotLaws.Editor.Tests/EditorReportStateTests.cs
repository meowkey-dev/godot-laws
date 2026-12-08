using System.Collections.Immutable;
using GodotLaws.Core;
using GodotLaws.Editor;
using Xunit;

namespace GodotLaws.Editor.Tests;

public sealed class EditorReportStateTests
{
    [Fact]
    public void BeginAndMalformedOutputClearPreviousGreenState()
    {
        var state = new EditorReportState();
        state.Complete(Json(VerificationOutcome.Passed), 0);
        Assert.Contains("Passed", state.Status);
        state.Begin();
        Assert.DoesNotContain("Passed", state.Status);
        state.Complete("{\"schemaVersion\":1}", 0);
        Assert.Null(state.Report);
        Assert.Contains("Error", state.Status);
    }

    [Fact]
    public void FocusedReportIsLabelledAndCanBeFilteredWithoutChangingCoverage()
    {
        var state = new EditorReportState();
        state.Complete(Json(VerificationOutcome.Failed, VerificationScopeKind.Laws), 1);
        Assert.Contains("Focused", state.Status);
        Assert.Contains("1 passed", state.Status);
        Assert.Contains("1 failed", state.Status);
        Assert.Equal(2, state.VisibleLaws("").Count);
        Assert.Single(state.VisibleLaws("other"));
        Assert.Equal(2, state.Report!.Coverage.CheckedCases);
        Assert.Contains("action[0]", state.Details(state.VisibleLaws("first")[0]));
    }

    [Fact]
    public void ExitCodeMismatchAndCancelNeverAppearGreen()
    {
        var state = new EditorReportState();
        state.Complete(Json(VerificationOutcome.Passed), 2);
        Assert.Null(state.Report);
        Assert.Contains("Error", state.Status);
        state.Complete(Json(VerificationOutcome.Passed), 0);
        state.Cancel();
        Assert.Null(state.Report);
        Assert.Contains("Incomplete", state.Status);
    }

    private static string Json(VerificationOutcome outcome, VerificationScopeKind scope = VerificationScopeKind.Suite)
    {
        var address = new CaseAddress(1, "A.First()", null, [], [0]);
        var example = new Counterexample(address, null, "godot-laws verify --case abc", [],
            [new ValueSnapshot("System.Int32", "7")]);
        var first = new LawResult("A.First()", "first", VerificationOutcome.Failed,
            new Coverage(1, 2, false, false), [], example, new SourceLocation("Game.Laws/Laws.cs", 12));
        var other = new LawResult("A.Other()", "other", VerificationOutcome.Passed,
            new Coverage(1, 1, true, false), []);
        var laws = outcome == VerificationOutcome.Passed
            ? ImmutableArray.Create(first with { Outcome = VerificationOutcome.Passed,
                Counterexample = null, Coverage = new Coverage(1, 1, true, false) }, other)
            : ImmutableArray.Create(first, other);
        var report = new VerificationReport(1, "0.1.0", new VerificationScope(scope,
                laws.Select(law => law.LawId).ToImmutableArray()), outcome,
            DateTimeOffset.UtcNow, TimeSpan.FromSeconds(1), null, [], null, laws,
            outcome == VerificationOutcome.Passed ? new Coverage(2, 2, true, scope == VerificationScopeKind.Suite)
                : new Coverage(2, 3, false, false), []);
        return ReportRenderer.ToJson(report);
    }
}
