using System.Text.Json;
using GodotLaws.Cli.Configuration;

namespace GodotLaws.Cli.Tests.Configuration;

public sealed class CliConfigurationTests
{
    [Fact]
    public void PartialLimitsMergeDefaultsAndProtectedPathsAreNormalized()
    {
        using var fixture = new ConfigFixture();
        File.WriteAllText(fixture.At("Game.Laws/Laws.cs"), "public static class Laws { }");
        File.WriteAllText(fixture.At("Game.Laws/Laws.cs.uid"), "generated editor uid");
        File.WriteAllText(fixture.At("Game.Core/Rules.cs"), "game implementation");
        File.WriteAllText(fixture.At("Directory.Build.props"), "<Project />");
        fixture.WriteConfig(new { lawProject = "Game.Laws/Game.Laws.csproj", limits = new { traceDepth = 3 } });

        var config = CliConfigurationLoader.Load(fixture.Config);
        Assert.Equal(3, config.Limits.TraceDepth);
        Assert.True(config.Limits.TotalCases > 0);
        Assert.Contains(config.CoverageInputs, input => input.Path == "Game.Laws/Laws.cs");
        Assert.Contains(config.CoverageInputs, input => input.Path == "Directory.Build.props");
        Assert.DoesNotContain(config.CoverageInputs, input => input.Path.EndsWith(".uid", StringComparison.Ordinal));
        Assert.DoesNotContain(config.CoverageInputs, input => input.Path.Contains("Game.Core", StringComparison.Ordinal));
        Assert.All(config.CoverageInputs, input => Assert.DoesNotContain("..", input.Path));
    }

    [Theory]
    [InlineData("../Game.Core/Rules.cs")]
    [InlineData("$(GeneratedSource)")]
    [InlineData("**/*.cs")]
    public void UnsupportedCompileInputsAreRejected(string include)
    {
        using var fixture = new ConfigFixture();
        File.WriteAllText(fixture.At("Game.Laws/Game.Laws.csproj"),
            "<Project Sdk=\"Microsoft.NET.Sdk\"><ItemGroup><Compile Include=\"" + include + "\" /></ItemGroup></Project>");
        fixture.WriteConfig(new { lawProject = "Game.Laws/Game.Laws.csproj" });
        Assert.Throws<ConfigurationException>(() => CliConfigurationLoader.Load(fixture.Config));
    }

    [Fact]
    public void DynamicCompileInAncestorBuildPropsIsRejected()
    {
        using var fixture = new ConfigFixture();
        File.WriteAllText(fixture.At("Directory.Build.props"),
            "<Project><ItemGroup><Compile Include=\"$(GeneratedSource)\" /></ItemGroup></Project>");
        fixture.WriteConfig(new { lawProject = "Game.Laws/Game.Laws.csproj" });
        Assert.Throws<ConfigurationException>(() => CliConfigurationLoader.Load(fixture.Config));
    }

    private sealed class ConfigFixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "godot-laws-config-" + Guid.NewGuid().ToString("N"));
        public string Config => At("godot-laws.json");
        public ConfigFixture()
        {
            Directory.CreateDirectory(At("Game.Laws"));
            Directory.CreateDirectory(At("Game.Core"));
            File.WriteAllText(At("Game.Laws/Game.Laws.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        }
        public string At(string path) => Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));
        public void WriteConfig(object value) => File.WriteAllText(Config, JsonSerializer.Serialize(value));
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
