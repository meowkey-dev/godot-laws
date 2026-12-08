using System.Diagnostics;
using System.Security;
using System.Text.Json;
using GodotLaws.Cli;
using GodotLaws.Core;

namespace GodotLaws.Cli.Tests.Integration;

public sealed class CliInspectTests
{
    [Fact]
    public async Task InspectionPlansThrowingAndHungLawsWithoutInvokingEither()
    {
        using var project = new InspectionProject();
        var result = await Inspect(project.Config);
        Assert.Equal(0, result.ExitCode);
        using var report = JsonDocument.Parse(result.Output);
        Assert.Equal("coverageInspection", report.RootElement.GetProperty("kind").GetString());
        Assert.Equal("ready", report.RootElement.GetProperty("status").GetString());
        Assert.False(report.RootElement.GetProperty("lawsExecuted").GetBoolean());
        Assert.False(report.RootElement.TryGetProperty("outcome", out _));
        Assert.Equal(4, report.RootElement.GetProperty("requiredCases").GetInt64());
        Assert.Equal(2, report.RootElement.GetProperty("laws").GetArrayLength());
        Assert.False(File.Exists(project.Marker));
        Assert.Contains("Build succeeded", result.Error);
    }

    [Fact]
    public async Task InspectionKeepsProviderConsoleNoiseOffJsonAndWarnsWithoutFailingForCaseBudget()
    {
        using var project = new InspectionProject();
        project.UseProvider("System.Console.WriteLine(\"provider noise\"); return new[] {1, 2, 3};");
        project.Configure(totalCases: 1);
        var result = await Inspect(project.Config, "--law", "ProviderLaw");
        Assert.Equal(0, result.ExitCode);
        using var report = JsonDocument.Parse(result.Output);
        Assert.Equal("ready", report.RootElement.GetProperty("status").GetString());
        Assert.Equal(3, report.RootElement.GetProperty("requiredCases").GetInt64());
        Assert.True(report.RootElement.GetProperty("exceedsTotalCases").GetBoolean());
        Assert.Contains("provider noise", result.Error);
        Assert.DoesNotContain("provider noise", result.Output);
        Assert.False(File.Exists(project.Marker));
    }

    [Fact]
    public async Task InspectionSupervisesHungDomainAndReturnsIncompleteWithoutVerificationReport()
    {
        using var project = new InspectionProject();
        project.UseProvider("System.IO.File.WriteAllText(" + JsonSerializer.Serialize(project.Marker) + ", \"entered\"); System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite); return new[] {1};");
        project.Configure(seconds: 6);
        var result = await Inspect(project.Config);
        Assert.Equal(3, result.ExitCode);
        Assert.True(File.Exists(project.Marker));
        using var report = JsonDocument.Parse(result.Output);
        Assert.Equal("incomplete", report.RootElement.GetProperty("status").GetString());
        Assert.False(report.RootElement.GetProperty("lawsExecuted").GetBoolean());
        Assert.False(report.RootElement.TryGetProperty("outcome", out _));
    }

    [Theory]
    [InlineData(false, "NoMatches")]
    [InlineData(true, "DomainInvalid")]
    public async Task FocusedInspectionPreservesSetupDiagnosticsAndRequestedSelector(bool invalidDomain, string diagnostic)
    {
        using var project = new InspectionProject();
        if (invalidDomain) project.UseProvider("return new int[0];");
        var result = await Inspect(project.Config, "--law", "Missing");
        Assert.Equal(2, result.ExitCode);
        using var report = JsonDocument.Parse(result.Output);
        Assert.Equal("error", report.RootElement.GetProperty("status").GetString());
        Assert.Equal("Missing", report.RootElement.GetProperty("scope").GetProperty("selectedIdentifiers")[0].GetString());
        Assert.Contains(report.RootElement.GetProperty("diagnostics").EnumerateArray(), d => d.GetProperty("code").GetString() == diagnostic);
        Assert.DoesNotContain(report.RootElement.GetProperty("diagnostics").EnumerateArray(), d => d.GetProperty("code").GetString() == "SUPERVISION");
    }

    [Theory]
    [InlineData("--case", "token")]
    [InlineData("--require-full-suite", "")]
    [InlineData("--law", "")]
    public async Task InspectionRejectsVerificationOnlyOrMalformedArguments(string option, string value)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var args = new List<string> { "inspect", "--format", "json", option };
        if (value.Length != 0) args.Add(value);
        Assert.Equal(2, await CliApplication.RunAsync(args.ToArray(), output, error));
        using var report = JsonDocument.Parse(output.ToString());
        Assert.Equal("coverageInspection", report.RootElement.GetProperty("kind").GetString());
        Assert.Equal("error", report.RootElement.GetProperty("status").GetString());
    }

    private static async Task<(int ExitCode, string Output, string Error)> Inspect(string config, params string[] options)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in new[] { typeof(CliApplication).Assembly.Location, "inspect", "--config", config, "--format", "json" }.Concat(options))
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30)); }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        return (process.ExitCode, await output, await error);
    }

    private sealed class InspectionProject : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "godot-laws-inspect-" + Guid.NewGuid().ToString("N"));
        public string Config => Path.Combine(_root, "godot-laws.json");
        public string Marker => Path.Combine(_root, "entered");
        public InspectionProject()
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(Path.Combine(_root, "Laws.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup><Reference Include=\"GodotLaws.Core\"><HintPath>" + SecurityElement.Escape(typeof(LawAttribute).Assembly.Location) + "</HintPath></Reference></ItemGroup></Project>");
            File.WriteAllText(Path.Combine(_root, "Laws.cs"), "using GodotLaws.Core; public static class Laws { [Law(\"hang\")] public static bool Hang(bool value) { System.IO.File.WriteAllText(" + JsonSerializer.Serialize(Marker) + ", \"entered\"); System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite); return true; } [Law(\"throw\")] public static bool Throw(bool value) => throw new System.Exception(\"not invoked\"); }");
            Configure();
        }
        public void UseProvider(string body) => File.WriteAllText(Path.Combine(_root, "Laws.cs"), "using GodotLaws.Core; public sealed class Domain : IFiniteDomain<int> { public System.Collections.Generic.IReadOnlyList<int> GetValues() { " + body + " } } public static class Laws { [Law(\"provider\")] public static bool ProviderLaw([FromDomain(typeof(Domain))] int value) { System.IO.File.WriteAllText(" + JsonSerializer.Serialize(Marker) + ",\"law entered\"); throw new System.Exception(); } }");
        public void Configure(int seconds = 15, long totalCases = 100) => File.WriteAllText(Config, JsonSerializer.Serialize(new { lawProject = "Laws.csproj", buildConfiguration = "Release", limits = new { totalCases, wallClockDuration = TimeSpan.FromSeconds(seconds), cleanupGracePeriod = TimeSpan.FromSeconds(2) } }));
        public void Dispose() => Directory.Delete(_root, true);
    }
}
