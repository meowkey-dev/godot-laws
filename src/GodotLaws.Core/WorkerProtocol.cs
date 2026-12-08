using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace GodotLaws.Core;

/// <summary>Versioned message schema. The CLI supervision layer owns transport and process lifecycle.</summary>
public static class WorkerProtocol
{
    public const string ToolVersion = "0.1.0-preview.1";
    public const int Version = 1;
    public const int ReportSchemaVersion = 1;
    public const int CaseAddressVersion = 1;
}

public enum WorkerMode { Verify, Inspect }

public sealed record WorkerRequest(
    int ProtocolVersion,
    string RunId,
    string LawAssemblyPath,
    VerificationScope Scope,
    VerificationLimits Limits,
    ImmutableArray<CoverageInput> CoverageInputs = default,
    WorkerMode Mode = WorkerMode.Verify);

public sealed record WorkerEnvelope(
    int ProtocolVersion,
    string RunId,
    long Sequence,
    WorkerMessage Message);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(WorkerReady), "ready")]
[JsonDerivedType(typeof(CaseCompleted), "caseCompleted")]
[JsonDerivedType(typeof(LawCompleted), "lawCompleted")]
[JsonDerivedType(typeof(WorkerDiagnostic), "diagnostic")]
[JsonDerivedType(typeof(WorkerFinished), "finished")]
[JsonDerivedType(typeof(WorkerInspectionFinished), "inspectionFinished")]
public abstract record WorkerMessage;

public sealed record WorkerReady(ImmutableArray<string> LawIds) : WorkerMessage;
public sealed record CaseCompleted(string LawId, long CheckedCases) : WorkerMessage;
public sealed record LawCompleted(LawResult Result) : WorkerMessage;
public sealed record WorkerDiagnostic(Diagnostic Diagnostic) : WorkerMessage;
public sealed record WorkerFinished(VerificationReport Report) : WorkerMessage;

public sealed record WorkerInspectionFinished(CoverageInspectionReport Report) : WorkerMessage;
