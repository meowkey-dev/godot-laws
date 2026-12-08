using Game.Core;

namespace Game.Tests;

public sealed class CombatTests
{
    [Fact]
    public void DamageClampsAtZeroWithoutChangingTheInputState()
    {
        var before = new CombatState(1, 3);
        var result = CombatRules.Reduce(before, CombatAction.EnemyAttack);
        Assert.Equal(new CombatState(0, 3), result.State);
        Assert.Equal(new CombatState(1, 3), before);
        Assert.Equal(0, CombatRules.ApplyDamage(1, 10));
    }

    [Fact]
    public void DeadPlayerAttackIsRejectedAfterEnemyAttack()
    {
        var killed = CombatRules.Reduce(new(1, 3), CombatAction.EnemyAttack);
        var rejected = CombatRules.Reduce(killed.State, CombatAction.PlayerAttack);
        Assert.Equal(killed.State, rejected.State);
        Assert.Equal(new[] { CombatEvent.Rejected }, rejected.Events);
        Assert.DoesNotContain(CombatEvent.PlayerAttacked, rejected.Events);
    }

    [Fact]
    public void LivePlayerAttackEmitsDeclarativeEvent()
    {
        var result = CombatRules.Reduce(new(3, 3), CombatAction.PlayerAttack);
        Assert.Equal(new CombatState(3, 2), result.State);
        Assert.Equal(new[] { CombatEvent.PlayerAttacked }, result.Events);
    }

    [Fact]
    public void HealAtMaximumAndDeadEnemyAttackAreRejected()
    {
        Assert.Equal(new[] { CombatEvent.Rejected }, CombatRules.Reduce(new(3, 3), CombatAction.Heal).Events);
        Assert.Equal(new[] { CombatEvent.Rejected }, CombatRules.Reduce(new(3, 0), CombatAction.EnemyAttack).Events);
    }
}
