using System.Collections.Immutable;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using GodotLaws.Core;

var mode = args[0];
if (mode == "buildHang") { await Task.Delay(Timeout.InfiniteTimeSpan); return; }
if (mode == "buildOk") { Console.WriteLine("build ok"); return; }
if (mode == "crashBeforeConnect") Environment.Exit(17);
var pipeName = Environment.GetEnvironmentVariable("GODOT_LAWS_PROTOCOL_PIPE")!;
using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
await pipe.ConnectAsync(5000);
var request = await Read<WorkerRequest>();
var sequence = 0L;
var runId = request.RunId;
if (mode.StartsWith("inspect", StringComparison.Ordinal))
{
    var plan = new LawCoveragePlan("Fixture.Laws.Check(System.Boolean)", "Check", DiscoveredLawKind.Finite,
        [new DomainCardinality("value", 2)], null, null, 2, 2, false);
    var inspection = new CoverageInspectionReport(1, "coverageInspection", InspectionStatus.Ready,
        new(request.Scope.Kind, [plan.LawId]), new string('a', 64), [plan], 2, request.Limits, []);
    Console.WriteLine("inspection stdout noise");
    Console.Error.WriteLine("inspection stderr noise");
    if (mode == "inspectProgress") { await Send(new CaseCompleted(plan.LawId, 1)); return; }
    if (mode == "inspectLawCompleted") { await Send(new LawCompleted(new(plan.LawId, "Check", VerificationOutcome.Passed, new(2,2,true,false), []))); return; }
    if (mode == "inspectBadCount") inspection = inspection with { RequiredCases = 3 };
    if (mode == "inspectBadLimits") inspection = inspection with { Limits = request.Limits with { TotalCases = 999 } };
    if (mode == "inspectBadScope") inspection = inspection with { Scope = new(VerificationScopeKind.Case, [plan.LawId], "token") };
    if (mode == "inspectBadStatus") inspection = inspection with { Status = (InspectionStatus)99 };
    if (mode == "inspectDroppedDiagnostic") await Send(new WorkerDiagnostic(new("ERROR", "acknowledged error")));
    await Send(new WorkerInspectionFinished(inspection));
    if (mode == "inspectAfterFinished") await Task.Delay(Timeout.InfiniteTimeSpan);
    if (mode == "inspectAfterEof") { pipe.Dispose(); await Task.Delay(Timeout.InfiniteTimeSpan); }
    if (mode == "inspectCrashAfterFinished") Environment.Exit(17);
    if (mode == "inspectExtraMessage") await Send(new WorkerDiagnostic(new("EXTRA", "after finished")));
    return;
}

if (mode is "kernel" or "kernel-setup-limit")
{
    var selector = request.Scope.Kind == VerificationScopeKind.Laws && request.Scope.SelectedIdentifiers.Length == 1
        ? request.Scope.SelectedIdentifiers[0] : null;
    _ = LawExecutor.Run(mode == "kernel" ? [typeof(KernelLaws)] : [typeof(KernelLimitLaws)],
        request.Limits, selector, progress: message => Send(message).GetAwaiter().GetResult());
    return;
}

if (mode == "setup") await Task.Delay(Timeout.InfiniteTimeSpan);
if (mode == "crash") Environment.Exit(13);
if (mode == "oversizeFrame")
{
    var oversized = new byte[4];
    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(oversized, 1_048_577);
    await pipe.WriteAsync(oversized);
    return;
}
if (mode == "setupIncomplete")
{
    var incomplete = new VerificationReport(WorkerProtocol.ReportSchemaVersion, "fixture", request.Scope,
        VerificationOutcome.Incomplete, DateTimeOffset.UtcNow, TimeSpan.Zero, null, ImmutableArray<AssemblyIdentity>.Empty,
        null, ImmutableArray<LawResult>.Empty, new Coverage(0, null, false, false), ImmutableArray<Diagnostic>.Empty);
    await Send(new WorkerFinished(incomplete));
    return;
}
if (mode == "badRunId") runId = "wrong";
if (mode == "badSequence") sequence = 1;
var focusedA = request.Scope.Kind == VerificationScopeKind.Case && mode == "afterFinished" ||
    request.Scope.Kind == VerificationScopeKind.Laws &&
    request.Scope.SelectedIdentifiers.SequenceEqual(["law.a"]) && mode != "wrongSelection";
var selectedLawIds = focusedA ? ImmutableArray.Create("law.a") : ImmutableArray.Create("law.a", "law.b");

await Send(new WorkerReady(selectedLawIds), mode == "badVersion" ? 999 : WorkerProtocol.Version);
if (mode == "badVersion" || mode == "badSequence" || mode == "badRunId") return;
Console.WriteLine("stdout noise");
Console.Error.WriteLine("stderr noise");
if (mode == "noisy")
{
    Console.Write(new string('o', 200_000));
    Console.Error.Write(new string('e', 200_000));
}

