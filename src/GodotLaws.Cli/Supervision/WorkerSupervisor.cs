using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO.Pipes;
using System.Text.Json;
using GodotLaws.Core;

namespace GodotLaws.Cli.Supervision;

public sealed record WorkerSupervisionResult(VerificationReport? Report, long AcknowledgedCases, bool ProcessExited,
    int? ExitCode, string StandardOutput, string StandardError, string? Reason, CoverageInspectionReport? Inspection = null);

public static class WorkerSupervisor
{
    public const int MaxProtocolFrameBytes = 1_048_576;

    public static async Task<WorkerSupervisionResult> RunAsync(ProcessCommand command, WorkerRequest request,
        SupervisionBudget budget, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(budget);
        if (request.CoverageInputs.IsDefault) request = request with { CoverageInputs = [] };
        request.Limits.Validate();
        if (request.ProtocolVersion != WorkerProtocol.Version || string.IsNullOrWhiteSpace(request.RunId) || !Enum.IsDefined(request.Mode))
            throw new ArgumentException("Invalid worker request version or run ID.", nameof(request));
        if (request.Scope.Kind == VerificationScopeKind.Case && string.IsNullOrWhiteSpace(request.Scope.CaseId))
            throw new ArgumentException("Case scope requires a case ID.", nameof(request));

        if (request.Mode == WorkerMode.Inspect && request.Scope.Kind == VerificationScopeKind.Case)
            throw new ArgumentException("Inspection does not accept case scope.", nameof(request));
        var state = new ProtocolState(request);
        using var deadline = budget.Link(cancellationToken);
        if (deadline.IsCancellationRequested)
            return new(request.Mode == WorkerMode.Verify ? state.Partial(VerificationOutcome.Incomplete, "Deadline or cancellation before worker start.") : null,
                0, true, null, "", "", "Deadline or cancellation before worker start.",
                request.Mode == WorkerMode.Inspect ? state.PartialInspection(VerificationOutcome.Incomplete, "Deadline or cancellation before worker start.") : null);

        var pipeName = "godot-laws-" + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
        using var pipeConnectCancellation = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        System.Diagnostics.Process? process = null;
        using var drainCancel = new CancellationTokenSource();
        Task<string>? stdout = null;
        Task<string>? stderr = null;
        var cleanupClock = new System.Diagnostics.Stopwatch();
        Task? connection = null;
        VerificationOutcome? overrideOutcome = null;
        string? reason = null;
        try
        {
            process = ProcessSupport.Start(command, pipeName);
            stdout = ProcessSupport.Drain(process.StandardOutput.BaseStream, drainCancel.Token);
            stderr = ProcessSupport.Drain(process.StandardError.BaseStream, drainCancel.Token);
            connection = pipe.WaitForConnectionAsync(pipeConnectCancellation.Token);
            var prematureExit = process.WaitForExitAsync(deadline.Token);
            if (await Task.WhenAny(connection, prematureExit) == prematureExit && !connection.IsCompleted)
            {
                try { await connection.WaitAsync(TimeSpan.FromMilliseconds(250)); }
                catch (TimeoutException)
                {
                    throw new InvalidDataException($"Worker exited with code {process.ExitCode} before connecting to protocol.");
                }
            }
            await connection;
            await WriteFrame(pipe, request, deadline.Token);
            while (true)
            {
                var envelope = await ReadFrame(pipe, deadline.Token);
                if (envelope is null)
                {
                    if (!state.Finished) throw new InvalidDataException("Worker closed protocol before finished.");
                    break;
                }
                state.Accept(envelope);
            }
            await prematureExit;
            if (process.ExitCode != 0) throw new InvalidDataException($"Worker exited with code {process.ExitCode}.");
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested)
        {
            overrideOutcome = VerificationOutcome.Incomplete;
            reason = cancellationToken.IsCancellationRequested ? "Worker cancelled." : "Worker deadline expired.";
        }
        catch (Exception ex)
        {
            overrideOutcome = VerificationOutcome.Error;
            reason = "Worker infrastructure or protocol error: " + ex.Message;
        }
        finally
        {
            cleanupClock.Start();
            pipeConnectCancellation.Cancel();
            pipe.Dispose();
            if (connection is not null)
            {
                try { await connection.WaitAsync(TimeSpan.FromTicks(budget.CleanupGracePeriod.Ticks / 4)); }
                catch (OperationCanceledException) { }
                catch (ObjectDisposedException) { }
                catch (IOException) { }
                catch (TimeoutException)
                {
                    overrideOutcome = VerificationOutcome.Error;
                    reason = "Pipe connection did not stop within cleanup grace period.";
                }
            }
            if (process is not null && (!process.HasExited || overrideOutcome is not null) &&
                !await ProcessSupport.Stop(process, TimeSpan.FromTicks(budget.CleanupGracePeriod.Ticks * 3 / 4)))
            {
                overrideOutcome = VerificationOutcome.Error;
                reason = "Worker did not exit within cleanup grace period.";
            }
        }

        string outText = "", errText = "";
        if (stdout is not null && stderr is not null)
        {
            var drainBudget = budget.CleanupGracePeriod - cleanupClock.Elapsed;
            if (drainBudget < TimeSpan.Zero) drainBudget = TimeSpan.Zero;
            try { (outText, errText) = await ProcessSupport.EndDrains(stdout, stderr, drainCancel,
                process!.StandardOutput.BaseStream, process.StandardError.BaseStream, drainBudget); }
            catch (TimeoutException) { reason ??= "Console drain exceeded cleanup grace period."; overrideOutcome = VerificationOutcome.Error; }
        }
        var report = request.Mode == WorkerMode.Verify
            ? overrideOutcome is null ? state.FinalReport! : state.Partial(overrideOutcome.Value, reason!) : null;
        var inspection = request.Mode == WorkerMode.Inspect
            ? overrideOutcome is null ? state.FinalInspection! : state.PartialInspection(overrideOutcome.Value, reason!) : null;
        var result = new WorkerSupervisionResult(report, state.AcknowledgedCases,
            process?.HasExited ?? true, process is { HasExited: true } ? process.ExitCode : null, outText, errText, reason, inspection);
        process?.Dispose();
        return result;
    }

