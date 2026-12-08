using GodotLaws.Core;

namespace Game.Tests;

public sealed class VerificationTests
{
    [Fact]
    public void CombatSuiteExhaustsItsDeclaredFiniteAndTraceCoverage()
    {
        var limits = new VerificationLimits(1000, 1000, 3, TimeSpan.FromSeconds(10),
            TimeSpan.FromSeconds(1), 100, 2048, 16, 100, 8192);
        var report = LawExecutor.Run([typeof(Game.Laws.CombatLaws)], limits);
        Assert.Equal(VerificationOutcome.Passed, report.Outcome);
        Assert.Equal(4, report.Laws.Length);
        Assert.Equal(472, report.Coverage.CheckedCases);
        Assert.Equal(472, report.Coverage.RequiredCases);
        Assert.True(report.Coverage.FullSuiteExhausted);
        Assert.All(report.Laws, law => Assert.NotNull(law.Source));
    }
}
