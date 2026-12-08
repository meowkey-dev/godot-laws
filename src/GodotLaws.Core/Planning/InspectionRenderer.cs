using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GodotLaws.Core;

/// <summary>A separate wire contract: ready describes planning, never a successful verification.</summary>
public static class InspectionRenderer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public static string ToJson(CoverageInspectionReport report)
    {
        Validate(report);
        return JsonSerializer.Serialize(report, Options);
    }

    public static CoverageInspectionReport FromJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        RequireShape<CoverageInspectionReport>(root);
        RequireShape<VerificationScope>(root.GetProperty("scope"));
        RequireShape<VerificationLimits>(root.GetProperty("limits"));
        foreach (var law in Array(root.GetProperty("laws")))
        {
            RequireShape<LawCoveragePlan>(law);
            foreach (var domain in Array(law.GetProperty("domains")))
                RequireShape<DomainCardinality>(domain);
        }
        foreach (var diagnostic in Array(root.GetProperty("diagnostics")))
            RequireShape<Diagnostic>(diagnostic);
        var report = JsonSerializer.Deserialize<CoverageInspectionReport>(json, Options) ?? throw Bad("Missing report.");
        Validate(report);
        if (root.GetProperty("lawsExecuted").ValueKind != JsonValueKind.False ||
            root.GetProperty("exceedsTotalCases").ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            root.GetProperty("exceedsTotalCases").GetBoolean() != report.ExceedsTotalCases)
            throw Bad("Inspection booleans disagree with planned coverage.");
        return report;
    }

    public static string ToHuman(CoverageInspectionReport report)
    {
        Validate(report);
        var text = new StringBuilder($"Coverage inspection: {report.Status.ToString().ToLowerInvariant()}. No laws executed.\n");
        text.AppendLine($"Required cases: {Count(report.RequiredCases)}; total budget: {report.Limits.TotalCases}; per-law budget: {report.Limits.CasesPerLaw}; trace cap: {report.Limits.TraceDepth}.");
        foreach (var law in report.Laws)
        {
            text.AppendLine($"{law.LawId}: required {Count(law.RequiredCases)}, depth-limited {Count(law.DepthLimitedCases)}.");
            text.AppendLine("  Domains: " + (law.Domains.IsEmpty ? "none (one finite case)" : string.Join(", ", law.Domains.Select(d => $"{d.Name}={d.Count}"))));
            if (law.Kind == DiscoveredLawKind.Trace)
                text.AppendLine($"  Trace depth: declared {law.DeclaredTraceDepth}, effective {law.EffectiveTraceDepth} (includes depth zero).");
        }
        foreach (var diagnostic in report.Diagnostics)
            text.AppendLine($"{diagnostic.Severity}: {diagnostic.Code}: {diagnostic.Message}");
        text.AppendLine("Declared case accounting only; not reachable-state coverage, a runtime estimate, or proof of game correctness.");
        return text.ToString();
    }

    private static string Count(long? value) => value?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown";

    private static void Validate(CoverageInspectionReport report)
    {
        if (report is null || report.SchemaVersion != 1 || report.Kind != "coverageInspection" ||
            !Enum.IsDefined(report.Status) || report.Limits is null || report.Scope is null ||
            report.Scope.Kind is not (VerificationScopeKind.Suite or VerificationScopeKind.Laws) ||
            report.Scope.CaseId is not null || report.Scope.SelectedIdentifiers.IsDefault ||
            report.Scope.SelectedIdentifiers.Any(string.IsNullOrWhiteSpace) ||
            report.Laws.IsDefault || report.Diagnostics.IsDefault)
            throw Bad("Malformed inspection report.");
        try
        {
            report.Limits.Validate();
        }
        catch (ArgumentException error) { throw new JsonException("Invalid inspection limits.", error); }
        if (report.Diagnostics.Any(d => d is null || string.IsNullOrWhiteSpace(d.Code) ||
            string.IsNullOrWhiteSpace(d.Message) || !Enum.IsDefined(d.Severity)))
            throw Bad("Malformed inspection diagnostics.");
        if (report.CoverageFingerprint is not null && !ValidHash(report.CoverageFingerprint))
            throw Bad("Malformed coverage fingerprint.");
        if (report.Status != InspectionStatus.Ready)
        {
            if (!report.Laws.IsEmpty || report.RequiredCases is not null || report.Diagnostics.IsEmpty ||
                report.Status == InspectionStatus.Error && !report.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) ||
                report.Status == InspectionStatus.Incomplete && report.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                throw Bad("Failed setup cannot report completed coverage plans.");
            return;
        }
        if (!ValidHash(report.CoverageFingerprint) || report.Laws.IsEmpty ||
            report.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
            throw Bad("Ready requires valid completed setup.");
        var ids = report.Laws.Select(l => l?.LawId).ToArray();
        if (ids.Any(string.IsNullOrWhiteSpace) || !ids.SequenceEqual(ids.OrderBy(id => id, StringComparer.Ordinal)) ||
            ids.Distinct(StringComparer.Ordinal).Count() != ids.Length ||
            !report.Scope.SelectedIdentifiers.SequenceEqual(ids.Select(id => id!)) || report.Scope.Kind == VerificationScopeKind.Laws && ids.Length != 1)
            throw Bad("Inspection selection and law identities disagree.");
        foreach (var law in report.Laws)
        {
            if (string.IsNullOrWhiteSpace(law.Name) || !Enum.IsDefined(law.Kind) || law.Domains.IsDefault ||
                law.Domains.Any(d => d is null || string.IsNullOrWhiteSpace(d.Name) || d.Count <= 0 || d.Count > report.Limits.ValuesPerDomain) ||
                law.Domains.Select(d => d.Name).Distinct(StringComparer.Ordinal).Count() != law.Domains.Length)
                throw Bad("Invalid law/domain plan.");
            if (law.Kind == DiscoveredLawKind.Trace)
            {
                if (law.Domains.Length != 2 || law.DeclaredTraceDepth is null or < 0 ||
                    law.EffectiveTraceDepth != Math.Min(law.DeclaredTraceDepth.Value, report.Limits.TraceDepth))
                    throw Bad("Invalid trace depth plan.");
            }
            else if (law.DeclaredTraceDepth is not null || law.EffectiveTraceDepth is not null)
                throw Bad("Finite law cannot have trace depth.");
            if (law.RequiredCases != CoverageCounting.Count(law.Kind, law.Domains, law.DeclaredTraceDepth) ||
                law.DepthLimitedCases != CoverageCounting.Count(law.Kind, law.Domains, law.EffectiveTraceDepth) ||
                law.ExceedsCasesPerLaw != (law.RequiredCases is null || law.RequiredCases > report.Limits.CasesPerLaw))
                throw Bad("Law cardinalities, counts, or budget flags disagree.");
            if (law.RequiredCases is null)
                RequireWarning(report, "CountOverflow", law.LawId);
            if (law.ExceedsCasesPerLaw)
                RequireWarning(report, "CasesPerLawLimit", law.LawId);
            if (law.EffectiveTraceDepth < law.DeclaredTraceDepth)
                RequireWarning(report, "TraceDepthLimit", law.LawId);
        }
        foreach (var diagnostic in report.Diagnostics)
        {
            var law = report.Laws.FirstOrDefault(l => l.LawId == diagnostic.LawId);
            bool supported = diagnostic.Code switch
            {
                "CountOverflow" => diagnostic.LawId is null
                    ? report.RequiredCases is null && report.Laws.All(l => l.RequiredCases is not null)
                    : law is not null && law.RequiredCases is null,
                "CasesPerLawLimit" => law?.ExceedsCasesPerLaw == true,
                "TraceDepthLimit" => law is not null && law.EffectiveTraceDepth < law.DeclaredTraceDepth,
                "TotalCasesLimit" => diagnostic.LawId is null && report.ExceedsTotalCases,
                _ => true
            };
            if (!supported) throw Bad("Inspection warning contradicts the coverage plan.");
        }
        if (report.RequiredCases != CoverageCounting.Sum(report.Laws.Select(l => l.RequiredCases)))
            throw Bad("Aggregate count disagrees with law plans.");
        if (report.ExceedsTotalCases)
            RequireWarning(report, "TotalCasesLimit", null);
        if (report.RequiredCases is null && report.Laws.All(l => l.RequiredCases is not null))
            RequireWarning(report, "CountOverflow", null);
    }

    private static void RequireWarning(CoverageInspectionReport report, string code, string? lawId)
    {
        if (!report.Diagnostics.Any(d => d.Code == code && d.LawId == lawId && d.Severity == DiagnosticSeverity.Warning))
            throw Bad("Missing limit/overflow warning.");
    }

    private static IEnumerable<JsonElement> Array(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Array)
            throw Bad("Expected array.");
        return element.EnumerateArray();
    }

    private static void RequireShape<T>(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw Bad("Expected object.");
        var expected = typeof(T).GetProperties().Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).ToHashSet(StringComparer.Ordinal);
        var actual = element.EnumerateObject().Select(p => p.Name).ToArray();
        if (actual.Length != expected.Count || !expected.SetEquals(actual))
            throw Bad("Missing, duplicated, or unknown inspection fields.");
    }

    private static bool ValidHash(string? value) => value is { Length: 64 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static JsonException Bad(string message) => new(message);
}
