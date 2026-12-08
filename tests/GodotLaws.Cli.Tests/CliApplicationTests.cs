using GodotLaws.Cli;

namespace GodotLaws.Cli.Tests;

public sealed class CliApplicationTests
{
    [Fact]
    public void ConflictingSelectorsProduceConfigurationReport()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(2, CliApplication.Run(["verify", "--law", "Example", "--case", "v1.case"], output, error));
        Assert.Contains("ERROR", output.ToString(), StringComparison.OrdinalIgnoreCase);
    }
    [Theory]
    [InlineData("init", "--template", "unknown")]
    [InlineData("update", "--template", "combat")]
    [InlineData("init", "--template", "")]
    [InlineData("init", "--project-dir", "")]
    public void InvalidInstallationOptionsAreRejected(string command, string option, string value)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(2, CliApplication.Run([command, option, value], output, error));
    }
}
