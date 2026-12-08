using AuthoringQuality.Core;
using AuthoringQuality.Laws;
using GodotLaws.Core;

namespace AuthoringQuality.Tests;

public sealed class AuthoringContrastTests
{
    private static VerificationLimits Limits => new(100, 100, 3, TimeSpan.FromSeconds(10),
        TimeSpan.FromSeconds(1), 100, 2048, 16, 100, 8192);

    [Fact]
    public void Battery41MutantPassesSharedOracleButFailsIndependentInitializerAndRestartRequirements()
    {
        // T27-S01. This test expects actual verifier failures; it does not change production defaults.
        var report = LawExecutor.Run([typeof(BadInitializationLaws)], Limits);
        Assert.Equal(VerificationOutcome.Failed, report.Outcome);
        Assert.Equal(VerificationOutcome.Passed, report.Laws.Single(l => l.LawId.Contains(".WeakRestart(")).Outcome);
        Assert.Equal(VerificationOutcome.Failed, report.Laws.Single(l => l.LawId.Contains(".StrongInitial(")).Outcome);
        Assert.Equal(VerificationOutcome.Failed, report.Laws.Single(l => l.LawId.Contains(".StrongRestart(")).Outcome);
        Assert.False(report.Coverage.FullSuiteExhausted && report.Outcome == VerificationOutcome.Passed);
    }

    [Fact]
    public void SecretReadingPreviewMutantFailsBothNamedPublicEquivalentWitnesses()
    {
        // T27-S02. Different secret truth is real, but all public fields agree.
        foreach (var pair in new ValidHiddenPairs().GetValues())
        {
            Assert.True(Requirements.Applicable(pair));
            Assert.Equal(ScoutRules.Observe(pair.Left), ScoutRules.Observe(pair.Right));
            Assert.NotEqual(LeakingPreview(pair.Left, pair.Action), LeakingPreview(pair.Right, pair.Action));
            Assert.False(Requirements.PublicEquivalentPreview(pair, LeakingPreview));
        }
        var report = LawExecutor.Run([typeof(LeakingPreviewLaws)], Limits);
        Assert.Equal(VerificationOutcome.Failed, report.Outcome);
        Assert.NotNull(Assert.Single(report.Laws).Counterexample);
    }

    [Fact]
    public void InvalidPairMakesWeakGuardVacuousButExplicitPremiseAndWitnessCountRejectIt()
    {
        var invalidCandidates = Examples.Candidates().Select(pair => pair with
        {
            Right = pair.Right with { Battery = 41 }
        }).ToArray();
        Assert.All(invalidCandidates, pair => Assert.True(WeakGuardedPreview(pair)));
        Assert.Equal(0, invalidCandidates.Count(Requirements.Applicable));
        Assert.All(invalidCandidates, pair => Assert.False(Requirements.PublicEquivalentPreview(pair, LeakingPreview)));
        Assert.False(HasExpectedWitnesses(invalidCandidates));
        Assert.True(HasExpectedWitnesses(Examples.Candidates()));
    }

    [Fact]
    public void CandidateCountAndApplicableWitnessesAreDifferentExactFacts()
    {
        // T27-S03. No verifier-level skip/assume: two implications return true without a preview comparison.
        var candidates = Examples.Candidates();
        Assert.Equal(4, candidates.Count);
        Assert.Equal(new[] { 1, 2 }, candidates.Where(Requirements.Applicable).Select(pair => pair.Action.Target));
        Assert.Equal(new[] { 0, 3 }, candidates.Where(pair => !Requirements.Applicable(pair)).Select(pair => pair.Action.Target));
    }

    [Fact]
    public void EquivalenceIncludesEveryPublicObservationFieldAndIndependentActionValidity()
    {
        var pair = Examples.Candidate(1);
        World[] distinguishable =
        [
            pair.Right with { Battery = 40 }, pair.Right with { Cargo = 1 }, pair.Right with { Position = 1 },
            pair.Right with { RevealedMask = 5 }, pair.Right with { DangerMask = 1 },
            pair.Right with { DangerMask = 6 }, pair.Right with { Phase = Phase.Finished }
        ];
        Assert.All(distinguishable, world =>
        {
            Assert.NotEqual(ScoutRules.Observe(pair.Left), ScoutRules.Observe(world));
            Assert.False(Requirements.Applicable(pair with { Right = world }));
        });
        Assert.False(Requirements.Applicable(pair with { Action = new(0) }));
        Assert.False(Requirements.Applicable(pair with { Action = new(3) }));
    }

