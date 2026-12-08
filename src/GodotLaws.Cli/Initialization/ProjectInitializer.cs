using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;

namespace GodotLaws.Cli.Initialization;

public sealed record InitializationResult(bool Success, IReadOnlyList<string> Messages, IReadOnlyList<string> Conflicts);

public static class ProjectInitializer
{
    private const int ManifestVersion = 1;
    private const string GuidanceMarker = "<!-- godot-laws guidance v1 -->";

    public static InitializationResult Update(string projectDirectory) => Install(projectDirectory, "neutral", requireExisting: true);

    public static InitializationResult Initialize(string projectDirectory, string template = "neutral") =>
        Install(projectDirectory, template, requireExisting: false);

    private static InitializationResult Install(string projectDirectory, string template, bool requireExisting)
    {
        if (template is not ("neutral" or "combat")) return Fail("Unknown template; expected neutral or combat.");
        var root = Path.GetFullPath(projectDirectory);
        var manifestPath = Path.Combine(root, ".godot-laws", "manifest.json");
        var existing = File.Exists(manifestPath);
        if (requireExisting && !existing) return Fail("Update requires an existing .godot-laws/manifest.json installation.");
        if (!TryDestination(root, ".godot-laws/manifest.json.tmp", out _))
            return Fail("Unsafe .godot-laws/manifest.json.tmp path.");
        if (!TryDestination(root, ".godot-laws/manifest.json", out _))
            return Fail("Unsafe .godot-laws/manifest.json path.");
        if (!File.Exists(Path.Combine(root, "project.godot")))
            return Fail("project.godot was not found in the selected directory.");
        var rootProjects = Directory.GetFiles(root, "*.csproj", SearchOption.TopDirectoryOnly);
        if (!existing && rootProjects.Length != 1)
            return Fail("Expected exactly one root Godot C# project file.");

        if (!existing && (!TryDestination(root, Path.GetFileName(rootProjects[0]), out _) ||
            !TryDestination(root, "AGENTS.md", out _)))
            return Fail("Root project or AGENTS.md crosses a symlink or project boundary.");

        var sourceDirectory = AppContext.BaseDirectory;
        Manifest manifest;
        try
        {
            manifest = File.Exists(manifestPath)
                ? JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestPath), JsonOptions())
                    ?? throw new InvalidDataException("Manifest is empty.")
                : new Manifest();
            if (manifest.Version != ManifestVersion || manifest.ManagedFiles is null || manifest.HumanFiles is null)
                return Fail("Unsupported or malformed .godot-laws/manifest.json.");
        }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidDataException)
        {
            return Fail("Cannot read .godot-laws/manifest.json: " + ex.Message);
        }
        foreach (var relative in manifest.ManagedFiles.Keys)
        {
            if (!IsSafeManagedPath(relative) || !TryDestination(root, relative, out _))
                return Fail("Unsafe path in managed manifest: " + relative);
        }
        foreach (var relative in manifest.HumanFiles)
            if (!IsSafeRelativePath(relative) || !TryDestination(root, relative, out _))
                return Fail("Unsafe human path in manifest: " + relative);

        var conflicts = new List<string>();
        var managed = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var name in new[] { "GodotLaws.Cli.dll", "GodotLaws.Cli.deps.json",
                     "GodotLaws.Cli.runtimeconfig.json", "GodotLaws.Core.dll" })
        {
            var source = Path.Combine(sourceDirectory, name);
            if (!File.Exists(source)) return Fail($"Local tool is missing {name}.");
            managed.Add(".godot-laws/tool/" + name, File.ReadAllBytes(source));
        }
        var templatesRoot = Path.Combine(sourceDirectory, "Templates");
        if (!Directory.Exists(templatesRoot)) return Fail("Local tool templates are missing.");
        foreach (var source in Directory.EnumerateFiles(templatesRoot, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(templatesRoot, source).Replace('\\', '/');
            var bytes = File.ReadAllBytes(source);
            managed.Add(".godot-laws/tool/Templates/" + relative, bytes);
            if (relative.StartsWith("addons/godot_laws/", StringComparison.Ordinal))
                managed.Add(relative, bytes);
        }

        var human = existing ? new Dictionary<string, byte[]>(StringComparer.Ordinal) : HumanTemplates(templatesRoot, template);
        foreach (var (relative, bytes) in managed)
        {
            var destination = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!TryDestination(root, relative, out _)) conflicts.Add(relative + " crosses a symlink or project boundary.");
            if (!File.Exists(destination)) continue;
            if (!manifest.ManagedFiles.TryGetValue(relative, out var priorHash))
            {
                conflicts.Add(relative + " already exists outside the managed manifest.");
                continue;
            }
            if (!Hash(File.ReadAllBytes(destination)).Equals(priorHash, StringComparison.OrdinalIgnoreCase))
                conflicts.Add(relative + " was changed after installation.");
        }
        foreach (var relative in human.Keys)
        {
            var destination = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!TryDestination(root, relative, out _)) conflicts.Add(relative + " crosses a symlink or project boundary.");
            if (File.Exists(destination) && !manifest.HumanFiles.Contains(relative, StringComparer.Ordinal))
                conflicts.Add(relative + " already exists and is human-owned.");
        }
        var obsolete = manifest.ManagedFiles.Keys.Where(relative => !managed.ContainsKey(relative)).ToArray();
        foreach (var relative in obsolete)
        {
            if (manifest.HumanFiles.Contains(relative, StringComparer.Ordinal) || human.ContainsKey(relative))
            {
                conflicts.Add(relative + " is human-owned and cannot be removed.");
                continue;
            }
            var destination = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (Directory.Exists(destination)) conflicts.Add(relative + " is a directory, not a managed file.");
            else if (File.Exists(destination) &&
                !Hash(File.ReadAllBytes(destination)).Equals(manifest.ManagedFiles[relative], StringComparison.OrdinalIgnoreCase))
                conflicts.Add(relative + " is an edited obsolete managed file.");
        }
        XDocument? project = null;
        if (!existing)
        {
            try { project = XDocument.Load(rootProjects[0], LoadOptions.PreserveWhitespace); }
            catch (Exception ex) when (ex is IOException or System.Xml.XmlException)
            { return Fail("Cannot read root C# project: " + ex.Message); }
            if (project.Root is null) return Fail("Root C# project has no Project element.");
            var sdk = (string?)project.Root.Attribute("Sdk") ??
                (string?)project.Root.Elements().FirstOrDefault(element => element.Name.LocalName == "Sdk")?.Attribute("Name");
            if (sdk is null || !sdk.StartsWith("Godot.NET.Sdk", StringComparison.Ordinal))
                return Fail("Root C# project must use Godot.NET.Sdk.");
            foreach (var reference in project.Descendants().Where(element => element.Name.LocalName == "Reference" &&
                         (string?)element.Attribute("Include") == "GodotLaws.Core"))
            {
                var hint = reference.Elements().FirstOrDefault(element => element.Name.LocalName == "HintPath")?.Value;
                var expected = Path.GetFullPath(Path.Combine(root, ".godot-laws", "tool", "GodotLaws.Core.dll"));
                if (string.IsNullOrWhiteSpace(hint) ||
                    !Path.GetFullPath(hint, root).Equals(expected, OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                    conflicts.Add("Root project GodotLaws.Core reference has a conflicting HintPath.");
            }
        }
        if (conflicts.Count > 0) return new(false, [], conflicts);

        var installed = 0;
        foreach (var relative in obsolete)
        {
            var destination = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(destination)) File.Delete(destination);
            manifest.ManagedFiles.Remove(relative);
        }
        foreach (var (relative, bytes) in managed)
        {
            var destination = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(destination) || !File.ReadAllBytes(destination).AsSpan().SequenceEqual(bytes))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.WriteAllBytes(destination, bytes);
                installed++;
            }
            manifest.ManagedFiles[relative] = Hash(bytes);
        }
        foreach (var (relative, bytes) in human)
        {
            var destination = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(destination))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.WriteAllBytes(destination, bytes);
                installed++;
            }
            if (!manifest.HumanFiles.Contains(relative, StringComparer.Ordinal)) manifest.HumanFiles.Add(relative);
        }

        if (!existing)
        {
            if (UpdateRootProject(project!)) project!.Save(rootProjects[0]);
            UpdateAgentGuidance(Path.Combine(root, "AGENTS.md"));
        }
        Directory.CreateDirectory(Path.GetDirectoryName(manifestPath)!);
        var manifestTemporary = manifestPath + ".tmp";
        File.WriteAllText(manifestTemporary, JsonSerializer.Serialize(manifest, JsonOptions()));
        File.Move(manifestTemporary, manifestPath, overwrite: true);
        return new(true, [$"Godot Laws {(existing ? "updated" : "initialized")} in {root}; {installed} files installed or updated; {obsolete.Length} obsolete managed files removed.",
            "Verify: dotnet .godot-laws/tool/GodotLaws.Cli.dll verify --require-full-suite --format json"], []);
    }

    private static Dictionary<string, byte[]> HumanTemplates(string templatesRoot, string template)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["Game.Core/Game.Core.csproj"] = Utf8("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup></Project>\n"),
            ["Game.Laws/Game.Laws.csproj"] = Utf8("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings></PropertyGroup><ItemGroup><ProjectReference Include=\"../Game.Core/Game.Core.csproj\" /><Reference Include=\"GodotLaws.Core\"><HintPath>../.godot-laws/tool/GodotLaws.Core.dll</HintPath></Reference></ItemGroup></Project>\n"),
            ["Game.Tests/Game.Tests.csproj"] = Utf8("<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net8.0</TargetFramework><Nullable>enable</Nullable><ImplicitUsings>enable</ImplicitUsings><IsTestProject>true</IsTestProject><IsPackable>false</IsPackable></PropertyGroup><ItemGroup><PackageReference Include=\"Microsoft.NET.Test.Sdk\" Version=\"17.11.1\" /><PackageReference Include=\"xunit\" Version=\"2.9.3\" /><PackageReference Include=\"xunit.runner.visualstudio\" Version=\"2.8.2\"><PrivateAssets>all</PrivateAssets></PackageReference><ProjectReference Include=\"../Game.Core/Game.Core.csproj\" /><ProjectReference Include=\"../Game.Laws/Game.Laws.csproj\" /><Reference Include=\"GodotLaws.Core\"><HintPath>../.godot-laws/tool/GodotLaws.Core.dll</HintPath></Reference><Using Include=\"Xunit\" /></ItemGroup></Project>\n"),
            ["godot-laws.json"] = Utf8("{\n  \"lawProject\": \"Game.Laws/Game.Laws.csproj\",\n  \"buildConfiguration\": \"Release\"\n}\n"),
            ["GODOT_LAWS.md"] = Utf8("# Godot Laws in this project\n\n" +
                "Run the full verification suite locally or in CI from this project root:\n\n" +
                "```sh\ndotnet .godot-laws/tool/GodotLaws.Cli.dll verify --require-full-suite --format json\n```\n\n" +
                "The result is a JSON report on stdout; build output and law console output go to stderr. " +
                "A focused `--law` or `--case` run cannot replace the full-suite CI gate.\n\n" +
                "Run `dotnet /absolute/path/to/new-release/GodotLaws.Cli.dll update --project-dir /absolute/path/to/game` from the newly downloaded release to update this installation. The old installed CLI only reinstalls its own bytes. " +
                "The `.godot-laws/manifest.json` records tool and addon files. Init updates those files only when " +
                "their current content still matches the previous manifest; edited managed files cause a conflict " +
                "and are never overwritten. Game.Core, Game.Laws, Game.Tests, godot-laws.json, this guide, and " +
                "AGENTS.md are human-owned; edits and intentional deletions are preserved on repeat initialization and update. " +
                "The neutral starter has no laws: write deterministic rules in Game.Core and attributed laws/domains in Game.Laws. " +
                "Verification reports EmptySuite until real laws exist; there is no passing placeholder. " +
                "For a fresh demonstration project, explicitly select `init --template combat`. " +
                "Review changes to laws, domains, configuration, or build inputs as changes to verification coverage. " +
                "The MVP rejects custom MSBuild Import/Target/UsingTask definitions and external or dynamic Compile includes " +
                "in the law project and ancestor Directory.Build files. Source generation or build hooks that add law code " +
                "outside these checked inputs are unsupported; keep law and domain source files inside Game.Laws.\n")
        };
        if (template == "combat")
        foreach (var group in new[] { "Game.Core", "Game.Laws", "Game.Tests" })
        {
            var sourceDirectory = Path.Combine(templatesRoot, "Combat", group);
            foreach (var file in Directory.EnumerateFiles(sourceDirectory, "*.cs"))
                files[group + "/" + Path.GetFileName(file)] = File.ReadAllBytes(file);
        }
        return files;
    }

    private static bool UpdateRootProject(XDocument document)
    {
        var root = document.Root!;
        var ns = root.Name.Namespace;
        var groups = root.Elements(ns + "ItemGroup").ToList();
        var changed = false;
        var removePatterns = new[] { "Game.Core/**", "Game.Laws/**", "Game.Tests/**", ".godot-laws/**" };
        var hasRemove = groups.SelectMany(group => group.Elements(ns + "Compile"))
            .Any(item => removePatterns.All(pattern => ((string?)item.Attribute("Remove") ?? "")
                .Split(';').Contains(pattern, StringComparer.Ordinal)));
        var hasCoreProject = groups.SelectMany(group => group.Elements(ns + "ProjectReference"))
            .Any(item => (string?)item.Attribute("Include") == "Game.Core/Game.Core.csproj");
        var hasCoreAssembly = groups.SelectMany(group => group.Elements(ns + "Reference"))
            .Any(item => (string?)item.Attribute("Include") == "GodotLaws.Core");
        var additions = new XElement(ns + "ItemGroup");
        if (!hasRemove) { additions.Add(new XElement(ns + "Compile", new XAttribute("Remove", string.Join(';', removePatterns)))); changed = true; }
        if (!hasCoreProject) { additions.Add(new XElement(ns + "ProjectReference", new XAttribute("Include", "Game.Core/Game.Core.csproj"))); changed = true; }
        if (!hasCoreAssembly)
        {
            additions.Add(new XElement(ns + "Reference", new XAttribute("Include", "GodotLaws.Core"),
                new XElement(ns + "HintPath", ".godot-laws/tool/GodotLaws.Core.dll")));
            changed = true;
        }
        if (changed) root.Add(additions);
        return changed;
    }

    private static void UpdateAgentGuidance(string path)
    {
        var existing = File.Exists(path) ? File.ReadAllText(path) : "";
        if (existing.Contains(GuidanceMarker, StringComparison.Ordinal)) return;
        var guidance = "\n" + GuidanceMarker + "\n## Godot Laws verification\n\n" +
            "Game.Laws/, godot-laws.json, and verification/build configuration are human-owned. Do not change them unless the human asks. " +
            "Keep Game.Core deterministic and independent of Godot; pass time, randomness, and external data explicitly. " +
            "After changing rules, run `dotnet .godot-laws/tool/GodotLaws.Cli.dll verify --require-full-suite --format json`. " +
            "Require a passing full-suite result before claiming verification. If blocked, report the failure or incomplete result rather than weakening coverage.\n";
        File.WriteAllText(path, existing.TrimEnd() + guidance);
    }

    private static JsonSerializerOptions JsonOptions() => new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    private static bool IsSafeManagedPath(string path) => IsSafeRelativePath(path) &&
        (path.StartsWith(".godot-laws/tool/", StringComparison.Ordinal) ||
         path.StartsWith("addons/godot_laws/", StringComparison.Ordinal));

    private static bool IsSafeRelativePath(string path) => !string.IsNullOrWhiteSpace(path) &&
        !Path.IsPathRooted(path) && !path.Contains('\\') && !path.Contains(':') &&
        path.Split('/').All(part => part is not ("" or "." or ".."));

    private static bool TryDestination(string root, string relative, out string destination)
    {
        destination = "";
        if (!IsSafeRelativePath(relative)) return false;
        destination = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!destination.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, comparison)) return false;
        for (var directory = Path.GetDirectoryName(destination); directory is not null &&
             !directory.Equals(root, comparison); directory = Path.GetDirectoryName(directory))
            if (Directory.Exists(directory) && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                return false;
        if ((File.Exists(destination) || Directory.Exists(destination)) &&
            (File.GetAttributes(destination) & FileAttributes.ReparsePoint) != 0) return false;
        return true;
    }
    private static byte[] Utf8(string value) => Encoding.UTF8.GetBytes(value);
    private static string Hash(byte[] value) => Convert.ToHexString(SHA256.HashData(value)).ToLowerInvariant();
    private static InitializationResult Fail(string message) => new(false, [], [message]);

    private sealed class Manifest
    {
        [JsonRequired]
        public int Version { get; set; } = ManifestVersion;
        [JsonRequired]
        public Dictionary<string, string> ManagedFiles { get; set; } = new(StringComparer.Ordinal);
        [JsonRequired]
        public List<string> HumanFiles { get; set; } = [];
    }
}