    private static async Task WriteFrame<T>(Stream stream, T value, CancellationToken token)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        if (bytes.Length > MaxProtocolFrameBytes) throw new InvalidDataException("Worker request frame too large.");
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, bytes.Length);
        await stream.WriteAsync(header, token);
        await stream.WriteAsync(bytes, token);
        await stream.FlushAsync(token);
    }

    private static async Task<WorkerEnvelope?> ReadFrame(Stream stream, CancellationToken token)
    {
        var header = new byte[4];
        var read = await stream.ReadAsync(header, token);
        if (read == 0) return null;
        await stream.ReadExactlyAsync(header.AsMemory(read), token);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 1 or > MaxProtocolFrameBytes) throw new InvalidDataException("Invalid protocol frame length.");
        var bytes = new byte[length];
        await stream.ReadExactlyAsync(bytes, token);
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 64 });
        var envelope = JsonSerializer.Deserialize<WorkerEnvelope>(bytes, new JsonSerializerOptions { MaxDepth = 64 })
            ?? throw new InvalidDataException("Null protocol envelope.");
        if (envelope.Message is WorkerInspectionFinished inspection)
            ValidateInspectionWire(document.RootElement, inspection.Report);
        return envelope;
    }

    private static void ValidateInspectionWire(JsonElement envelope, CoverageInspectionReport report)
    {
        // Validate the original frame before reserialization can restore omitted or forged
        // getter-only fields (LawsExecuted / ExceedsTotalCases) or discard unknown fields.
        RequireWireShape<WorkerEnvelope>(envelope);
        var message = envelope.GetProperty("Message");
        RequireWireShape<WorkerInspectionFinished>(message, "kind");
        var root = message.GetProperty("Report");
        RequireWireShape<CoverageInspectionReport>(root);
        RequireWireShape<VerificationScope>(root.GetProperty("Scope"));
        RequireWireShape<VerificationLimits>(root.GetProperty("Limits"));
        foreach (var law in root.GetProperty("Laws").EnumerateArray())
        {
            RequireWireShape<LawCoveragePlan>(law);
            foreach (var domain in law.GetProperty("Domains").EnumerateArray())
                RequireWireShape<DomainCardinality>(domain);
        }
        foreach (var diagnostic in root.GetProperty("Diagnostics").EnumerateArray())
            RequireWireShape<Diagnostic>(diagnostic);
        if (root.GetProperty("LawsExecuted").ValueKind != JsonValueKind.False ||
            root.GetProperty("ExceedsTotalCases").GetBoolean() != report.ExceedsTotalCases)
            throw new InvalidDataException("Inspection wire flags disagree with the report.");
    }

    private static void RequireWireShape<T>(JsonElement value, params string[] extra)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Expected inspection wire object.");
        var expected = typeof(T).GetProperties().Select(p => p.Name).Concat(extra).ToHashSet(StringComparer.Ordinal);
        var actual = value.EnumerateObject().Select(p => p.Name).ToArray();
        if (actual.Length != expected.Count || !expected.SetEquals(actual))
            throw new InvalidDataException("Missing, duplicated, or unknown inspection wire fields.");
    }

    private sealed class ProtocolState(WorkerRequest request)
    {
        private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
        private readonly Stopwatch _duration = Stopwatch.StartNew();
        private long _nextSequence;
        private long _acknowledged;
        private ImmutableArray<string> _lawIds;
        private readonly Dictionary<string, long> _counts = new(StringComparer.Ordinal);
        private readonly Dictionary<string, LawResult> _completed = new(StringComparer.Ordinal);
        private readonly List<Diagnostic> _diagnostics = new();
        private bool _ready;
        public bool Finished { get; private set; }
        public VerificationReport? FinalReport { get; private set; }
        public CoverageInspectionReport? FinalInspection { get; private set; }
        public long AcknowledgedCases => _acknowledged;

        public void Accept(WorkerEnvelope envelope)
        {
            if (Finished) throw new InvalidDataException("Message after finished.");
            if (envelope.ProtocolVersion != WorkerProtocol.Version || envelope.RunId != request.RunId || envelope.Sequence != _nextSequence++)
                throw new InvalidDataException("Protocol version, run ID, or sequence mismatch.");
            if (request.Mode == WorkerMode.Inspect && envelope.Message is not (WorkerDiagnostic or WorkerInspectionFinished))
                throw new InvalidDataException("Inspection cannot emit verification progress or completion.");
            if (request.Mode == WorkerMode.Verify && envelope.Message is WorkerInspectionFinished)
                throw new InvalidDataException("Verification cannot emit inspection completion.");
            switch (envelope.Message)
            {
                case WorkerReady ready:
                    if (_ready || ready.LawIds.IsDefaultOrEmpty || ready.LawIds.Any(string.IsNullOrWhiteSpace) ||
                        ready.LawIds.Distinct(StringComparer.Ordinal).Count() != ready.LawIds.Length ||
                        !ready.LawIds.SequenceEqual(ready.LawIds.Order(StringComparer.Ordinal)))
                        throw new InvalidDataException("Invalid ready message or law IDs.");
                    ValidateSelection(ready.LawIds);
                    _ready = true;
                    _lawIds = ready.LawIds;
                    foreach (var id in _lawIds) _counts.Add(id, 0);
                    break;
                case CaseCompleted progress:
                    if (!_ready || !_counts.TryGetValue(progress.LawId, out var count) || _completed.ContainsKey(progress.LawId) ||
                        _acknowledged >= request.Limits.TotalCases || count >= request.Limits.CasesPerLaw ||
                        progress.CheckedCases != count + 1)
                        throw new InvalidDataException("Invalid case progress count or law ID.");
                    _counts[progress.LawId] = progress.CheckedCases;
                    _acknowledged++;
                    break;
                case LawCompleted law:
                    if (!_ready || law.Result is null || !_counts.TryGetValue(law.Result.LawId, out var checkedCases) ||
                        _completed.ContainsKey(law.Result.LawId) || law.Result.Coverage is null ||
                        law.Result.Coverage.CheckedCases != checkedCases || !ValidCoverage(law.Result.Coverage) ||
                        law.Result.Coverage.FullSuiteExhausted ||
                        (law.Result.Outcome == VerificationOutcome.Passed &&
                         (checkedCases == 0 || !law.Result.Coverage.SelectedScopeExhausted)) ||
                        !Enum.IsDefined(law.Result.Outcome))
                        throw new InvalidDataException("Invalid law completion.");
                    _completed.Add(law.Result.LawId, law.Result);
                    break;
                case WorkerDiagnostic diagnostic:
                    if (diagnostic.Diagnostic is null || string.IsNullOrWhiteSpace(diagnostic.Diagnostic.Code) ||
                        string.IsNullOrWhiteSpace(diagnostic.Diagnostic.Message) || !Enum.IsDefined(diagnostic.Diagnostic.Severity))
                        throw new InvalidDataException("Invalid diagnostic.");
                    _diagnostics.Add(diagnostic.Diagnostic);
                    break;
                case WorkerInspectionFinished inspection:
                    ValidateInspection(inspection.Report);
                    FinalInspection = inspection.Report;
                    Finished = true;
                    break;
                case WorkerFinished finished:
                    ValidateFinal(finished.Report);
                    FinalReport = finished.Report;
                    Finished = true;
                    break;
                default: throw new InvalidDataException("Unknown or null protocol message.");
            }
        }

        private void ValidateInspection(CoverageInspectionReport? report)
        {
            if (report is null || report.Limits != request.Limits || report.Scope is null ||
                report.Scope.Kind != request.Scope.Kind || report.Scope.CaseId is not null)
                throw new InvalidDataException("Inspection report does not match request.");
            // Reuse the strict public DTO boundary to validate cardinalities, counts and status.
            _ = InspectionRenderer.FromJson(InspectionRenderer.ToJson(report));
            if (!report.Diagnostics.Take(_diagnostics.Count).SequenceEqual(_diagnostics))
                throw new InvalidDataException("Inspection dropped or changed acknowledged diagnostics.");
            if (report.Status == InspectionStatus.Ready)
                ValidateSelection(report.Laws.Select(law => law.LawId).ToImmutableArray());
            else if (!report.Scope.SelectedIdentifiers.SequenceEqual(request.Scope.SelectedIdentifiers))
                throw new InvalidDataException("Failed inspection changed requested selectors.");
        }

        public CoverageInspectionReport PartialInspection(VerificationOutcome outcome, string reason)
        {
            var error = outcome == VerificationOutcome.Error || _diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);
            return new(1, "coverageInspection", error ? InspectionStatus.Error : InspectionStatus.Incomplete,
                request.Scope, null, [], null, request.Limits,
                _diagnostics.Append(new Diagnostic("SUPERVISION", reason,
                    error ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning)).ToImmutableArray());
        }

        private void ValidateSelection(ImmutableArray<string> lawIds)
        {
            if (request.Scope.Kind == VerificationScopeKind.Case)
            {
                if (lawIds.Length != 1) throw new InvalidDataException("Case replay must resolve one law.");
                return;
            }
            if (request.Scope.Kind != VerificationScopeKind.Laws) return;
            var selectors = request.Scope.SelectedIdentifiers;
            if (selectors.IsDefaultOrEmpty || selectors.Any(string.IsNullOrWhiteSpace))
                throw new InvalidDataException("Focused request has no valid selector.");
            var matched = new HashSet<string>(StringComparer.Ordinal);
            foreach (var selector in selectors)
            {
                var exact = lawIds.Where(id => id == selector).ToArray();
                var candidates = exact.Length != 0 ? exact : lawIds.Where(id => ShortMethodName(id) == selector).ToArray();
                if (candidates.Length != 1 || !matched.Add(candidates[0]))
                    throw new InvalidDataException("Focused selector did not resolve to exactly one law.");
            }
            if (matched.Count != lawIds.Length)
                throw new InvalidDataException("Ready contains laws outside the focused request.");
        }

        private static string? ShortMethodName(string identifier)
        {
            var parenthesis = identifier.IndexOf('(');
            if (parenthesis < 1) return null;
            var dot = identifier.LastIndexOf('.', parenthesis - 1);
            return dot < 0 ? null : identifier[(dot + 1)..parenthesis];
        }

        private void ValidateFinal(VerificationReport? report)
        {
            if (report is null || report.SchemaVersion != WorkerProtocol.ReportSchemaVersion ||
                report.Scope is null || report.Scope.Kind != request.Scope.Kind ||
                report.Scope.CaseId != request.Scope.CaseId ||
                report.Scope.SelectedIdentifiers.IsDefault ||
                (_ready && !report.Scope.SelectedIdentifiers.SequenceEqual(_lawIds)) ||
                report.Laws.IsDefault || report.Diagnostics.IsDefault ||
                report.Coverage is null || !ValidCoverage(report.Coverage) || report.Coverage.CheckedCases != AcknowledgedCases ||
                (request.Scope.Kind != VerificationScopeKind.Suite && report.Coverage.FullSuiteExhausted) ||
                !Enum.IsDefined(report.Outcome))
                throw new InvalidDataException("Invalid final report header or coverage.");
            if (!report.Diagnostics.Take(_diagnostics.Count).SequenceEqual(_diagnostics))
                throw new InvalidDataException("Final report dropped or changed acknowledged diagnostics.");
            if (report.Outcome == VerificationOutcome.Passed && report.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                throw new InvalidDataException("Passed report contains an error diagnostic.");
            if (!_ready)
            {
                if (report.Outcome is not (VerificationOutcome.Error or VerificationOutcome.Incomplete) || report.Laws.Length != 0 ||
                    report.Coverage.SelectedScopeExhausted || report.Coverage.FullSuiteExhausted)
                    throw new InvalidDataException("Final report before ready must be an error or incomplete setup.");
                if (report.Outcome == VerificationOutcome.Incomplete && report.Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error))
                    throw new InvalidDataException("Incomplete setup report contains an error diagnostic.");
                return;
            }
            if (report.Laws.Length != _lawIds.Length || _completed.Count != _lawIds.Length ||
                !report.Laws.Select(l => l.LawId).SequenceEqual(_lawIds))
                throw new InvalidDataException("Final report omits or reorders laws.");
            foreach (var law in report.Laws)
                if (!_completed.TryGetValue(law.LawId, out var completed) ||
                    law.Outcome != completed.Outcome || law.Coverage != completed.Coverage)
                    throw new InvalidDataException("Final report disagrees with law completion.");
            if (report.Coverage.CheckedCases != AcknowledgedCases ||
                report.Coverage.RequiredCases != SumRequired(report.Laws) ||
                report.Coverage.SelectedScopeExhausted != report.Laws.All(l => l.Coverage.SelectedScopeExhausted) ||
                (report.Coverage.FullSuiteExhausted && !report.Coverage.SelectedScopeExhausted))
                throw new InvalidDataException("Final aggregate coverage disagrees with laws.");
            var diagnosticOutcomes = report.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(_ => VerificationOutcome.Error);
            if (report.Outcome != OutcomeRules.Aggregate(report.Laws.Select(l => l.Outcome).Concat(diagnosticOutcomes)))
                throw new InvalidDataException("Final report outcome disagrees with laws.");
        }

        private static long? SumRequired(ImmutableArray<LawResult> laws)
        {
            long total = 0;
            foreach (var law in laws)
            {
                if (law.Coverage.RequiredCases is not { } required || total > long.MaxValue - required)
                    return null;
                total += required;
            }
            return total;
        }

        private static bool ValidCoverage(Coverage coverage) => coverage.CheckedCases >= 0 &&
            (coverage.RequiredCases is null || coverage.RequiredCases >= coverage.CheckedCases) &&
            (!coverage.SelectedScopeExhausted || coverage.RequiredCases == coverage.CheckedCases);

        public VerificationReport Partial(VerificationOutcome interruption, string reason)
        {
            var laws = ImmutableArray.CreateBuilder<LawResult>();
            if (_ready)
                foreach (var id in _lawIds)
                {
                    if (_completed.TryGetValue(id, out var complete)) laws.Add(complete);
                    else laws.Add(new LawResult(id, id, VerificationOutcome.Incomplete,
                        new Coverage(_counts[id], null, false, false), ImmutableArray<Diagnostic>.Empty));
                }
            var diagnostics = _diagnostics.Append(new Diagnostic("SUPERVISION", reason,
                interruption == VerificationOutcome.Error ? DiagnosticSeverity.Error : DiagnosticSeverity.Warning)).ToImmutableArray();
            var diagnosticOutcomes = _diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(_ => VerificationOutcome.Error);
            var outcome = OutcomeRules.Aggregate(laws.Select(l => l.Outcome).Append(interruption).Concat(diagnosticOutcomes));
            var retainedLaws = laws.ToImmutable();
            var scope = new VerificationScope(request.Scope.Kind,
                _ready ? _lawIds : request.Scope.SelectedIdentifiers, request.Scope.CaseId);
            return new VerificationReport(WorkerProtocol.ReportSchemaVersion, WorkerProtocol.ToolVersion, scope, outcome,
                _startedAt, _duration.Elapsed, null, ImmutableArray<AssemblyIdentity>.Empty, null,
                retainedLaws, new Coverage(AcknowledgedCases, SumRequired(retainedLaws), false, false), diagnostics);
        }
    }
}
