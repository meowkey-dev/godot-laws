using Xunit;
using Smoke.Core;
public sealed class BatteryTests
{
    [Fact]
    public void InitialBatteryMatchesRequirement() => Assert.Equal(42, Battery.Initial);
}