await Send(new CaseCompleted("law.a", 1));
await Send(new CaseCompleted("law.a", mode == "badCount" ? 3 : 2));
if (mode == "badCount") return;
if (mode is "droppedErrorDiagnostic" or "diagnosticErrorThenHang")
{
    await Send(new WorkerDiagnostic(new Diagnostic("FixtureError", "acknowledged worker error")));
    if (mode == "diagnosticErrorThenHang") await Task.Delay(Timeout.InfiniteTimeSpan);
}
if (mode is "failedThenHang" or "errorThenHang")
{
    var outcome = mode == "failedThenHang" ? VerificationOutcome.Failed : VerificationOutcome.Error;
    await Send(new LawCompleted(new LawResult("law.a", "A", outcome,
        new Coverage(2, 3, false, false), ImmutableArray<Diagnostic>.Empty)));
    await Task.Delay(Timeout.InfiniteTimeSpan);
}
if (mode == "child")
{
    var marker = args[1];
    using var child = Process.Start(new ProcessStartInfo("dotnet")
    {
        ArgumentList = { Environment.GetCommandLineArgs()[0], "buildHang" },
        UseShellExecute = false
    })!;
    await File.WriteAllTextAsync(marker, child.Id.ToString());
    await Task.Delay(Timeout.InfiniteTimeSpan);
}
if (mode == "execution" || mode == "formatting") await Task.Delay(Timeout.InfiniteTimeSpan);

var coverageA = new Coverage(2, 2, true, false);
var coverageB = new Coverage(1, 1, true, false);
var lawA = new LawResult("law.a", "A", VerificationOutcome.Passed, coverageA, ImmutableArray<Diagnostic>.Empty);
var lawB = new LawResult("law.b", "B", VerificationOutcome.Passed, coverageB, ImmutableArray<Diagnostic>.Empty);
if (mode == "badPassedCoverage") lawA = lawA with { Coverage = new Coverage(2, 3, false, false) };
await Send(new LawCompleted(lawA));
if (!focusedA)
{
    await Send(new CaseCompleted("law.b", 1));
    await Send(new LawCompleted(lawB));
}
var resolvedScope = new VerificationScope(request.Scope.Kind, selectedLawIds, request.Scope.CaseId);
var report = new VerificationReport(WorkerProtocol.ReportSchemaVersion, "fixture", resolvedScope,
    VerificationOutcome.Passed, DateTimeOffset.UtcNow, TimeSpan.Zero, null, ImmutableArray<AssemblyIdentity>.Empty,
    null, focusedA ? ImmutableArray.Create(lawA) : ImmutableArray.Create(lawA, lawB),
    new Coverage(focusedA ? 2 : 3, focusedA ? 2 : 3, true, request.Scope.Kind == VerificationScopeKind.Suite), ImmutableArray<Diagnostic>.Empty);
if (mode == "badFinal") report = report with { Coverage = new Coverage(99, 99, true, true) };
if (mode == "badAggregateCoverage") report = report with { Coverage = new Coverage(3, 4, false, false) };
if (mode == "badFullSuiteFocused") report = report with { Coverage = report.Coverage with { FullSuiteExhausted = true } };
await Send(new WorkerFinished(report));
if (mode == "afterFinished") await Task.Delay(Timeout.InfiniteTimeSpan);

async Task<T> Read<T>()
{
    var lengthBytes = new byte[4];
    await pipe.ReadExactlyAsync(lengthBytes);
    var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(lengthBytes);
    if (length < 1 || length > 1024 * 1024) throw new InvalidDataException();
    var bytes = new byte[length];
    await pipe.ReadExactlyAsync(bytes);
    return JsonSerializer.Deserialize<T>(bytes)!;
}

async Task Send(WorkerMessage message, int version = WorkerProtocol.Version)
{
    var bytes = JsonSerializer.SerializeToUtf8Bytes(new WorkerEnvelope(version, runId, sequence++, message));
    if (message is WorkerInspectionFinished && mode is "inspectForgedExecuted" or "inspectForgedExceeds" or "inspectMissingExecuted" or "inspectMissingCount" or "inspectMissingStatus" or "inspectUnknownField" or "inspectDuplicateField")
    {
        var document = System.Text.Json.Nodes.JsonNode.Parse(bytes)!;
        var payload = document["Message"]!["Report"]!.AsObject();
        if (mode == "inspectForgedExecuted") payload["LawsExecuted"] = true;
        if (mode == "inspectForgedExceeds") payload["ExceedsTotalCases"] = true;
        if (mode == "inspectMissingExecuted") payload.Remove("LawsExecuted");
        if (mode == "inspectMissingCount") payload.Remove("RequiredCases");
        if (mode == "inspectMissingStatus") payload.Remove("Status");
        if (mode == "inspectUnknownField") payload["Unrecognized"] = 123;
        bytes = JsonSerializer.SerializeToUtf8Bytes(document);
        if (mode == "inspectDuplicateField")
            bytes = System.Text.Encoding.UTF8.GetBytes(System.Text.Encoding.UTF8.GetString(bytes).Replace("\"LawsExecuted\":false", "\"LawsExecuted\":false,\"LawsExecuted\":false", StringComparison.Ordinal));
    }
    var length = new byte[4];
    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(length, bytes.Length);
    await pipe.WriteAsync(length);
    await pipe.WriteAsync(bytes);
    await pipe.FlushAsync();
}

public static class KernelLaws
{
    [Law("A fails")]
    public static bool A_Fails(bool value) => value;

    [Law("B passes")]
    public static bool B_Passes(bool value) => true;
}

public static class KernelLimitLaws
{
    [Law("Domain exceeds setup limit")]
    public static bool DomainLimit([IntRange(0, 100)] int value) => true;
}
