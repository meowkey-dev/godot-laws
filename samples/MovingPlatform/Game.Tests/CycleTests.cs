using MovingPlatform.Core;

namespace MovingPlatform.Tests;

public sealed class CycleTests
{
    [Theory]
    [InlineData(0, 0, 1, 1)]
    [InlineData(3, 3, 4, 4)]
    [InlineData(4, 4, 5, 3)]
    [InlineData(7, 1, 0, 0)]
    public void AttachedRiderMovesWithPlatformAcrossBothReversals(int phase, int x, int nextPhase, int nextX)
    {
        // Arrange: MP-A, explicit departure/arrival boundary expectations.
        var before = new Frame(phase, x, x, true);
        // Act.
        var after = PlatformCycle.Step(before, Input.Idle);
        // Assert.
        Assert.Equal(new Frame(nextPhase, nextX, nextX, true), after);
        Assert.Equal(new Frame(phase, x, x, true), before);
    }

    [Theory]
    [InlineData(0, 0, 1, 1)]
    [InlineData(4, 4, 5, 3)]
    public void JumpDetachesBeforeCarryInEitherDirection(int phase, int x, int nextPhase, int nextX)
    {
        // Arrange / Act: MP-B. Jump suppresses this tick's carry, not next tick's.
        var after = PlatformCycle.Step(new(phase, x, x, true), Input.Jump);
        // Assert.
        Assert.Equal(new Frame(nextPhase, nextX, x, false), after);
    }

    [Fact]
    public void FullPeriodReturnsAttachedRiderAndPlatformToOrigin()
    {
        // Arrange: MP-C, independently specified positions rather than reducer-derived expectations.
        var state = new Frame(0, 0, 0, true);
        int[] positions = [1, 2, 3, 4, 3, 2, 1, 0];
        // Act / Assert at every tick.
        foreach (int expected in positions)
        {
            state = PlatformCycle.Step(state, Input.Idle);
            Assert.Equal(expected, state.PlatformX);
            Assert.Equal(expected, state.RiderX);
            Assert.True(state.Riding);
        }
        Assert.Equal(new Frame(0, 0, 0, true), state);
    }

    [Fact]
    public void DetachedRiderIsNotCarriedEvenWhenPlatformReturnsUnderIt()
    {
        // Arrange: MP-B; horizontal-only fixture has no landing or gravity.
        var state = PlatformCycle.Step(new(0, 0, 0, true), Input.Jump);
        // Act.
        for (int i = 0; i < 16; i++) state = PlatformCycle.Step(state, i % 2 == 0 ? Input.Idle : Input.Jump);
        // Assert.
        Assert.Equal(0, state.RiderX);
        Assert.False(state.Riding);
        Assert.Equal(1, state.PlatformX);
    }
}