    [Theory]
    [InlineData("battery")]
    [InlineData("cargo")]
    [InlineData("position")]
    [InlineData("revealedMask")]
    [InlineData("dangerMask")]
    [InlineData("phase")]
    public void EqualObservationsDoNotMakeInvalidWorldsApplicable(string invalidField)
    {
        var pair = Examples.Candidate(1);
        World Invalid(World state) => invalidField switch
        {
            "battery" => state with { Battery = 43 },
            "cargo" => state with { Cargo = -1 },
            "position" => state with { Position = 3 },
            "revealedMask" => state with { RevealedMask = 9 },
            "dangerMask" => state with { DangerMask = state.DangerMask | 8 },
            "phase" => state with { Phase = (Phase)99 },
            _ => throw new ArgumentOutOfRangeException(nameof(invalidField))
        };
        pair = pair with { Left = Invalid(pair.Left), Right = Invalid(pair.Right) };
        Assert.Equal(ScoutRules.Observe(pair.Left), ScoutRules.Observe(pair.Right));
        Assert.False(Requirements.IsValidWorld(pair.Left));
        Assert.False(Requirements.IsValidWorld(pair.Right));
        Assert.False(Requirements.Applicable(pair));
        Assert.False(Requirements.PublicEquivalentPreview(pair, ScoutRules.Preview));
    }

    [Fact]
    public void ReachableFixtureReplaysAnActionAndChecksIndependentResultWhileBoundaryRemainsSynthetic()
    {
        var initial = ScoutRules.NewGame();
        Scout[] history = [new(2)];
        var replayed = history.Aggregate(initial, ScoutRules.Step);
        Assert.Equal(new World(40, 0, 0, 5, 2, Phase.Running), replayed);
        Assert.Equal(new Observation(40, 0, 0, 5, 0, 1, Phase.Running), ScoutRules.Observe(replayed));
        Assert.Equal(replayed, Examples.ReachableAfterScout());
        Assert.Equal(new World(1, 7, 2, 7, 4, Phase.Finished), Examples.SyntheticBoundary());
        // Cargo cannot become seven through this sample's only action. The boundary is not route evidence.
        Assert.NotEqual(replayed, Examples.SyntheticBoundary());
    }

    [Fact]
    public void CorrectDefaultSuiteExhaustsTwelveCasesAcrossSevenLaws()
    {
        var report = LawExecutor.Run([typeof(AuthoringLaws)], Limits);
        Assert.Equal(VerificationOutcome.Passed, report.Outcome);
        Assert.Equal(7, report.Laws.Length);
        Assert.Equal(12, report.Coverage.RequiredCases);
        Assert.Equal(12, report.Coverage.CheckedCases);
        Assert.True(report.Coverage.FullSuiteExhausted);
        Assert.Equal(4, report.Laws.Single(l => l.LawId.Contains(".CandidatePreview(")).Coverage.CheckedCases);
        Assert.Equal(2, report.Laws.Single(l => l.LawId.Contains(".HiddenPreview(")).Coverage.CheckedCases);
    }

    private static bool HasExpectedWitnesses(IReadOnlyList<HiddenPair> candidates) =>
        candidates.Count == 4 && candidates.Count(Requirements.Applicable) == 2;

    private static bool WeakGuardedPreview(HiddenPair pair) =>
        ScoutRules.Observe(pair.Left) != ScoutRules.Observe(pair.Right) ||
        LeakingPreview(pair.Left, pair.Action) == LeakingPreview(pair.Right, pair.Action);

    // Deliberate mistakes are test-only. The default law project never includes these classes.
    public static World BadInitial() => new(41, 0, 0, 1, 2, Phase.Running);
    public static World BadRestart(World previous) => BadInitial();
    public static Preview LeakingPreview(World state, Scout action) => ScoutRules.Preview(state, action) with
    {
        Message = (state.DangerMask & (1 << action.Target)) != 0 ? "Danger ahead" : "Safe ahead"
    };

    public static class BadInitializationLaws
    {
        [Law("Weak shared oracle hides the battery error")]
        public static bool WeakRestart() => BadRestart(Examples.SyntheticBoundary()) == BadInitial();

        [Law("Independent complete initial expectation rejects battery 41")]
        public static bool StrongInitial() => Requirements.IsInitial(BadInitial());

        [Law("Independent complete restart expectation rejects battery 41")]
        public static bool StrongRestart() => Requirements.IsInitial(BadRestart(Examples.SyntheticBoundary()));
    }

    public static class LeakingPreviewLaws
    {
        [Law("Independent public-equivalence premise exposes secret-reading preview")]
        public static bool HiddenLeak([FromDomain(typeof(ValidHiddenPairs))] HiddenPair pair) =>
            Requirements.PublicEquivalentPreview(pair, LeakingPreview);
    }
}
