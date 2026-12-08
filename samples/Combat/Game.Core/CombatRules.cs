using System.Collections.Immutable;

namespace Game.Core;

public sealed record CombatState(int PlayerHp, int EnemyHp);
public enum CombatAction { EnemyAttack, PlayerAttack, Heal }
public enum CombatEvent { EnemyAttacked, PlayerAttacked, PlayerHealed, Rejected }
public sealed record CombatTransition(CombatState State, ImmutableArray<CombatEvent> Events);

public static class CombatRules
{
    public const int MaxHp = 3;
    public static int ApplyDamage(int hp, int damage) => Math.Max(0, hp - Math.Max(0, damage));

    public static CombatTransition Reduce(CombatState state, CombatAction action) => action switch
    {
        CombatAction.EnemyAttack when state.PlayerHp > 0 && state.EnemyHp > 0 =>
            new(state with { PlayerHp = ApplyDamage(state.PlayerHp, 1) }, [CombatEvent.EnemyAttacked]),
        CombatAction.PlayerAttack when state.PlayerHp > 0 && state.EnemyHp > 0 =>
            new(state with { EnemyHp = ApplyDamage(state.EnemyHp, 1) }, [CombatEvent.PlayerAttacked]),
        CombatAction.Heal when state.PlayerHp > 0 && state.PlayerHp < MaxHp =>
            new(state with { PlayerHp = state.PlayerHp + 1 }, [CombatEvent.PlayerHealed]),
        _ => new(state, [CombatEvent.Rejected])
    };
}
