using System.Diagnostics;
using System.Text.Json;
using GodotLaws.Cli;
using GodotLaws.Core;

namespace GodotLaws.Cli.Tests.Integration;

public sealed class CliVerifyTests
{
    [Fact]
    public async Task RealBuildProducesOneJsonReportAndFocusedRunStaysFocused()
    {
        using var project = new LawProject();
        var suite = await Verify(project.Config, "--format", "json");
        Assert.Equal(1, suite.ExitCode);
        Assert.Equal(VerificationOutcome.Failed, suite.Report.Outcome);
        Assert.Equal(4, suite.Report.Coverage.CheckedCases);
        Assert.NotNull(suite.Report.CoverageFingerprint);
        Assert.Contains("Build succeeded", suite.StandardError);

        var focused = await Verify(project.Config, "--law", "Noise", "--format", "json");
        Assert.Equal(0, focused.ExitCode);
        Assert.Equal(VerificationScopeKind.Laws, focused.Report.Scope.Kind);
        Assert.False(focused.Report.Coverage.FullSuiteExhausted);
        Assert.Single(focused.Report.Laws);
        Assert.Contains("law stdout noise", focused.StandardError);
        Assert.DoesNotContain("law stdout noise", focused.StandardOutput);
    }

    [Fact]
    public async Task FixingOnlyGameImplementationAllowsReplayThenFullSuite()
    {
        using var project = new LawProject();
        var failed = await Verify(project.Config, "--format", "json");
        var caseId = Assert.Single(failed.Report.Laws.Where(l => l.Outcome == VerificationOutcome.Failed))
            .Counterexample!.StableCaseId;
        Assert.False(string.IsNullOrWhiteSpace(caseId));
        project.SetGamePass(true);

        var replay = await Verify(project.Config, "--case", caseId!, "--format", "json");
        Assert.Equal(0, replay.ExitCode);
        Assert.Equal(VerificationScopeKind.Case, replay.Report.Scope.Kind);
        Assert.False(replay.Report.Coverage.FullSuiteExhausted);
        Assert.Equal(failed.Report.CoverageFingerprint, replay.Report.CoverageFingerprint);

        var suite = await Verify(project.Config, "--require-full-suite", "--format", "json");
        Assert.Equal(0, suite.ExitCode);
        Assert.True(suite.Report.Coverage.FullSuiteExhausted);

        project.ChangeLawDisplayName();
        var stale = await Verify(project.Config, "--case", caseId!, "--format", "json");
        Assert.Equal(2, stale.ExitCode);
        Assert.Equal(VerificationOutcome.Error, stale.Report.Outcome);
    }

