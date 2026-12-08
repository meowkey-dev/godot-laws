using System.Collections.Immutable;
using System.Diagnostics;
using GodotLaws.Cli.Configuration;
using GodotLaws.Cli.Initialization;
using GodotLaws.Cli.Supervision;
using GodotLaws.Core;

namespace GodotLaws.Cli;

public static class CliApplication
{
    public static int Run(string[] args, TextWriter output, TextWriter error) =>
        RunAsync(args, output, error).GetAwaiter().GetResult();

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error,
        CancellationToken cancellationToken = default)
    {
        var started = DateTimeOffset.UtcNow;
        var timer = Stopwatch.StartNew();
        var formatJson = args.Contains("json", StringComparer.Ordinal);
        var scope = new VerificationScope(VerificationScopeKind.Suite, []);
        var inspecting = args.Length > 0 && args[0] == "inspect";
        var limits = CliConfigurationLoader.DefaultLimits;
        try
        {
            if (args.Length > 0 && args[0] is "init" or "update")
            {
                var updating = args[0] == "update";
                var projectDirectory = Directory.GetCurrentDirectory();
                var template = "neutral";
                var seen = new HashSet<string>(StringComparer.Ordinal);
                for (var i = 1; i < args.Length; i++)
                {
                    var option = args[i];
                    if (!seen.Add(option) || option is not ("--project-dir" or "--template") ||
                        (updating && option == "--template") || i + 1 >= args.Length ||
                        string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        await error.WriteLineAsync("Usage: godot-laws init [--project-dir PATH] [--template neutral|combat] | update [--project-dir PATH]");
                        return 2;
                    }
                    var value = args[++i];
                    if (option == "--project-dir") projectDirectory = value;
                    else template = value;
                }
                if (template is not ("neutral" or "combat"))
                {
                    await error.WriteLineAsync("Unknown template; expected neutral or combat.");
                    return 2;
                }
                var result = updating ? ProjectInitializer.Update(projectDirectory) : ProjectInitializer.Initialize(projectDirectory, template);
                foreach (var message in result.Messages) await output.WriteLineAsync(message);
                foreach (var conflict in result.Conflicts) await error.WriteLineAsync((updating ? "Update" : "Init") + " conflict: " + conflict);
                return result.Success ? 0 : 2;
            }
            if (args is ["--help"] or ["-h"] or ["verify", "--help"] or ["inspect", "--help"])
            {
                output.WriteLine("Usage: godot-laws init [--project-dir PATH] [--template neutral|combat] | update [--project-dir PATH] | verify [--config PATH] [--law SELECTOR | --case ID] [--format json] [--require-full-suite] | inspect [--config PATH] [--law SELECTOR] [--format json]");
                return 0;
            }
            var invocation = Parse(args);
            formatJson = invocation.Json;
            scope = invocation.Scope;
            var configuration = CliConfigurationLoader.Load(invocation.ConfigPath);
            limits = configuration.Limits;
            var budget = new SupervisionBudget(configuration.Limits.WallClockDuration, configuration.Limits.CleanupGracePeriod);
            var build = await CliBuild.RunAsync(configuration, budget, cancellationToken);
            if (build.Log.Length != 0) await error.WriteAsync(build.Log);
            if (build.Outcome != VerificationOutcome.Passed)
                return inspecting
                    ? EmitInspection(InspectionProblem(build.Outcome, scope, limits, build.Reason ?? "Build failed."), formatJson, output)
                    : Emit(Problem(build.Outcome, scope, build.Reason ?? "Build failed.", started, timer.Elapsed), formatJson, output);

            var request = new WorkerRequest(WorkerProtocol.Version, Guid.NewGuid().ToString("N"), build.TargetPath!,
                scope, configuration.Limits, configuration.CoverageInputs, inspecting ? WorkerMode.Inspect : WorkerMode.Verify);
            var dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
            var worker = await WorkerSupervisor.RunAsync(new(dotnet, [typeof(CliApplication).Assembly.Location, "--worker"]),
                request, budget, cancellationToken);
            if (worker.StandardOutput.Length != 0) await error.WriteAsync(worker.StandardOutput);
            if (worker.StandardError.Length != 0) await error.WriteAsync(worker.StandardError);
            if (inspecting)
                return EmitInspection(worker.Inspection ?? throw new InvalidDataException("Worker omitted inspection result."), formatJson, output);
            var report = Contextualize(worker.Report ?? throw new InvalidDataException("Worker omitted verification result."), configuration.ConfigPath) with
            {
                StartedAt = started,
                Duration = timer.Elapsed
            };
            return Emit(report, formatJson, output);
        }
        catch (Exception ex)
        {
            return inspecting
                ? EmitInspection(InspectionProblem(VerificationOutcome.Error, scope, limits, ex.Message), formatJson, output)
                : Emit(Problem(VerificationOutcome.Error, scope, ex.Message, started, timer.Elapsed), formatJson, output);
        }
    }

    private sealed record Invocation(string ConfigPath, VerificationScope Scope, bool Json);

    private static Invocation Parse(string[] args)
    {
        if (args.Length == 0 || args[0] is not ("verify" or "inspect"))
            throw new ConfigurationException("Expected 'verify' or 'inspect'. Use --help for usage.");
        var inspecting = args[0] == "inspect";
        var config = "godot-laws.json";
        string? law = null, caseId = null;
        var json = false;
        var requireFullSuite = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 1; i < args.Length; i++)
        {
            var option = args[i];
            if (!seen.Add(option) && option is "--config" or "--law" or "--case" or "--format" or "--require-full-suite")
                throw new ConfigurationException($"Duplicate option {option}.");
            switch (option)
            {
                case "--config": config = TakeValue(args, ref i, option); break;
                case "--law": law = TakeValue(args, ref i, option); break;
                case "--case":
                    if (inspecting) throw new ConfigurationException("inspect does not accept --case.");
                    caseId = TakeValue(args, ref i, option); break;
                case "--format":
                    var format = TakeValue(args, ref i, option);
                    if (format != "json") throw new ConfigurationException("Only --format json is supported.");
                    json = true;
                    break;
                case "--require-full-suite":
                    if (inspecting) throw new ConfigurationException("inspect does not accept --require-full-suite.");
                    requireFullSuite = true; break;
                default: throw new ConfigurationException($"Unknown option {option}.");
            }
        }
        if (law is not null && caseId is not null)
            throw new ConfigurationException("--law and --case are mutually exclusive.");
        if (requireFullSuite && (law is not null || caseId is not null))
            throw new ConfigurationException("--require-full-suite rejects focused selectors.");
        var scope = law is not null ? new VerificationScope(VerificationScopeKind.Laws, [law])
            : caseId is not null ? new VerificationScope(VerificationScopeKind.Case, [], caseId)
            : new VerificationScope(VerificationScopeKind.Suite, []);
        return new(config, scope, json);
    }

    private static CoverageInspectionReport InspectionProblem(VerificationOutcome outcome, VerificationScope scope,
        VerificationLimits limits, string message) => new(1, "coverageInspection",
            outcome == VerificationOutcome.Incomplete ? InspectionStatus.Incomplete : InspectionStatus.Error,
            scope, null, [], null, limits,
            [new Diagnostic("CLI", message, outcome == VerificationOutcome.Incomplete ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error)]);

    private static int EmitInspection(CoverageInspectionReport report, bool json, TextWriter output)
    {
        output.WriteLine(json ? InspectionRenderer.ToJson(report) : InspectionRenderer.ToHuman(report));
        return report.Status switch { InspectionStatus.Ready => 0, InspectionStatus.Incomplete => 3, _ => 2 };
    }

    private static string TakeValue(string[] args, ref int index, string option)
    {
        if (++index >= args.Length || args[index].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(args[index]))
            throw new ConfigurationException($"Missing value for {option}.");
        return args[index];
    }

    private static VerificationReport Problem(VerificationOutcome outcome, VerificationScope scope,
        string message, DateTimeOffset started, TimeSpan elapsed) =>
        new(WorkerProtocol.ReportSchemaVersion, WorkerProtocol.ToolVersion, scope, outcome, started, elapsed,
            null, ImmutableArray<AssemblyIdentity>.Empty, null, ImmutableArray<LawResult>.Empty,
            new Coverage(0, null, false, false), [new Diagnostic("CLI", message,
                outcome == VerificationOutcome.Incomplete ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error)]);

    private static int Emit(VerificationReport report, bool json, TextWriter output)
    {
        output.WriteLine(json ? ReportRenderer.ToJson(report) : ReportRenderer.ToHuman(report));
        return OutcomeRules.ExitCode(report.Outcome);
    }

    private static VerificationReport Contextualize(VerificationReport report, string configPath)
    {
        var laws = report.Laws.Select(law =>
        {
            if (law.Counterexample?.StableCaseId is not { } id) return law;
            var command = "dotnet " + Quote(typeof(CliApplication).Assembly.Location) + " verify --config " +
                Quote(configPath) + " --case " + Quote(id);
            return law with { Counterexample = law.Counterexample with { ReproductionCommand = command } };
        }).ToImmutableArray();
        return report with { Laws = laws };
    }

    private static string Quote(string value) => OperatingSystem.IsWindows()
        ? "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'"
        : "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
