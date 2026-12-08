using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;
using System.Xml.Linq;
using GodotLaws.Core;

namespace GodotLaws.Cli.Configuration;

public sealed class ConfigurationException(string message, Exception? inner = null) : Exception(message, inner);

public sealed record CliConfiguration(string ConfigPath, string LawProject, string BuildConfiguration,
    VerificationLimits Limits, ImmutableArray<CoverageInput> CoverageInputs);

public static class CliConfigurationLoader
{
    public static readonly VerificationLimits DefaultLimits = new(
        TotalCases: 1_000_000, CasesPerLaw: 100_000, TraceDepth: 8,
        WallClockDuration: TimeSpan.FromMinutes(2), CleanupGracePeriod: TimeSpan.FromSeconds(3),
        ValuesPerDomain: 10_000, FormattedCounterexampleCharacters: 2_048,
        ObjectGraphDepth: 32, CollectionElements: 10_000, CanonicalValueCharacters: 65_536);

    public static CliConfiguration Load(string path)
    {
        var configPath = Path.GetFullPath(path);
        if (!File.Exists(configPath)) throw new ConfigurationException($"Configuration file not found: {configPath}");
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(configPath));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new ConfigurationException("Configuration must be a JSON object.");
            var baseDirectory = Path.GetDirectoryName(configPath)!;
            var lawProject = RequiredString(root, "lawProject");
            var projectPath = Path.GetFullPath(lawProject, baseDirectory);
            if (!File.Exists(projectPath) || !projectPath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                throw new ConfigurationException($"Law project not found: {projectPath}");
            var buildConfiguration = OptionalString(root, "buildConfiguration") ?? "Debug";
            if (string.IsNullOrWhiteSpace(buildConfiguration)) throw new ConfigurationException("buildConfiguration must be nonempty.");
            var limits = root.TryGetProperty("limits", out var limitsJson) ? ReadLimits(limitsJson) : DefaultLimits;
            limits.Validate();
            var explicitInputs = new List<string>();
            if (root.TryGetProperty("protectedInputs", out var inputs))
            {
                if (inputs.ValueKind != JsonValueKind.Array) throw new ConfigurationException("protectedInputs must be an array.");
                foreach (var entry in inputs.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(entry.GetString()))
                        throw new ConfigurationException("protectedInputs must contain nonempty paths.");
                    explicitInputs.Add(Path.GetFullPath(entry.GetString()!, baseDirectory));
                }
            }
            RejectUnsupportedBuildInputs(projectPath);
            var coverage = CollectInputs(configPath, projectPath, explicitInputs);
            return new(configPath, projectPath, buildConfiguration, limits, coverage);
        }
        catch (ConfigurationException) { throw; }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or ArgumentException or System.Xml.XmlException)
        {
            throw new ConfigurationException($"Invalid configuration or protected input: {ex.Message}", ex);
        }
    }

    private static string RequiredString(JsonElement root, string name) => OptionalString(root, name)
        ?? throw new ConfigurationException($"Missing required {name}.");

    private static VerificationLimits ReadLimits(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object) throw new ConfigurationException("limits must be an object.");
        T Read<T>(string name, T fallback)
        {
            foreach (var property in json.EnumerateObject())
                if (property.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    return property.Value.Deserialize<T>()!;
            return fallback;
        }
        return new(
            Read("totalCases", DefaultLimits.TotalCases),
            Read("casesPerLaw", DefaultLimits.CasesPerLaw),
            Read("traceDepth", DefaultLimits.TraceDepth),
            Read("wallClockDuration", DefaultLimits.WallClockDuration),
            Read("cleanupGracePeriod", DefaultLimits.CleanupGracePeriod),
            Read("valuesPerDomain", DefaultLimits.ValuesPerDomain),
            Read("formattedCounterexampleCharacters", DefaultLimits.FormattedCounterexampleCharacters),
            Read("objectGraphDepth", DefaultLimits.ObjectGraphDepth),
            Read("collectionElements", DefaultLimits.CollectionElements),
            Read("canonicalValueCharacters", DefaultLimits.CanonicalValueCharacters));
    }

    private static string? OptionalString(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out var value)) return null;
        if (value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(value.GetString()))
            throw new ConfigurationException($"{name} must be a nonempty string.");
        return value.GetString();
    }

    private static void RejectUnsupportedBuildInputs(string projectPath)
    {
        var projectDirectory = Path.GetDirectoryName(projectPath)!;
        ValidateBuildFile(projectPath, projectDirectory);
        for (var directory = projectDirectory; directory is not null; directory = Directory.GetParent(directory)?.FullName)
            foreach (var name in new[] { "Directory.Build.props", "Directory.Build.targets" })
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate)) ValidateBuildFile(candidate, projectDirectory);
            }
    }

    private static void ValidateBuildFile(string path, string projectDirectory)
    {
        var document = XDocument.Load(path);
        foreach (var element in document.Descendants())
        {
            var tag = element.Name.LocalName;
            if (tag is "Import" or "Target" or "UsingTask")
                throw new ConfigurationException($"Custom {tag} in law project is unsupported for coverage fingerprinting.");
            if (tag != "Compile") continue;
            if (element.Attribute("Remove") is not null || element.Attribute("Update") is not null)
                throw new ConfigurationException("Custom Compile Remove/Update is unsupported for coverage fingerprinting.");
            var include = (string?)element.Attribute("Include");
            if (include is null) continue;
            if (include.IndexOfAny(['$', '*', '?', ';']) >= 0)
                throw new ConfigurationException("Dynamic or wildcard Compile Include is unsupported.");
            var full = Path.GetFullPath(include, projectDirectory);
            if (!IsWithin(full, projectDirectory))
                throw new ConfigurationException("External Compile Include must be moved into the law project directory.");
        }
    }

    private static ImmutableArray<CoverageInput> CollectInputs(string configPath, string projectPath, IEnumerable<string> explicitInputs)
    {
        var projectDirectory = Path.GetDirectoryName(projectPath)!;
        var files = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(projectDirectory);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var child in Directory.EnumerateDirectories(directory))
            {
                if (Path.GetFileName(child) is "bin" or "obj" or ".git" or ".godot") continue;
                if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
                    throw new ConfigurationException($"Symlinked protected directory is unsupported: {child}");
                pending.Push(child);
            }
            foreach (var file in Directory.EnumerateFiles(directory))
            {
                if (file.EndsWith(".uid", StringComparison.OrdinalIgnoreCase)) continue;
                if ((File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                    throw new ConfigurationException($"Symlinked protected input is unsupported: {file}");
                files.Add(Path.GetFullPath(file));
            }
        }
        files.Add(configPath);
        for (var directory = projectDirectory; directory is not null; directory = Directory.GetParent(directory)?.FullName)
            foreach (var name in new[] { "Directory.Build.props", "Directory.Build.targets", "global.json" })
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate)) files.Add(candidate);
            }
        foreach (var file in explicitInputs)
        {
            if (!File.Exists(file)) throw new ConfigurationException($"Protected input not found: {file}");
            files.Add(file);
        }
        var root = Path.GetDirectoryName(configPath)!;
        while (files.Any(file => !IsWithin(file, root)))
            root = Directory.GetParent(root)?.FullName
                ?? throw new ConfigurationException("Protected inputs do not share a filesystem root.");
        return files.Select(file => new CoverageInput(
                Path.GetRelativePath(root, file).Replace('\\', '/'),
                Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant()))
            .OrderBy(input => input.Path, StringComparer.Ordinal).ToImmutableArray();
    }

    private static bool IsWithin(string path, string directory)
    {
        var relative = Path.GetRelativePath(directory, path);
        return relative != ".." && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
            !Path.IsPathRooted(relative);
    }
}
