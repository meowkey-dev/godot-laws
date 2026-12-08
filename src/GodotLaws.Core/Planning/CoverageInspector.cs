using System.Collections.Immutable;
using System.Diagnostics;

namespace GodotLaws.Core;

/// <summary>Plans declared coverage without invoking law methods. Domain providers remain trusted user code.</summary>
public static class CoverageInspector
{
    public static CoverageInspectionReport Inspect(IEnumerable<Type> types, VerificationLimits limits,
        string? selector = null, CancellationToken cancellationToken = default, ReplayContext? replayContext = null)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        var timer = Stopwatch.StartNew();
        var diagnostics = new List<Diagnostic>();
        var plans = new List<LawCoveragePlan>();
        string? fingerprint = null;
        var scope = new VerificationScope(selector is null ? VerificationScopeKind.Suite : VerificationScopeKind.Laws, selector is null ? [] : [selector]);
        CoverageInspectionReport Finish(InspectionStatus status) => new(1, "coverageInspection", status,
            status == InspectionStatus.Ready ? scope : scope with
            {
                SelectedIdentifiers = selector is null ? [] : [selector]
            }, fingerprint,
            plans.ToImmutableArray(), status == InspectionStatus.Ready ? CoverageCounting.Sum(plans.Select(p => p.RequiredCases)) : null, limits, diagnostics.ToImmutableArray());
        bool Interrupted() => cancellationToken.IsCancellationRequested || timer.Elapsed >= limits.WallClockDuration;
        if (Interrupted())
        {
            diagnostics.Add(new("SetupInterrupted", "Inspection interrupted before discovery.", DiagnosticSeverity.Warning));
            return Finish(InspectionStatus.Incomplete);
        }
        DiscoveryResult discovery;
        try
        {
            discovery = LawDiscovery.Discover(types);
        }
        catch (Exception error)
        {
            diagnostics.Add(new("DiscoveryError", error.Message));
            return Finish(InspectionStatus.Error);
        }
        if (!discovery.IsValid)
        {
            diagnostics.AddRange(discovery.Diagnostics.Select(d => new Diagnostic(d.Code, d.Message, LawId: d.Identifier)));
            return Finish(InspectionStatus.Error);
        }
        var domains = new Dictionary<string, ParameterDomain[]>(StringComparer.Ordinal);
        var options = new DomainOptions(limits.ValuesPerDomain, limits.ObjectGraphDepth, limits.CanonicalValueCharacters, limits.CollectionElements);
        var status = InspectionStatus.Ready;
        foreach (var law in discovery.Laws)
        {
            if (Interrupted())
            {
                diagnostics.Add(new("SetupInterrupted", "Domain inspection interrupted.", DiagnosticSeverity.Warning));
                if (status != InspectionStatus.Error)
                    status = InspectionStatus.Incomplete;
                break;
            }
            try
            {
                domains.Add(law.Identifier, law.Parameters.Select(p => DomainResolver.Resolve(p.Parameter, law.Kind == DiscoveredLawKind.Trace && p.Parameter.Position == 1, options)).ToArray());
            }
            catch (DomainException error)
            {
                bool invalid = error.Kind == DomainErrorKind.Invalid;
                if (invalid || status != InspectionStatus.Error)
                    status = invalid ? InspectionStatus.Error : InspectionStatus.Incomplete;
                diagnostics.Add(new("Domain" + error.Kind, error.Message, invalid ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning, law.Identifier));
            }
        }
        // The final provider may exhaust a cooperative deadline too.
        if (Interrupted() && status != InspectionStatus.Error)
        {
            diagnostics.Add(new("SetupInterrupted", "Inspection setup deadline/cancellation reached.", DiagnosticSeverity.Warning));
            status = InspectionStatus.Incomplete;
        }
        if (status != InspectionStatus.Ready)
            return Finish(status);
        try
        {
            fingerprint = CoverageFingerprint.Create(discovery.Laws, domains, replayContext);
        }
        catch (ArgumentException error)
        {
            diagnostics.Add(new("CoverageInputs", error.Message));
            return Finish(InspectionStatus.Error);
        }
        if (Interrupted())
        {
            diagnostics.Add(new("SetupInterrupted", "Fingerprint inspection interrupted.", DiagnosticSeverity.Warning));
            return Finish(InspectionStatus.Incomplete);
        }
        var selection = discovery.Select(selector);
        if (!selection.IsValid)
        {
            diagnostics.AddRange(selection.Diagnostics.Select(d => new Diagnostic(d.Code, d.Message, LawId: d.Identifier)));
            return Finish(InspectionStatus.Error);
        }
        scope = scope with
        {
            SelectedIdentifiers = selection.Laws.Select(l => l.Identifier).ToImmutableArray()
        };
        foreach (var law in selection.Laws)
        {
            var cardinalities = law.Parameters.Select((p, i) => new DomainCardinality(p.Parameter.Name ?? $"arg{i}", domains[law.Identifier][i].Values.Count)).ToImmutableArray();
            int? effective = law.Kind == DiscoveredLawKind.Trace ? Math.Min(law.MaxDepth!.Value, limits.TraceDepth) : null;
            var required = CoverageCounting.Count(law.Kind, cardinalities, law.MaxDepth);
            var limited = CoverageCounting.Count(law.Kind, cardinalities, effective);
            bool exceeds = required is null || required > limits.CasesPerLaw;
            plans.Add(new(law.Identifier, law.Name, law.Kind, cardinalities, law.MaxDepth, effective, required, limited, exceeds));
            if (required is null)
                diagnostics.Add(new("CountOverflow", "Declared case count exceeds signed 64-bit range.", DiagnosticSeverity.Warning, law.Identifier));
            if (exceeds)
                diagnostics.Add(new("CasesPerLawLimit", "Declared coverage exceeds the per-law case budget.", DiagnosticSeverity.Warning, law.Identifier));
            if (effective < law.MaxDepth)
                diagnostics.Add(new("TraceDepthLimit", "Configured trace depth is below the declared maximum.", DiagnosticSeverity.Warning, law.Identifier));
        }
        var total = CoverageCounting.Sum(plans.Select(p => p.RequiredCases));
        if (total is null && plans.All(p => p.RequiredCases is not null))
            diagnostics.Add(new("CountOverflow", "Aggregate case count exceeds signed 64-bit range.", DiagnosticSeverity.Warning));
        if (total is null || total > limits.TotalCases)
            diagnostics.Add(new("TotalCasesLimit", "Declared coverage exceeds the total case budget.", DiagnosticSeverity.Warning));
        if (Interrupted())
        {
            plans.Clear();
            diagnostics.Add(new("SetupInterrupted", "Inspection planning interrupted.", DiagnosticSeverity.Warning));
            return Finish(InspectionStatus.Incomplete);
        }
        return Finish(InspectionStatus.Ready);
    }
}
internal static class CoverageCounting
{
    internal static long? Count(DiscoveredLawKind kind, IReadOnlyList<DomainCardinality> domains, int? depth)
    {
        if (kind == DiscoveredLawKind.Finite)
        {
            long? count = 1;
            foreach (var domain in domains)
                count = Multiply(count, domain.Count);
            return count;
        }
        int states = domains[0].Count, actions = domains[1].Count, max = depth!.Value;
        if (actions == 1)
            return Multiply(states, (long)max + 1);
        long? total = 0, width = 1;
        // At least two actions: signed-64-bit overflow stops this loop within 64 iterations.
        for (int i = 0; ; i++)
        {
            total = Add(total, Multiply(width, states));
            if (total is null || i == max)
                return total;
            width = Multiply(width, actions);
        }
    }
    internal static long? Sum(IEnumerable<long?> values)
    {
        long? total = 0;
        foreach (var value in values)
            total = Add(total, value);
        return total;
    }
    private static long? Add(long? a, long? b) => a is null || b is null || a > long.MaxValue - b ? null : a + b;
    private static long? Multiply(long? a, long b) => a is null || a > long.MaxValue / b ? null : a * b;
}
