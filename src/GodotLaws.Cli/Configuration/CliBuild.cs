using GodotLaws.Cli.Supervision;
using GodotLaws.Core;

namespace GodotLaws.Cli.Configuration;

public sealed record CliBuildResult(VerificationOutcome Outcome, string? TargetPath, string Log, string? Reason);

public static class CliBuild
{
    public static async Task<CliBuildResult> RunAsync(CliConfiguration configuration, SupervisionBudget budget,
        CancellationToken cancellationToken = default)
    {
        var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        var directory = Path.GetDirectoryName(configuration.LawProject)!;
        var build = await BuildSupervisor.RunAsync(new(dotnet,
            ["build", configuration.LawProject, "--configuration", configuration.BuildConfiguration,
             "--disable-build-servers", "--nologo"], directory), budget, cancellationToken);
        var log = build.StandardOutput + build.StandardError;
        if (build.Outcome != VerificationOutcome.Passed)
            return new(build.Outcome, null, log, build.Reason ?? "Law project build failed.");
        var property = await BuildSupervisor.RunAsync(new(dotnet,
            ["msbuild", configuration.LawProject, "-nologo", "-nodeReuse:false",
             "-property:Configuration=" + configuration.BuildConfiguration, "-getProperty:TargetPath"], directory),
            budget, cancellationToken);
        log += property.StandardOutput + property.StandardError;
        if (property.Outcome != VerificationOutcome.Passed)
            return new(property.Outcome, null, log, property.Reason ?? "Cannot resolve law assembly path.");
        var target = property.StandardOutput.Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim();
        if (string.IsNullOrWhiteSpace(target))
            return new(VerificationOutcome.Error, null, log, "MSBuild returned no TargetPath.");
        if (!Path.IsPathRooted(target)) target = Path.GetFullPath(target, directory);
        if (!File.Exists(target))
            return new(VerificationOutcome.Error, null, log, $"Built law assembly not found: {target}");
        return new(VerificationOutcome.Passed, target, log, null);
    }
}
