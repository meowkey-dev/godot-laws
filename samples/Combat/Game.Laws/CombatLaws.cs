// Human-owned requirements: implementation fixes must not weaken these laws or domains.
using Game.Core;
using GodotLaws.Core;

namespace Game.Laws;

public sealed class StateDomain : IFiniteDomain<CombatState>
{
    public IReadOnlyList<CombatState> GetValues() =>
        (from player in Enumerable.Range(0, 4)
         from enemy in Enumerable.Range(0, 4)
         select new CombatState(player, enemy)).ToArray();
}

public sealed class LiveStateDomain : IFiniteDomain<CombatState>
{
    public IReadOnlyList<CombatState> GetValues() =>
        (from player in Enumerable.Range(1, 3)
         from enemy in Enumerable.Range(1, 3)
         select new CombatState(player, enemy)).ToArray();
}

public static class CombatLaws
{
    [Law("Damage never heals")]
    public static bool DamageNeverHeals([IntRange(0, 3)] int hp, [IntRange(0, 3)] int damage) =>
        CombatRules.ApplyDamage(hp, damage) >= 0 && CombatRules.ApplyDamage(hp, damage) <= hp;

    [Law("Dead players cannot attack")]
    public static bool DeadPlayersCannotAttack([FromDomain(typeof(StateDomain))] CombatState state, CombatAction action) =>
        state.PlayerHp > 0 || !CombatRules.Reduce(state, action).Events.Contains(CombatEvent.PlayerAttacked);

    [Law("Health stays in bounds")]
    public static bool HealthStaysInBounds([FromDomain(typeof(StateDomain))] CombatState state, CombatAction action)
    {
        var next = CombatRules.Reduce(state, action).State;
        return next.PlayerHp is >= 0 and <= 3 && next.EnemyHp is >= 0 and <= 3;
    }

    [TraceLaw("Death prevents later attacks", MaxDepth = 3)]
    public static bool DeathPreventsLaterAttacks([FromDomain(typeof(LiveStateDomain))] CombatState initial, IReadOnlyList<CombatAction> actions)
    {
        var state = initial;
        foreach (var action in actions)
        {
            var transition = CombatRules.Reduce(state, action);
            if (state.PlayerHp == 0 && transition.Events.Contains(CombatEvent.PlayerAttacked)) return false;
            state = transition.State;
        }
        return true;
    }
}
