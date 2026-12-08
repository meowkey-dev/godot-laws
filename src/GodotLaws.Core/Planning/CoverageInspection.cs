using System.Collections.Immutable;

namespace GodotLaws.Core;

public enum InspectionStatus
{
    Ready, Error, Incomplete
}
public sealed record DomainCardinality(string Name, int Count);
public sealed record LawCoveragePlan(string LawId, string Name, DiscoveredLawKind Kind,
    ImmutableArray<DomainCardinality> Domains, int? DeclaredTraceDepth, int? EffectiveTraceDepth,
    long? RequiredCases, long? DepthLimitedCases, bool ExceedsCasesPerLaw);
public sealed record CoverageInspectionReport(int SchemaVersion, string Kind, InspectionStatus Status,
    VerificationScope Scope, string? CoverageFingerprint, ImmutableArray<LawCoveragePlan> Laws,
    long? RequiredCases, VerificationLimits Limits, ImmutableArray<Diagnostic> Diagnostics)
{
    public bool LawsExecuted => false;
    public bool ExceedsTotalCases => Status == InspectionStatus.Ready && (RequiredCases is null || RequiredCases > Limits.TotalCases);
}
