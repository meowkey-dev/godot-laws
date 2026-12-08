using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using GodotLaws.Core;

namespace GodotLaws.Cli.Tests.Initialization;

public sealed class InitializationTests
{
    [Fact]
    public async Task InitCreatesVerifiableProjectsAndPreservesHumanEdits()
    {
        using var game = new FreshGame();
        var first = await game.InitCombat();
        Assert.Equal(0, first.ExitCode);
        Assert.True(File.Exists(game.At(".godot-laws/tool/GodotLaws.Cli.dll")));
        Assert.True(File.Exists(game.At(".godot-laws/tool/Templates/Combat/Game.Laws/CombatLaws.cs")));
        Assert.True(File.Exists(game.At(".godot-laws/tool/Templates/addons/godot_laws/plugin.cfg")));
        Assert.True(File.Exists(game.At("addons/godot_laws/plugin.cfg")));
        Assert.True(File.Exists(game.At("Game.Core/CombatRules.cs")));
        Assert.True(File.Exists(game.At("Game.Laws/CombatLaws.cs")));
        Assert.True(File.Exists(game.At("Game.Tests/Game.Tests.csproj")));
        Assert.Contains("--require-full-suite --format json", File.ReadAllText(game.At("GODOT_LAWS.md")));
        Assert.Contains("manifest", File.ReadAllText(game.At("GODOT_LAWS.md")));
        Assert.Contains("Game.Core/**", File.ReadAllText(game.At("MyGame.csproj")));
        Assert.Contains("GodotLaws.Core.dll", File.ReadAllText(game.At("MyGame.csproj")));
        Assert.Contains("--require-full-suite --format json", File.ReadAllText(game.At("AGENTS.md")));
        var lawFile = game.At("Game.Laws/CombatLaws.cs");
        File.AppendAllText(lawFile, "\n// human edit\n");
        var second = await game.InitCombat();
        Assert.Equal(0, second.ExitCode);
        Assert.Contains("human edit", File.ReadAllText(lawFile));
        Assert.Equal(0, (await game.InitUsingInstalledTool()).ExitCode);
        var verify = await game.Verify();
        Assert.Equal(0, verify.ExitCode);
        Assert.Equal(472, ReportRenderer.FromJson(verify.StandardOutput).Coverage.CheckedCases);
        var generatedTests = await game.TestGeneratedProjects();
        Assert.Equal(0, generatedTests.ExitCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ModifiedManagedBinaryBlocksUpdateWithoutOverwrite(bool update)
    {
        using var game = new FreshGame();
        Assert.Equal(0, (await game.InitCombat()).ExitCode);
        var core = game.At(".godot-laws/tool/GodotLaws.Core.dll");
        var modified = File.ReadAllBytes(core).Concat(new byte[] { 0x11 }).ToArray();
        File.WriteAllBytes(core, modified);
        var before = Convert.ToHexString(SHA256.HashData(modified));
        var repeat = (update ? await game.Update() : await game.InitCombat());
        Assert.Equal(2, repeat.ExitCode);
        Assert.Contains("conflict", repeat.StandardError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(core))));
    }

