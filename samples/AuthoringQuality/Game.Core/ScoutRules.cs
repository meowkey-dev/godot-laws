namespace AuthoringQuality.Core;

public enum Phase { Running, Finished }
public sealed record World(int Battery, int Cargo, int Position, int RevealedMask, int DangerMask, Phase Phase);
public sealed record Observation(int Battery, int Cargo, int Position, int RevealedMask,
    int KnownDangerMask, int PublishedDangerCount, Phase Phase);
public sealed record Scout(int Target);
public sealed record Preview(bool Allowed, int Target, int BatteryCost, string Message);

public static class ScoutRules
{
    public static World NewGame() => new(42, 0, 0, 1, 2, Phase.Running);
    public static World Restart(World state) => NewGame();
    public static Observation Observe(World state) => new(state.Battery, state.Cargo, state.Position,
        state.RevealedMask, state.DangerMask & state.RevealedMask,
        System.Numerics.BitOperations.PopCount((uint)state.DangerMask), state.Phase);
    public static Preview Preview(World state, Scout action)
    {
        // Only public fields decide a preview. In particular, do not consult target danger.
        bool allowed = state.Phase == Phase.Running && state.Battery >= 2 &&
            action.Target is >= 0 and < 3 && (state.RevealedMask & (1 << action.Target)) == 0;
        return allowed ? new(true, action.Target, 2, "Scout an unrevealed cell")
            : new(false, action.Target, 0, "Scouting unavailable");
    }
    public static World Step(World state, Scout action) => Preview(state, action).Allowed
        ? state with { Battery = state.Battery - 2, RevealedMask = state.RevealedMask | (1 << action.Target) }
        : state;
}
