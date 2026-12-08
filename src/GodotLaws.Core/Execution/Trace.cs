using System.Collections.Immutable;

namespace GodotLaws.Core;

public sealed record TransitionResult<TState, TEvent>(TState State, ImmutableArray<TEvent> Events);

public static class Trace
{
    public static TState Apply<TState, TAction, TEvent>(
        TState initial,
        IReadOnlyList<TAction> actions,
        Func<TState, TAction, TransitionResult<TState, TEvent>> reduce)
    {
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(reduce);
        var state = initial;
        foreach (var action in actions)
            state = reduce(state, action).State;
        return state;
    }
}
