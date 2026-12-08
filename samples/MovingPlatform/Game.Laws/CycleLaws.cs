// Human-owned fixture requirements: do not lower domains/depths to repair Core.
using GodotLaws.Core;
using MovingPlatform.Core;

namespace MovingPlatform.Laws;

public sealed class BoundaryStates : IFiniteDomain<Frame>
{
    public IReadOnlyList<Frame> GetValues() =>
    [new(0, 0, 0, true), new(3, 3, 3, true), new(4, 4, 4, true), new(7, 1, 1, true)];
}

public static class CycleLaws
{
    [Law("Platform carry, reversal, and jump detachment obey the tick contract")]
    public static bool SingleStep([FromDomain(typeof(BoundaryStates))] Frame state, Input input)
        => Check(state, input, PlatformCycle.Step(state, input));

    [TraceLaw("Boundary traces through depth three", MaxDepth = 3)]
    public static bool ShortTrace([FromDomain(typeof(BoundaryStates))] Frame initial, IReadOnlyList<Input> inputs)
        => CheckTrace(initial, inputs);

    [TraceLaw("Full-cycle timing traces through depth twelve", MaxDepth = 12)]
    public static bool LongTrace([FromDomain(typeof(BoundaryStates))] Frame initial, IReadOnlyList<Input> inputs)
        => CheckTrace(initial, inputs);

    private static bool CheckTrace(Frame state, IReadOnlyList<Input> inputs)
    {
        if (!Valid(state)) return false;
        foreach (var input in inputs)
        {
            var next = PlatformCycle.Step(state, input);
            if (!Check(state, input, next)) return false;
            state = next;
        }
        return true;
    }

    private static bool Check(Frame before, Input input, Frame after)
    {
        // Independent local assertions: phase determines departure direction;
        // the implementation computes the destination from the next phase.
        int delta = before.CycleTick < 4 ? 1 : -1;
        bool carried = before.Riding && input == Input.Idle;
        return Valid(before) && Valid(after) &&
            after.CycleTick == (before.CycleTick == 7 ? 0 : before.CycleTick + 1) &&
            after.PlatformX - before.PlatformX == delta && after.Riding == carried &&
            after.RiderX == before.RiderX + (carried ? delta : 0) &&
            after == PlatformCycle.Step(before, input);
    }

    private static bool Valid(Frame state)
    {
        int[] positions = [0, 1, 2, 3, 4, 3, 2, 1];
        return state.CycleTick is >= 0 and < 8 && state.PlatformX == positions[state.CycleTick] &&
            state.RiderX is >= 0 and <= 4 && (!state.Riding || state.RiderX == state.PlatformX);
    }
}