    [Fact]
    public async Task ReproductionCommandUsesActualConfigPathWithSpacesAndQuote()
    {
        using var project = new LawProject(withSpaces: true);
        var failed = await Verify(project.Config, "--format", "json");
        var command = Assert.Single(failed.Report.Laws.Where(law => law.Outcome == VerificationOutcome.Failed))
            .Counterexample!.ReproductionCommand;
        Assert.NotNull(command);
        Assert.Contains("--config", command);
        project.SetGamePass(true);
        var shell = OperatingSystem.IsWindows() ? "powershell" : "sh";
        var info = new ProcessStartInfo(shell)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        if (OperatingSystem.IsWindows()) info.ArgumentList.Add("-NoProfile");
        info.ArgumentList.Add(OperatingSystem.IsWindows() ? "-Command" : "-c");
        info.ArgumentList.Add(command);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, process.ExitCode);
        Assert.Contains("Focused case", await output);
        Assert.DoesNotContain("Configuration file not found", await error);
    }

    [Fact]
    public async Task BrokenBuildAndFocusedSuiteGateReturnErrors()
    {
        using var project = new LawProject();
        var gate = await Verify(project.Config, "--law", "Noise", "--require-full-suite", "--format", "json");
        Assert.Equal(2, gate.ExitCode);
        Assert.Equal(VerificationOutcome.Error, gate.Report.Outcome);
        project.BreakBuild();
        var broken = await Verify(project.Config, "--format", "json");
        Assert.Equal(2, broken.ExitCode);
        Assert.Equal(VerificationOutcome.Error, broken.Report.Outcome);
        Assert.Contains("error CS", broken.StandardError);
    }

    [Fact]
    public async Task MissingRuntimeDependencyIsALoadError()
    {
        using var project = new LawProject();
        project.MakeMissingRuntimeDependency();
        var result = await Verify(project.Config, "--format", "json");
        Assert.Equal(2, result.ExitCode);
        Assert.Equal(VerificationOutcome.Error, result.Report.Outcome);
        Assert.Contains(result.Report.Diagnostics,
            diagnostic => diagnostic.Message.Contains("Game.Core", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CancellationDuringRealHungLawReturnsIncomplete()
    {
        using var project = new LawProject();
        var marker = Path.Combine(Path.GetDirectoryName(project.Config)!, "entered-law");
        project.SetHang("law", marker);
        using var cancel = new CancellationTokenSource();
        using var output = new StringWriter();
        using var error = new StringWriter();
        var run = CliApplication.RunAsync(["verify", "--config", project.Config, "--format", "json"],
            output, error, cancel.Token);
        using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!File.Exists(marker)) { wait.Token.ThrowIfCancellationRequested(); await Task.Delay(20, wait.Token); }
        cancel.Cancel();
        Assert.Equal(3, await run.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(VerificationOutcome.Incomplete, ReportRenderer.FromJson(output.ToString()).Outcome);
    }

    [Fact]
    public async Task EditorStdinCancellationStopsRealHungLaw()
    {
        using var project = new LawProject();
        var marker = Path.Combine(Path.GetDirectoryName(project.Config)!, "entered-editor-law");
        project.SetHang("law", marker);
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.Environment["GODOT_LAWS_EDITOR_CANCEL_STDIN"] = "1";
        info.ArgumentList.Add(typeof(CliApplication).Assembly.Location);
        foreach (var arg in new[] { "verify", "--config", project.Config, "--format", "json" })
            info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            while (!File.Exists(marker)) { wait.Token.ThrowIfCancellationRequested(); await Task.Delay(20, wait.Token); }
            await process.StandardInput.WriteLineAsync("cancel");
            await process.StandardInput.FlushAsync();
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(3, process.ExitCode);
            Assert.Equal(VerificationOutcome.Incomplete, ReportRenderer.FromJson(await stdout).Outcome);
            _ = await stderr;
        }
        finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
    }

    [Theory]
    [InlineData("law")]
    [InlineData("provider")]
    public async Task DeadlineTerminatesRealHungLawOrProvider(string kind)
    {
        using var project = new LawProject();
        project.SetHang(kind);
        project.SetDeadline(TimeSpan.FromSeconds(6));
        var result = await Verify(project.Config, "--format", "json");
        Assert.Equal(3, result.ExitCode);
        Assert.Equal(VerificationOutcome.Incomplete, result.Report.Outcome);
        Assert.False(result.Report.Coverage.FullSuiteExhausted);
    }

    private static async Task<(int ExitCode, VerificationReport Report, string StandardOutput, string StandardError)> Verify(
        string config, params string[] options)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add(typeof(CliApplication).Assembly.Location);
        info.ArgumentList.Add("verify");
        info.ArgumentList.Add("--config");
        info.ArgumentList.Add(config);
        foreach (var option in options) info.ArgumentList.Add(option);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { process.Kill(entireProcessTree: true); throw; }
        var output = await stdout;
        var error = await stderr;
        return (process.ExitCode, ReportRenderer.FromJson(output), output, error);
    }

    private sealed class LawProject : IDisposable
    {
        private readonly string _root;
        private readonly string _gameSource;
        private readonly string _lawProjectFile;
        private readonly string _lawSource;
        public string Config { get; }

        public LawProject(bool withSpaces = false)
        {
            _root = Path.Combine(Path.GetTempPath(),
                (withSpaces ? "godot laws cli 'quoted' " : "godot-laws-cli-") + Guid.NewGuid().ToString("N"));
            var game = Path.Combine(_root, "Game.Core");
            var laws = Path.Combine(_root, "Game.Laws");
            Directory.CreateDirectory(game);
            Directory.CreateDirectory(laws);
            File.WriteAllText(Path.Combine(game, "Game.Core.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");
            _gameSource = Path.Combine(game, "Rules.cs");
            SetGamePass(false);
            var coreAssembly = System.Security.SecurityElement.Escape(typeof(LawAttribute).Assembly.Location)!;
            _lawProjectFile = Path.Combine(laws, "Game.Laws.csproj");
            File.WriteAllText(_lawProjectFile,
                "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup><ItemGroup>" +
                "<ProjectReference Include=\"../Game.Core/Game.Core.csproj\" />" +
                $"<Reference Include=\"GodotLaws.Core\"><HintPath>{coreAssembly}</HintPath></Reference></ItemGroup></Project>");
            _lawSource = Path.Combine(laws, "Laws.cs");
            WriteLaws(false);
            Config = Path.Combine(_root, "godot-laws.json");
            SetDeadline(TimeSpan.FromSeconds(20));
        }

        public void SetGamePass(bool passes) => File.WriteAllText(_gameSource,
            "namespace Game; public static class Rules { public static bool Pass() => " + (passes ? "true" : "false") + "; }");

        public void ChangeLawDisplayName() => WriteLaws(true);

        private void WriteLaws(bool changed) => File.WriteAllText(_lawSource,
            "using GodotLaws.Core; using Game; public static class Laws { " +
            $"[Law(\"{(changed ? "changed" : "check")}\")] public static bool Check(bool value) => !value || Rules.Pass(); " +
            "[Law(\"noise\")] public static bool Noise(bool value) { System.Console.WriteLine(\"law stdout noise\"); return true; } }");

        public void BreakBuild() => File.WriteAllText(_lawSource, "this is not C#;");

        public void MakeMissingRuntimeDependency()
        {
            File.WriteAllText(_gameSource, "namespace Game; public sealed record State(int Value);");
            var xml = File.ReadAllText(_lawProjectFile).Replace(
                "<ProjectReference Include=\"../Game.Core/Game.Core.csproj\" />",
                "<ProjectReference Include=\"../Game.Core/Game.Core.csproj\"><Private>false</Private></ProjectReference>",
                StringComparison.Ordinal);
            File.WriteAllText(_lawProjectFile, xml);
            File.WriteAllText(_lawSource,
                "using GodotLaws.Core; using Game; public sealed class States : IFiniteDomain<State> { public System.Collections.Generic.IReadOnlyList<State> GetValues() => new[] { new State(1) }; } public static class Laws { [Law(\"load\")] public static bool Check([FromDomain(typeof(States))] State state) => true; }");
        }

        public void SetHang(string kind, string? marker = null)
        {
            var mark = marker is null ? "" : "System.IO.File.WriteAllText(\"" + marker.Replace("\\", "\\\\", StringComparison.Ordinal) + "\", \"ready\");";
            var source = kind == "law"
                ? "using GodotLaws.Core; public static class Laws { [Law(\"hang\")] public static bool Hang(bool value) { if (value) { " + mark + " System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite); } return true; } }"
                : "using GodotLaws.Core; public sealed class HangingDomain : IFiniteDomain<int> { public System.Collections.Generic.IReadOnlyList<int> GetValues() { System.Threading.Thread.Sleep(System.Threading.Timeout.Infinite); return new[] { 1 }; } } public static class Laws { [Law(\"provider\")] public static bool Check([FromDomain(typeof(HangingDomain))] int value) => true; }";
            File.WriteAllText(_lawSource, source);
        }

        public void SetDeadline(TimeSpan duration)
        {
            var config = new
            {
                lawProject = "Game.Laws/Game.Laws.csproj",
                buildConfiguration = "Debug",
                limits = new { wallClockDuration = duration, cleanupGracePeriod = TimeSpan.FromSeconds(2) }
            };
            File.WriteAllText(Config, JsonSerializer.Serialize(config));
        }

        public void Dispose() => Directory.Delete(_root, recursive: true);
    }
}
