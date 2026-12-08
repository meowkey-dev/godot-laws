using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GodotLaws.Core;

/// <summary>Versioned report serialization and human presentation. Timing is operational metadata.</summary>
public static class ReportRenderer
{
    private static readonly JsonSerializerOptions JsonOptions = CreateOptions();

    public static string ToJson(VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.SchemaVersion != WorkerProtocol.ReportSchemaVersion)
            throw new JsonException("Unsupported report schema version.");
        return JsonSerializer.Serialize(report, JsonOptions);
    }

    public static VerificationReport FromJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new JsonException("Missing report JSON.");
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new JsonException("Report must be an object.");
        Require(root, "schemaVersion", "toolVersion", "scope", "outcome", "startedAt",
            "duration", "lawAssembly", "gameDependencies", "coverageFingerprint", "laws", "coverage", "diagnostics");
        Require(root.GetProperty("scope"), "kind", "selectedIdentifiers", "caseId");
        RequireCoverage(root.GetProperty("coverage"));
        foreach (var assembly in Elements(root.GetProperty("gameDependencies")))
            Require(assembly, "name", "sha256");
        if (root.GetProperty("lawAssembly").ValueKind != JsonValueKind.Null)
            Require(root.GetProperty("lawAssembly"), "name", "sha256");
        foreach (var diagnostic in Elements(root.GetProperty("diagnostics"))) RequireDiagnostic(diagnostic);
        foreach (var law in Elements(root.GetProperty("laws")))
        {
            Require(law, "lawId", "displayName", "outcome", "coverage", "diagnostics",
                "counterexample", "source", "declaredTraceDepth", "executionTraceDepthLimit");
            RequireCoverage(law.GetProperty("coverage"));
            foreach (var diagnostic in Elements(law.GetProperty("diagnostics"))) RequireDiagnostic(diagnostic);
            if (law.GetProperty("source").ValueKind != JsonValueKind.Null)
                Require(law.GetProperty("source"), "file", "line", "column");
            if (law.GetProperty("counterexample").ValueKind == JsonValueKind.Null) continue;
            var example = law.GetProperty("counterexample");
            Require(example, "address", "stableCaseId", "reproductionCommand", "parameters",
                "actions", "exception", "displayTruncated");
            Require(example.GetProperty("address"), "version", "lawId", "coverageFingerprint",
                "parameterIndices", "actionIndices");
            foreach (var parameter in Elements(example.GetProperty("parameters")))
            {
                Require(parameter, "name", "value");
                Require(parameter.GetProperty("value"), "typeName", "display", "truncated");
            }
            foreach (var action in Elements(example.GetProperty("actions")))
                Require(action, "typeName", "display", "truncated");
            if (example.GetProperty("exception").ValueKind != JsonValueKind.Null)
                Require(example.GetProperty("exception"), "typeName", "message", "stackTrace");
        }
        var report = JsonSerializer.Deserialize<VerificationReport>(json, JsonOptions)
            ?? throw new JsonException("Report is null.");
        if (report.SchemaVersion != WorkerProtocol.ReportSchemaVersion || string.IsNullOrWhiteSpace(report.ToolVersion) ||
            report.Scope is null || !Enum.IsDefined(report.Scope.Kind) || report.Scope.SelectedIdentifiers.IsDefault ||
            !Enum.IsDefined(report.Outcome) || report.Coverage is null || report.Laws.IsDefault ||
            report.Diagnostics.IsDefault || report.GameDependencies.IsDefault ||
            report.Laws.Any(law => law is null || law.Coverage is null || !Enum.IsDefined(law.Outcome) ||
                law.Diagnostics.IsDefault || string.IsNullOrWhiteSpace(law.LawId) ||
                law.Outcome == VerificationOutcome.Failed && law.Counterexample is null) ||
            !ValidCoverage(report.Coverage) || report.Laws.Any(law => !ValidCoverage(law.Coverage) ||
                law.Coverage.FullSuiteExhausted) ||
            report.Scope.Kind != VerificationScopeKind.Suite && report.Coverage.FullSuiteExhausted)
            throw new JsonException("Malformed or unsupported report.");
        if (report.Laws.Length == 0)
        {
            if (report.Outcome is VerificationOutcome.Passed or VerificationOutcome.Failed ||
                report.Coverage.CheckedCases != 0 || report.Coverage.SelectedScopeExhausted ||
                report.Coverage.FullSuiteExhausted)
                throw new JsonException("An empty report cannot pass or fail a law.");
        }
        else
        {
            var partial = report.Outcome != VerificationOutcome.Passed &&
                report.Diagnostics.Any(diagnostic => diagnostic.Code == "SUPERVISION") &&
                report.Coverage.RequiredCases is null && !report.Coverage.SelectedScopeExhausted &&
                !report.Coverage.FullSuiteExhausted;
            long checkedCases = 0;
            long? requiredCases = 0;
            foreach (var law in report.Laws)
            {
                if (checkedCases > long.MaxValue - law.Coverage.CheckedCases)
                    throw new JsonException("Checked-case total overflows.");
                checkedCases += law.Coverage.CheckedCases;
                if (law.Outcome == VerificationOutcome.Passed &&
                    (law.Coverage.CheckedCases == 0 || !law.Coverage.SelectedScopeExhausted))
                    throw new JsonException("Passed law did not exhaust its cases.");
                var next = law.Coverage.RequiredCases;
                requiredCases = requiredCases is { } current && next is { } count &&
                    current <= long.MaxValue - count ? current + count : null;
            }
            if (checkedCases != report.Coverage.CheckedCases ||
                !partial && (requiredCases != report.Coverage.RequiredCases ||
                    report.Coverage.SelectedScopeExhausted != report.Laws.All(law => law.Coverage.SelectedScopeExhausted)))
                throw new JsonException("Aggregate coverage does not match law coverage.");
            var expected = OutcomeRules.Aggregate(report.Laws.Select(law => law.Outcome)
                .Concat(partial ? [VerificationOutcome.Incomplete] : []));
            var hasError = report.Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            if (report.Outcome != expected && !(report.Outcome == VerificationOutcome.Error && hasError))
                throw new JsonException("Aggregate outcome does not match law outcomes.");
            if (report.Outcome == VerificationOutcome.Passed && hasError)
                throw new JsonException("Passed report contains an error diagnostic.");
        }
        if (report.Outcome == VerificationOutcome.Passed && !report.Coverage.SelectedScopeExhausted)
            throw new JsonException("Passed report must exhaust its selected scope.");
        return report;
    }

    private static void RequireCoverage(JsonElement element) => Require(element,
        "checkedCases", "requiredCases", "selectedScopeExhausted", "fullSuiteExhausted");

    private static void RequireDiagnostic(JsonElement element) => Require(element,
        "code", "message", "severity", "lawId");

    private static IEnumerable<JsonElement> Elements(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array) throw new JsonException("Expected an array.");
        return element.EnumerateArray();
    }

    private static void Require(JsonElement element, params string[] fields)
    {
        if (element.ValueKind != JsonValueKind.Object) throw new JsonException("Expected an object.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!names.Add(property.Name)) throw new JsonException($"Duplicate field {property.Name}.");
            if (!fields.Contains(property.Name, StringComparer.Ordinal))
                throw new JsonException($"Unknown field {property.Name}.");
        }
        foreach (var name in fields)
            if (!names.Contains(name)) throw new JsonException($"Missing field {name}.");
    }

    private static bool ValidCoverage(Coverage coverage) => coverage.CheckedCases >= 0 &&
        (coverage.RequiredCases is null || coverage.RequiredCases >= coverage.CheckedCases) &&
        (!coverage.SelectedScopeExhausted || coverage.RequiredCases == coverage.CheckedCases) &&
        (!coverage.FullSuiteExhausted || coverage.SelectedScopeExhausted);

    public static string ToHuman(VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var text = new StringBuilder();
        var scope = report.Scope.Kind switch
        {
            VerificationScopeKind.Suite => "Suite",
            VerificationScopeKind.Laws => "Focused laws",
            VerificationScopeKind.Case => "Focused case",
            _ => "Unknown scope"
        };
        text.Append(scope).Append(": ").Append(Status(report.Outcome)).Append(" — ")
            .Append(report.Coverage.CheckedCases).Append(" checked");
        if (report.Coverage.RequiredCases is { } required)
            text.Append(" / ").Append(required).Append(" required");
        text.AppendLine(" cases");
        if (report.CoverageFingerprint is not null)
            text.Append("Coverage fingerprint: ").AppendLine(report.CoverageFingerprint);
        if (report.Scope.CaseId is not null)
            text.Append("Case: ").AppendLine(report.Scope.CaseId);

        foreach (var law in report.Laws)
        {
            text.Append(Status(law.Outcome)).Append(' ').Append(law.DisplayName)
                .Append(" — ").Append(law.Coverage.CheckedCases);
            if (law.Coverage.RequiredCases is { } lawRequired)
                text.Append('/').Append(lawRequired);
            text.AppendLine(" cases");
            if (law.KindIsTrace() && law.DeclaredTraceDepth is { } depth)
                text.Append("  Declared trace depth: ").Append(depth)
                    .Append("; execution cap: ").Append(law.ExecutionTraceDepthLimit).AppendLine();
            if (law.Source is { } source)
                text.Append("  Source: ").Append(source.File).Append(':').Append(source.Line)
                    .Append(source.Column is { } column ? $":{column}" : "").AppendLine();
            foreach (var diagnostic in law.Diagnostics)
                text.Append("  ").Append(diagnostic.Code).Append(": ").AppendLine(OneLine(diagnostic.Message));
            if (law.Counterexample is { } example)
            {
                text.AppendLine("  First counterexample:");
                foreach (var parameter in example.Parameters)
                    text.Append("    ").Append(parameter.Name).Append(": ")
                        .Append(parameter.Value.Display).Append(parameter.Value.Truncated ? " [truncated]" : "").AppendLine();
                for (var i = 0; i < example.Actions.Length; i++)
                    text.Append("    action[").Append(i).Append("]: ").Append(example.Actions[i].Display)
                        .Append(example.Actions[i].Truncated ? " [truncated]" : "").AppendLine();
                if (example.Exception is { } exception)
                    text.Append("    Exception: ").Append(exception.TypeName).Append(": ")
                        .AppendLine(OneLine(exception.Message));
                if (example.DisplayTruncated) text.AppendLine("    Display truncated");
                if (example.StableCaseId is not null)
                    text.Append("    Case ID: ").AppendLine(example.StableCaseId);
                if (example.ReproductionCommand is not null)
                    text.Append("    Reproduce: ").AppendLine(example.ReproductionCommand);
            }
        }
        foreach (var diagnostic in report.Diagnostics)
            text.Append(diagnostic.Severity).Append(' ').Append(diagnostic.Code).Append(": ")
                .AppendLine(OneLine(diagnostic.Message));
        if (report.Scope.Kind == VerificationScopeKind.Suite)
            text.Append("Full suite exhausted: ").AppendLine(report.Coverage.FullSuiteExhausted ? "yes" : "no");
        return text.ToString();
    }

    private static bool KindIsTrace(this LawResult law) => law.DeclaredTraceDepth is not null;
    private static string OneLine(string value) => value.Replace("\r", "\\r", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal);
    private static string Status(VerificationOutcome outcome) => outcome switch
    {
        VerificationOutcome.Passed => "PASS",
        VerificationOutcome.Failed => "FAIL",
        VerificationOutcome.Incomplete => "INCOMPLETE",
        VerificationOutcome.Error => "ERROR",
        _ => "UNKNOWN"
    };

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            WriteIndented = false,
            MaxDepth = 64
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        return options;
    }
}
