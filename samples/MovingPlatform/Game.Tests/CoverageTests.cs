using GodotLaws.Core;
using MovingPlatform.Laws;

namespace MovingPlatform.Tests;

public sealed class CoverageTests
{
    [Fact]
    public void WholeFixtureExhaustsItsDeclaredCasesAtDepthTwelve()
    {
        // Arrange: four states, two inputs: 8 + 4*(1+2+4+8) + 4*(2^13-1).
        var limits = new VerificationLimits(40_000, 40_000, 12, TimeSpan.FromSeconds(30),
            TimeSpan.FromSeconds(1), 100, 2048, 16, 100, 8192);
        // Act.
        var report = LawExecutor.Run([typeof(CycleLaws)], limits);
        // Assert.
        Assert.Equal(VerificationOutcome.Passed, report.Outcome);
        Assert.Equal(32_832, report.Coverage.RequiredCases);
        Assert.Equal(32_832, report.Coverage.CheckedCases);
        Assert.True(report.Coverage.FullSuiteExhausted);
        Assert.Equal(new long?[] { 32_764, 60, 8 }, report.Laws.Select(l => l.Coverage.RequiredCases));
    }
}
