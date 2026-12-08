// Human-owned requirements: independent oracles and applicability are part of the review.
using AuthoringQuality.Core;
using GodotLaws.Core;

namespace AuthoringQuality.Laws;

public sealed record HiddenPair(World Left, World Right, Scout Action);

public static class Examples
{
    // Synthetic boundary: no claim that cargo seven or this terminal history is reachable.
    public static World SyntheticBoundary() => new(1, 7, 2, 7, 4, Phase.Finished);

    // This fixture really executes the documented input from NewGame. The oracle below is independent.
    public static World ReachableAfterScout() => ScoutRules.Step(ScoutRules.NewGame(), new(2));

    public static HiddenPair Candidate(int target) => new(
        new(42, 0, 0, 1, 2, Phase.Running),
        new(42, 0, 0, 1, 4, Phase.Running), new(target));

    public static IReadOnlyList<HiddenPair> Candidates() => Enumerable.Range(0, 4).Select(Candidate).ToArray();
}

public static class Requirements
{
    // T27-S01: neither expected record calls NewGame/Restart or copies a production default.
    public static bool IsInitial(World actual) =>
        actual == new World(42, 0, 0, 1, 2, Phase.Running) &&
        ScoutRules.Observe(actual) == new Observation(42, 0, 0, 1, 0, 1, Phase.Running);

    public static bool IsValidWorld(World state) => state.Battery is >= 0 and <= 42 && state.Cargo >= 0 &&
        state.Position is >= 0 and < 3 && state.RevealedMask is >= 0 and <= 7 &&
        state.DangerMask is >= 0 and <= 7 && Enum.IsDefined(state.Phase);

    // T27-S02: complete observation equality, valid states and a genuinely applicable action.
    // Validity is independently stated, not inferred from the preview being tested.
    public static bool Applicable(HiddenPair pair) => IsValidWorld(pair.Left) && IsValidWorld(pair.Right) &&
        ScoutRules.Observe(pair.Left) == ScoutRules.Observe(pair.Right) &&
        pair.Left.Phase == Phase.Running && pair.Right.Phase == Phase.Running &&
        pair.Left.Battery >= 2 && pair.Right.Battery >= 2 && pair.Action.Target is >= 0 and < 3 &&
        (pair.Left.RevealedMask & (1 << pair.Action.Target)) == 0 &&
        (pair.Right.RevealedMask & (1 << pair.Action.Target)) == 0 &&
        ((pair.Left.DangerMask ^ pair.Right.DangerMask) & (1 << pair.Action.Target)) != 0;

    public static bool PublicEquivalentPreview(HiddenPair pair, Func<World, Scout, Preview> preview) =>
        Applicable(pair) && preview(pair.Left, pair.Action) == preview(pair.Right, pair.Action);
}

public sealed class RestartStates : IFiniteDomain<World>
{
    public IReadOnlyList<World> GetValues() => [Examples.SyntheticBoundary(), Examples.ReachableAfterScout()];
}

public sealed class ValidHiddenPairs : IFiniteDomain<HiddenPair>
{
    // Explicit witnesses. Do not filter a broken fixture down to an empty domain.
    public IReadOnlyList<HiddenPair> GetValues() => [Examples.Candidate(1), Examples.Candidate(2)];
}

public static class AuthoringLaws
{
    [Law("NewGame satisfies complete independently authored initial state")]
    public static bool Initialization() => Requirements.IsInitial(ScoutRules.NewGame());

    [Law("Restart satisfies independent initial state from reachable and synthetic examples")]
    public static bool Restart([FromDomain(typeof(RestartStates))] World previous) =>
        Requirements.IsInitial(ScoutRules.Restart(previous));

    [Law("Each named hidden-world witness has an explicit premise and equal previews")]
    public static bool HiddenPreview([FromDomain(typeof(ValidHiddenPairs))] HiddenPair pair) =>
        Requirements.PublicEquivalentPreview(pair, ScoutRules.Preview);

    [Law("Candidate implication is supplemented by exact applicability accounting")]
    public static bool CandidatePreview([IntRange(0, 3)] int target)
    {
        var pair = Examples.Candidate(target);
        // Ordinary Boolean implication, not a verifier skip. Exactly two of four candidates apply.
        return !Requirements.Applicable(pair) || Requirements.PublicEquivalentPreview(pair, ScoutRules.Preview);
    }

    [Law("Four candidate targets contain exactly two substantive witnesses")]
    public static bool ApplicableWitnesses() => Examples.Candidates().Count == 4 &&
        Examples.Candidates().Count(Requirements.Applicable) == 2;

    [Law("One action-replayed fixture has an independently stated result")]
    public static bool ReplayedFixture() => Examples.ReachableAfterScout() ==
        new World(40, 0, 0, 5, 2, Phase.Running);

    [Law("Synthetic terminal resource boundary rejects scouting without changes")]
    public static bool SyntheticFixture()
    {
        var before = Examples.SyntheticBoundary();
        return ScoutRules.Preview(before, new(1)) == new Preview(false, 1, 0, "Scouting unavailable") &&
            ScoutRules.Step(before, new(1)) == new World(1, 7, 2, 7, 4, Phase.Finished);
    }
}
