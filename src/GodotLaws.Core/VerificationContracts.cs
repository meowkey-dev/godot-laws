using System.Collections.Immutable;

namespace GodotLaws.Core;

public enum VerificationOutcome { Passed, Failed, Incomplete, Error }
public enum VerificationScopeKind { Suite, Laws, Case }
public enum DiagnosticSeverity { Information, Warning, Error }

public sealed record VerificationScope(
    VerificationScopeKind Kind,
    ImmutableArray<string> SelectedIdentifiers,
    string? CaseId = null);

/// <summary>Coverage is independent of outcome: a failure need not exhaust its scope.</summary>
public sealed record Coverage(
    long CheckedCases,
    long? RequiredCases,
    bool SelectedScopeExhausted,
    bool FullSuiteExhausted);

public sealed record Diagnostic(
    string Code,
    string Message,
    DiagnosticSeverity Severity = DiagnosticSeverity.Error,
    string? LawId = null);

public sealed record SourceLocation(string File, int Line, int? Column = null);
public sealed record ValueSnapshot(string TypeName, string Display, bool Truncated = false);
public sealed record ParameterSnapshot(string Name, ValueSnapshot Value);
public sealed record ExceptionSnapshot(string TypeName, string Message, string? StackTrace = null);

/// <summary>Indices refer to validated canonical domains, never formatted display strings.</summary>
public sealed record CaseAddress(
    int Version,
    string LawId,
    string? CoverageFingerprint,
    ImmutableArray<int> ParameterIndices,
    ImmutableArray<int> ActionIndices);

public sealed record Counterexample(
    CaseAddress Address,
    string? StableCaseId,
    string? ReproductionCommand,
    ImmutableArray<ParameterSnapshot> Parameters,
    ImmutableArray<ValueSnapshot> Actions,
    ExceptionSnapshot? Exception = null,
    bool DisplayTruncated = false);

public sealed record LawResult(
    string LawId,
    string DisplayName,
    VerificationOutcome Outcome,
    Coverage Coverage,
    ImmutableArray<Diagnostic> Diagnostics,
    Counterexample? Counterexample = null,
    SourceLocation? Source = null,
    int? DeclaredTraceDepth = null,
    int? ExecutionTraceDepthLimit = null);

public sealed record AssemblyIdentity(string Name, string Sha256);

/// <summary>A protected, normalized relative input path and its content hash.</summary>
public sealed record CoverageInput(string Path, string Sha256);

public sealed record ReplayContext(
    ImmutableArray<CoverageInput> ProtectedInputs,
    AssemblyIdentity? LawAssembly = null,
    ImmutableArray<AssemblyIdentity> GameDependencies = default);

/// <summary>Null identities/fingerprint are permitted when startup fails before loading.</summary>
public sealed record VerificationReport(
    int SchemaVersion,
    string ToolVersion,
    VerificationScope Scope,
    VerificationOutcome Outcome,
    DateTimeOffset StartedAt,
    TimeSpan Duration,
    AssemblyIdentity? LawAssembly,
    ImmutableArray<AssemblyIdentity> GameDependencies,
    string? CoverageFingerprint,
    ImmutableArray<LawResult> Laws,
    Coverage Coverage,
    ImmutableArray<Diagnostic> Diagnostics);

/// <summary>Explicit in-process budgets. The CLI supplies defaults and merges configuration overrides.</summary>
public sealed record VerificationLimits(
    long TotalCases,
    long CasesPerLaw,
    int TraceDepth,
    TimeSpan WallClockDuration,
    TimeSpan CleanupGracePeriod,
    int ValuesPerDomain,
    int FormattedCounterexampleCharacters,
    int ObjectGraphDepth,
    int CollectionElements,
    int CanonicalValueCharacters)
{
    public void Validate()
    {
        if (TotalCases <= 0 || CasesPerLaw <= 0 || TraceDepth < 0 ||
            WallClockDuration <= TimeSpan.Zero || CleanupGracePeriod <= TimeSpan.Zero ||
            ValuesPerDomain <= 0 || FormattedCounterexampleCharacters <= 0 ||
            ObjectGraphDepth <= 0 || CollectionElements <= 0 || CanonicalValueCharacters <= 0)
            throw new ArgumentOutOfRangeException(nameof(VerificationLimits),
                "Case, time, domain, and value limits must be positive; trace depth may be zero.");
    }
}

public sealed record VerificationConfiguration(
    string LawProject,
    string BuildConfiguration,
    VerificationLimits Limits);

public static class OutcomeRules
{
    // Explicit ranks keep wire enum numbering independent of precedence.
    public static VerificationOutcome Aggregate(IEnumerable<VerificationOutcome> outcomes)
    {
        var result = VerificationOutcome.Passed;
        var any = false;
        foreach (var outcome in outcomes)
        {
            any = true;
            if (Rank(outcome) > Rank(result)) result = outcome;
        }
        return any ? result : VerificationOutcome.Error;
    }

    public static int ExitCode(VerificationOutcome outcome) => outcome switch
    {
        VerificationOutcome.Passed => 0,
        VerificationOutcome.Failed => 1,
        VerificationOutcome.Error => 2,
        VerificationOutcome.Incomplete => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome))
    };

    private static int Rank(VerificationOutcome outcome) => outcome switch
    {
        VerificationOutcome.Passed => 0,
        VerificationOutcome.Incomplete => 1,
        VerificationOutcome.Failed => 2,
        VerificationOutcome.Error => 3,
        _ => throw new ArgumentOutOfRangeException(nameof(outcome))
    };
}