    [Fact]
    public async Task PreexistingHumanConfigurationIsConflictWithoutPartialInstallation()
    {
        using var game = new FreshGame();
        var configuration = game.At("godot-laws.json");
        File.WriteAllText(configuration, "{ \"mySetting\": true }");
        var result = await game.InitCombat();
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("conflict", result.StandardError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("{ \"mySetting\": true }", File.ReadAllText(configuration));
        Assert.False(File.Exists(game.At(".godot-laws/tool/GodotLaws.Cli.dll")));
    }

    [Fact]
    public async Task WrongCoreReferenceIsConflictWithoutChangingRootProject()
    {
        using var game = new FreshGame();
        var rootProject = game.At("MyGame.csproj");
        var original = "<Project Sdk=\"Godot.NET.Sdk/4.6.3\"><ItemGroup><Reference Include=\"GodotLaws.Core\"><HintPath>another/Core.dll</HintPath></Reference></ItemGroup></Project>";
        File.WriteAllText(rootProject, original);
        var result = await game.InitCombat();
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("conflict", result.StandardError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(original, File.ReadAllText(rootProject));
        Assert.False(File.Exists(game.At(".godot-laws/tool/GodotLaws.Cli.dll")));
    }

    [Fact]
    public async Task NonGodotRootProjectIsRejected()
    {
        using var game = new FreshGame();
        File.WriteAllText(game.At("MyGame.csproj"), "<Project Sdk=\"Microsoft.NET.Sdk\" />");
        var result = await game.InitCombat();
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("Godot.NET.Sdk", result.StandardError);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnchangedObsoleteManagedAddonFileIsRemoved(bool update)
    {
        using var game = new FreshGame();
        Assert.Equal(0, (await game.InitCombat()).ExitCode);
        var obsolete = "addons/godot_laws/OldPlugin.cs";
        var path = game.At(obsolete);
        File.WriteAllText(path, "old managed addon");
        game.AddManagedManifestEntry(obsolete, "old managed addon");
        Assert.Equal(0, ((update ? await game.Update() : await game.InitCombat())).ExitCode);
        Assert.False(File.Exists(path));
        Assert.True(File.Exists(game.At("Game.Laws/CombatLaws.cs")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditedObsoleteManagedFileIsConflictAndNeverDeleted(bool update)
    {
        using var game = new FreshGame();
        Assert.Equal(0, (await game.InitCombat()).ExitCode);
        var obsolete = "addons/godot_laws/OldPlugin.cs";
        var path = game.At(obsolete);
        File.WriteAllText(path, "human edit");
        game.AddManagedManifestEntry(obsolete, "old managed addon");
        var result = (update ? await game.Update() : await game.InitCombat());
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("conflict", result.StandardError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("human edit", File.ReadAllText(path));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ManifestTraversalIsRejectedBeforeDeletion(bool update)
    {
        using var game = new FreshGame();
        Assert.Equal(0, (await game.InitCombat()).ExitCode);
        var outside = Path.Combine(Path.GetDirectoryName(game.At("project.godot"))!, "..", "outside-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(outside, "keep");
        try
        {
            game.AddManagedManifestEntry("../" + Path.GetFileName(outside), "keep");
            var result = (update ? await game.Update() : await game.InitCombat());
            Assert.Equal(2, result.ExitCode);
            Assert.Equal("keep", File.ReadAllText(outside));
        }
        finally { File.Delete(outside); }
    }

    [Fact]
    public async Task DefaultInitBuildsNeutralProjectsAndEmptySuiteIsAnError()
    {
        // T18-S01: no sample game or fabricated successful law.
        using var game = new FreshGame();
        Assert.Equal(0, (await game.Init()).ExitCode);
        Assert.Empty(Directory.GetFiles(game.At("Game.Core"), "*.cs"));
        Assert.Empty(Directory.GetFiles(game.At("Game.Laws"), "*.cs"));
        var build = await RunDotnet("build", game.At("Game.Laws/Game.Laws.csproj"), "--configuration", "Release");
        Assert.Equal(0, build.ExitCode);
        var verify = await game.Verify();
        Assert.Equal(2, verify.ExitCode);
        Assert.Contains("EmptySuite", verify.StandardOutput);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExistingVersionOneInstallPreservesHumanEditsAndDeletions(bool update)
    {
        // T17-S01: existing v1 metadata is sufficient to recognize intentional deletion.
        using var game = new FreshGame();
        Assert.Equal(0, (await game.InitCombat()).ExitCode);
        var deleted = new[] { "Game.Core/CombatRules.cs", "Game.Laws/CombatLaws.cs", "Game.Tests/CombatTests.cs",
            "Game.Tests/Game.Tests.csproj", "godot-laws.json", "GODOT_LAWS.md" };
        foreach (var path in deleted) File.Delete(game.At(path));
        File.WriteAllText(game.At("AGENTS.md"), "Custom guidance without managed marker.\n");
        File.WriteAllText(game.At("MyGame.csproj"), "Custom root project bytes; do not parse or rewrite.");
        var humanPaths = new[] { "AGENTS.md", "MyGame.csproj", "Game.Laws/Game.Laws.csproj" };
        var before = humanPaths.ToDictionary(path => path, path => File.ReadAllBytes(game.At(path)));
        var result = update ? await game.Update() : await game.InitCombat();
        Assert.Equal(0, result.ExitCode);
        foreach (var path in deleted) Assert.False(File.Exists(game.At(path)), path);
        foreach (var (path, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(game.At(path)));
        File.Delete(game.At("AGENTS.md"));
        Assert.Equal(0, (update ? await game.Update() : await game.Init()).ExitCode);
        Assert.False(File.Exists(game.At("AGENTS.md")));
    }

    [Fact]
    public async Task UpdateRequiresManifestWithoutWritingFiles()
    {
        using var game = new FreshGame();
        var result = await game.Update();
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("manifest", result.StandardError, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(game.At(".godot-laws")));
        Assert.False(Directory.Exists(game.At("Game.Core")));
    }

    [Fact]
    public async Task UpdateRefreshesRecognizedManagedFilesOnly()
    {
        using var game = new FreshGame();
        Assert.Equal(0, (await game.Init()).ExitCode);
        var relative = "addons/godot_laws/plugin.cfg";
        var expected = File.ReadAllBytes(game.At(relative));
        File.WriteAllText(game.At(relative), "previous installed version");
        game.AddManagedManifestEntry(relative, "previous installed version");
        var before = Directory.GetFiles(game.At(""), "*", SearchOption.AllDirectories)
            .Where(path => !path.Contains(".godot-laws") && !path.Contains("addons"))
            .ToDictionary(path => path, File.ReadAllBytes);
        Assert.Equal(0, (await game.Update()).ExitCode);
        Assert.Equal(expected, File.ReadAllBytes(game.At(relative)));
        foreach (var (path, bytes) in before) Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"version\":2,\"managedFiles\":{},\"humanFiles\":[]}")]
    public async Task UpdateRejectsMalformedOrUnsupportedManifestBeforeWriting(string manifest)
    {
        using var game = new FreshGame();
        Directory.CreateDirectory(game.At(".godot-laws"));
        File.WriteAllText(game.At(".godot-laws/manifest.json"), manifest);
        Assert.Equal(2, (await game.Update()).ExitCode);
        Assert.False(Directory.Exists(game.At(".godot-laws/tool")));
        Assert.Equal(manifest, File.ReadAllText(game.At(".godot-laws/manifest.json")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateRejectsSymlinkedManifestTemporaryBeforeChangingManagedFiles(bool targetExists)
    {
        if (OperatingSystem.IsWindows()) return; // Symlink creation requires host privileges on Windows.
        using var game = new FreshGame();
        Assert.Equal(0, (await game.Init()).ExitCode);
        var external = game.At("external.txt");
        if (targetExists) File.WriteAllText(external, "KEEP");
        File.CreateSymbolicLink(game.At(".godot-laws/manifest.json.tmp"), external);
        File.WriteAllText(game.At("addons/godot_laws/plugin.cfg"), "prior version");
        game.AddManagedManifestEntry("addons/godot_laws/plugin.cfg", "prior version");
        var result = await game.Update();
        Assert.Equal(2, result.ExitCode);
        if (targetExists) Assert.Equal("KEEP", File.ReadAllText(external));
        else Assert.False(File.Exists(external));
        Assert.Equal("prior version", File.ReadAllText(game.At("addons/godot_laws/plugin.cfg")));
    }

    [Theory]
    [InlineData("MyGame.csproj")]
    [InlineData("AGENTS.md")]
    public async Task FreshInitRejectsSymlinkedHumanWriteDestinations(string path)
    {
        if (OperatingSystem.IsWindows()) return;
        using var game = new FreshGame();
        var external = game.At("external.txt");
        var content = "<Project Sdk=\"Godot.NET.Sdk/4.6.3\" />";
        File.WriteAllText(external, content);
        File.Delete(game.At(path));
        File.CreateSymbolicLink(game.At(path), external);
        Assert.Equal(2, (await game.Init()).ExitCode);
        Assert.Equal(content, File.ReadAllText(external));
        Assert.False(Directory.Exists(game.At(".godot-laws")));
    }

    private sealed class FreshGame : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "godot-laws-init-" + Guid.NewGuid().ToString("N"));
        public FreshGame()
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(At("project.godot"), "config_version=5\n");
            File.WriteAllText(At("MyGame.csproj"), "<Project Sdk=\"Godot.NET.Sdk/4.6.3\"><PropertyGroup><TargetFramework>net8.0</TargetFramework></PropertyGroup></Project>");
        }
        public string At(string path) => Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));
        public Task<(int ExitCode, string StandardOutput, string StandardError)> Init() => Run(CliDll, "init", "--project-dir", _root);
        public Task<(int ExitCode, string StandardOutput, string StandardError)> InitCombat() => Run(CliDll, "init", "--project-dir", _root, "--template", "combat");
        public Task<(int ExitCode, string StandardOutput, string StandardError)> Update() => Run(CliDll, "update", "--project-dir", _root);
        public Task<(int ExitCode, string StandardOutput, string StandardError)> InitUsingInstalledTool() =>
            Run(At(".godot-laws/tool/GodotLaws.Cli.dll"), "init", "--project-dir", _root);
        public Task<(int ExitCode, string StandardOutput, string StandardError)> Verify() =>
            Run(At(".godot-laws/tool/GodotLaws.Cli.dll"), "verify", "--config", At("godot-laws.json"), "--require-full-suite", "--format", "json");
        public Task<(int ExitCode, string StandardOutput, string StandardError)> TestGeneratedProjects() =>
            RunDotnet("test", At("Game.Tests/Game.Tests.csproj"), "--configuration", "Release", "--nologo");
        public void AddManagedManifestEntry(string relativePath, string originalContent)
        {
            var path = At(".godot-laws/manifest.json");
            var manifest = JsonNode.Parse(File.ReadAllText(path))!;
            manifest["managedFiles"]![relativePath] = Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(originalContent))).ToLowerInvariant();
            File.WriteAllText(path, manifest.ToJsonString());
        }
        public void Dispose() => Directory.Delete(_root, recursive: true);
    }

    private static string CliDll
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "GodotLaws.sln"))) root = root.Parent;
            if (root is null) throw new InvalidOperationException("Repository root not found.");
            var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
            return Path.Combine(root.FullName, "src", "GodotLaws.Cli", "bin", configuration, "net8.0", "GodotLaws.Cli.dll");
        }
    }

    private static async Task<(int ExitCode, string StandardOutput, string StandardError)> Run(string dll, params string[] args)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add(dll);
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(40));
        return (process.ExitCode, await stdout, await stderr);
    }

    private static async Task<(int ExitCode, string StandardOutput, string StandardError)> RunDotnet(params string[] args)
    {
        var info = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(40));
        return (process.ExitCode, await stdout, await stderr);
    }
}
