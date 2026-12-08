using System.Collections.Immutable;
using GodotLaws.Core;

namespace GodotLaws.Core.Tests.Replay;

public sealed class ReplayTests
{
    private static VerificationLimits Limits => new(100, 100, 3, TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(1), 100, 200, 12, 100, 4096);
    private static ReplayContext Context(string hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
        string gameHash = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb") =>
        new([new CoverageInput("Game.Laws/Laws.cs", hash)],
            new AssemblyIdentity("Game.Laws", hash),
            [new AssemblyIdentity("Game.Core", gameHash)]);

    [Fact]
    public void T08_FingerprintIsSuiteWideAndIndependentOfGameBinaryHash()
    {
        var suite = LawExecutor.Run([typeof(FiniteLaws)], Limits, replayContext: Context());
        var focused = LawExecutor.Run([typeof(FiniteLaws)], Limits, selector: nameof(FiniteLaws.A_Fails),
            replayContext: Context(gameHash: new string('c', 64)));
        var changedInput = LawExecutor.Run([typeof(FiniteLaws)], Limits, replayContext: Context(new string('d', 64)));

        Assert.Equal(suite.CoverageFingerprint, focused.CoverageFingerprint);
        Assert.NotEqual(suite.CoverageFingerprint, changedInput.CoverageFingerprint);
        Assert.Equal(64, suite.CoverageFingerprint!.Length);
        Assert.Equal("Game.Laws", suite.LawAssembly!.Name);
        Assert.Equal("Game.Core", Assert.Single(suite.GameDependencies).Name);
        Assert.NotEqual(suite.GameDependencies[0].Sha256, focused.GameDependencies[0].Sha256);
    }

    [Fact]
    public void T08_ReplaysFailureAfterImplementationChangeButRejectsStaleAndInvalidCases()
    {
        FiniteLaws.Fixed = false;
        var failed = LawExecutor.Run([typeof(FiniteLaws)], Limits, replayContext: Context());
        var example = failed.Laws.Single(l => l.DisplayName == "fails").Counterexample!;
        var token = example.StableCaseId!;
        Assert.StartsWith("glc1.", token);
        Assert.Equal(failed.CoverageFingerprint, example.Address.CoverageFingerprint);
        var decoded = StableCaseId.Decode(token);
        Assert.Equal(example.Address.LawId, decoded.LawId);
        Assert.Equal(example.Address.CoverageFingerprint, decoded.CoverageFingerprint);
        Assert.Equal(example.Address.ParameterIndices.ToArray(), decoded.ParameterIndices.ToArray());
        Assert.Contains(token, example.ReproductionCommand);

        FiniteLaws.Fixed = true;
        try
        {
            var replay = LawExecutor.Run([typeof(FiniteLaws)], Limits, replayContext: Context(), caseId: token);
            Assert.Equal(VerificationOutcome.Passed, replay.Outcome);
            Assert.Equal(VerificationScopeKind.Case, replay.Scope.Kind);
            Assert.Equal(token, replay.Scope.CaseId);
            Assert.Equal(1, replay.Coverage.CheckedCases);
            Assert.True(replay.Coverage.SelectedScopeExhausted);
            Assert.False(replay.Coverage.FullSuiteExhausted);
            Assert.Equal(example.Address.LawId, Assert.Single(replay.Scope.SelectedIdentifiers));

            var stale = LawExecutor.Run([typeof(FiniteLaws)], Limits,
                replayContext: Context(new string('d', 64)), caseId: token);
            Assert.Equal(VerificationOutcome.Error, stale.Outcome);
            Assert.Equal(0, stale.Coverage.CheckedCases);
            Assert.Contains(stale.Diagnostics, d => d.Code == "StaleCase");

            var badIndex = StableCaseId.Encode(example.Address with { ParameterIndices = [99] });
            Assert.Equal(VerificationOutcome.Error,
                LawExecutor.Run([typeof(FiniteLaws)], Limits, replayContext: Context(), caseId: badIndex).Outcome);
        }
        finally { FiniteLaws.Fixed = false; }
    }

    [Fact]
    public void T08_TraceReplayChecksIndicesDepthAndFocusedCoverage()
    {
        var failed = LawExecutor.Run([typeof(TraceLaws)], Limits, replayContext: Context());
        var example = Assert.Single(failed.Laws).Counterexample!;
        Assert.Equal(new[] { 1, 0 }, example.Address.ActionIndices.ToArray());
        Assert.Equal(new[] { 1 }, example.Address.ParameterIndices.ToArray());
        var replay = LawExecutor.Run([typeof(TraceLaws)], Limits, replayContext: Context(), caseId: example.StableCaseId);
        Assert.Equal(VerificationOutcome.Failed, replay.Outcome);
        Assert.Equal(1, replay.Coverage.CheckedCases);
        Assert.False(replay.Coverage.FullSuiteExhausted);

        var tooDeep = StableCaseId.Encode(example.Address with { ActionIndices = [0, 0, 0] });
        Assert.Equal(VerificationOutcome.Error,
            LawExecutor.Run([typeof(TraceLaws)], Limits, replayContext: Context(), caseId: tooDeep).Outcome);
        var cap = LawExecutor.Run([typeof(TraceLaws)], Limits with { TraceDepth = 1 },
            replayContext: Context(), caseId: example.StableCaseId);
        Assert.Equal(VerificationOutcome.Incomplete, cap.Outcome);
        Assert.Equal(0, cap.Coverage.CheckedCases);
    }

    [Fact]
    public void T08_StrictBoundedCaseTokenRejectsMalformedForms()
    {
        var report = LawExecutor.Run([typeof(FiniteLaws)], Limits, replayContext: Context());
        var token = report.Laws.Single(l => l.DisplayName == "fails").Counterexample!.StableCaseId!;
        Assert.Throws<FormatException>(() => StableCaseId.Decode(token + "="));
        Assert.Throws<FormatException>(() => StableCaseId.Decode("glc2." + token[5..]));
        Assert.Throws<FormatException>(() => StableCaseId.Decode(new string('a', StableCaseId.MaxLength + 1)));
        Assert.Throws<FormatException>(() => StableCaseId.Decode("glc1.!"));
        Assert.Equal(VerificationOutcome.Error,
            LawExecutor.Run([typeof(FiniteLaws)], Limits, replayContext: Context(), caseId: "glc1.!").Outcome);
    }

    [Fact]
    public void ProtectedAncestorInputsUseCanonicalLeadingParentSegments()
    {
        var ancestor = new ReplayContext([new("../Directory.Build.props", new string('a', 64))]);
        var accepted = LawExecutor.Run([typeof(FiniteLaws)], Limits, replayContext: ancestor);
        Assert.Equal(VerificationOutcome.Failed, accepted.Outcome);
        Assert.NotNull(accepted.CoverageFingerprint);

        var hiddenTraversal = new ReplayContext([new("Game.Laws/../Other.cs", new string('a', 64))]);
        var rejected = LawExecutor.Run([typeof(FiniteLaws)], Limits, replayContext: hiddenTraversal);
        Assert.Equal(VerificationOutcome.Error, rejected.Outcome);
    }

    public static class FiniteLaws
    {
        public static bool Fixed;
        [Law("fails")]
        public static bool A_Fails([IntRange(0, 1)] int value) => Fixed || value == 0;
        [Law("passes")]
        public static bool B_Passes(bool value) => true;
    }
    public sealed class States : IFiniteDomain<int>
    { public IReadOnlyList<int> GetValues() => [0, 1]; }
    public static class TraceLaws
    {
        [TraceLaw("trace", MaxDepth = 2)]
        public static bool Check([FromDomain(typeof(States))] int initial,
            [IntRange(0, 1)] IReadOnlyList<int> actions) =>
            !(initial == 1 && actions.Count == 2 && actions[0] == 1 && actions[1] == 0);
    }
}
