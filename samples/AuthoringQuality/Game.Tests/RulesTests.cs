using AuthoringQuality.Core;

namespace AuthoringQuality.Tests;

public sealed class RulesTests
{
    [Fact]
    public void InitializerProducesCompleteIndependentlySpecifiedWorldAndObservation()
    {
        // Arrange: literals come from this sample's requirements, not production helpers.
        var expected = new World(42, 0, 0, 1, 2, Phase.Running);
        var expectedPublic = new Observation(42, 0, 0, 1, 0, 1, Phase.Running);
        // Act.
        var actual = ScoutRules.NewGame();
        // Assert.
        Assert.Equal(expected, actual);
        Assert.Equal(expectedPublic, ScoutRules.Observe(actual));
    }

    [Fact]
    public void RestartClearsAllProgressAndRestoresIndependentInitialRequirement()
    {
        // Arrange: intentionally synthetic terminal/resource boundary.
        var state = new World(1, 7, 2, 7, 4, Phase.Finished);
        // Act.
        var restarted = ScoutRules.Restart(state);
        // Assert: do not compare Restart with NewGame.
        Assert.Equal(new World(42, 0, 0, 1, 2, Phase.Running), restarted);
        Assert.Equal(new Observation(42, 0, 0, 1, 0, 1, Phase.Running), ScoutRules.Observe(restarted));
    }

    [Fact]
    public void ScoutingCostsTwoAndRevealsExactlyTargetWithoutMutatingOriginal()
    {
        // Arrange.
        var initial = new World(42, 0, 0, 1, 2, Phase.Running);
        // Act.
        var after = ScoutRules.Step(initial, new(2));
        // Assert.
        Assert.Equal(new World(40, 0, 0, 5, 2, Phase.Running), after);
        Assert.Equal(new World(42, 0, 0, 1, 2, Phase.Running), initial);
    }

    [Fact]
    public void PreviewGivesPublicCostWithoutReadingTargetDanger()
    {
        var state = new World(42, 0, 0, 1, 2, Phase.Running);
        Assert.Equal(new Preview(true, 1, 2, "Scout an unrevealed cell"), ScoutRules.Preview(state, new(1)));
        Assert.Equal(new Preview(true, 1, 2, "Scout an unrevealed cell"), ScoutRules.Preview(state with { DangerMask = 4 }, new(1)));
    }

    [Theory]
    [InlineData(-1, 42, Phase.Running)]
    [InlineData(0, 42, Phase.Running)]
    [InlineData(3, 42, Phase.Running)]
    [InlineData(1, 1, Phase.Running)]
    [InlineData(1, 42, Phase.Finished)]
    public void InvalidScoutingIsRejectedWithoutStateChanges(int target, int battery, Phase phase)
    {
        var state = new World(battery, 0, 0, 1, 2, phase);
        Assert.Equal(new Preview(false, target, 0, "Scouting unavailable"), ScoutRules.Preview(state, new(target)));
        Assert.Equal(state, ScoutRules.Step(state, new(target)));
    }
}
