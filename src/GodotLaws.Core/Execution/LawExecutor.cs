using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;

namespace GodotLaws.Core;

/// <summary>Synchronous trusted execution; a supervisor is responsible for hard termination.</summary>
public static class LawExecutor
{
    public static VerificationReport Run(IEnumerable<Type> types, VerificationLimits limits,
        string? selector = null, Action<WorkerMessage>? progress = null,
        CancellationToken cancellationToken = default, ReplayContext? replayContext = null,
        string? caseId = null)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(limits);
        limits.Validate();
        var started = DateTimeOffset.UtcNow;
        var timer = Stopwatch.StartNew();
        var scopeKind = caseId is not null ? VerificationScopeKind.Case :
            selector is null ? VerificationScopeKind.Suite : VerificationScopeKind.Laws;
        var selectedIds = ImmutableArray<string>.Empty;
        var results = new List<LawResult>();
        var diagnostics = new List<Diagnostic>();
        long checkedTotal = 0;
        long? requiredTotal = null;
        string? fingerprint = null;

        VerificationReport Finish(VerificationOutcome outcome)
        {
            var exhausted = results.Count > 0 && results.All(result => result.Coverage.SelectedScopeExhausted) &&
                requiredTotal is { } required && checkedTotal == required &&
                diagnostics.All(d => d.Severity != DiagnosticSeverity.Error);
            var report = new VerificationReport(WorkerProtocol.ReportSchemaVersion, WorkerProtocol.ToolVersion,
                new(scopeKind, selectedIds, caseId), outcome, started, timer.Elapsed,
                replayContext?.LawAssembly,
                replayContext?.GameDependencies.IsDefault == false ? replayContext.GameDependencies : [], fingerprint,
                results.ToImmutableArray(),
                new(checkedTotal, requiredTotal, exhausted, scopeKind == VerificationScopeKind.Suite && exhausted),
                diagnostics.ToImmutableArray());
            progress?.Invoke(new WorkerFinished(report));
            return report;
        }

        if (selector is not null && caseId is not null)
        {
            diagnostics.Add(new("ConflictingSelectors", "Law and case selectors are mutually exclusive."));
            progress?.Invoke(new WorkerDiagnostic(diagnostics[0]));
            return Finish(VerificationOutcome.Error);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            diagnostics.Add(new("SetupInterrupted", "Run was cancelled before discovery.", DiagnosticSeverity.Warning));
            progress?.Invoke(new WorkerDiagnostic(diagnostics[0]));
            return Finish(VerificationOutcome.Incomplete);
        }

        DiscoveryResult discovery;
        try { discovery = LawDiscovery.Discover(types); }
        catch (Exception ex)
        {
            diagnostics.Add(new("DiscoveryError", $"Discovery failed: {ex.GetType().FullName}: {ex.Message}"));
            progress?.Invoke(new WorkerDiagnostic(diagnostics[0]));
            return Finish(VerificationOutcome.Error);
        }
        if (!discovery.IsValid)
        {
            diagnostics.AddRange(discovery.Diagnostics.Select(d => new Diagnostic(d.Code, d.Message, LawId: d.Identifier)));
            foreach (var diagnostic in diagnostics) progress?.Invoke(new WorkerDiagnostic(diagnostic));
            return Finish(VerificationOutcome.Error);
        }

        // Full-suite validation happens before selection and before the first invocation.
        var options = new DomainOptions(limits.ValuesPerDomain, limits.ObjectGraphDepth,
            limits.CanonicalValueCharacters, limits.CollectionElements);
        var domains = new Dictionary<string, ParameterDomain[]>(StringComparer.Ordinal);
        var setupOutcome = VerificationOutcome.Passed;
        foreach (var law in discovery.Laws)
        {
            if (cancellationToken.IsCancellationRequested || timer.Elapsed >= limits.WallClockDuration)
            {
                setupOutcome = OutcomeRules.Aggregate([setupOutcome, VerificationOutcome.Incomplete]);
                diagnostics.Add(new("SetupInterrupted", "Domain validation was interrupted.", DiagnosticSeverity.Warning));
                break;
            }
            try
            {
                domains.Add(law.Identifier, law.Parameters.Select(parameter =>
                    DomainResolver.Resolve(parameter.Parameter,
                        law.Kind == DiscoveredLawKind.Trace && parameter.Parameter.Position == 1,
                        options)).ToArray());
            }
            catch (DomainException ex)
            {
                setupOutcome = OutcomeRules.Aggregate([setupOutcome,
                    ex.Kind == DomainErrorKind.Incomplete ? VerificationOutcome.Incomplete : VerificationOutcome.Error]);
                diagnostics.Add(new("Domain" + ex.Kind, ex.Message,
                    ex.Kind == DomainErrorKind.Incomplete ? DiagnosticSeverity.Warning : DiagnosticSeverity.Error,
                    law.Identifier));
            }
        }
        if (setupOutcome != VerificationOutcome.Passed)
        {
            foreach (var diagnostic in diagnostics) progress?.Invoke(new WorkerDiagnostic(diagnostic));
            return Finish(setupOutcome);
        }

        try { fingerprint = CoverageFingerprint.Create(discovery.Laws, domains, replayContext); }
        catch (ArgumentException ex)
        {
            diagnostics.Add(new("CoverageInputs", ex.Message));
            foreach (var diagnostic in diagnostics) progress?.Invoke(new WorkerDiagnostic(diagnostic));
            return Finish(VerificationOutcome.Error);
        }
        CaseAddress? replayAddress = null;
        IReadOnlyList<LawDescriptor> selected;
        if (caseId is not null)
        {
            try
            {
                replayAddress = StableCaseId.Decode(caseId);
                if (!string.Equals(replayAddress.CoverageFingerprint, fingerprint, StringComparison.Ordinal))
                {
                    diagnostics.Add(new("StaleCase", "Case coverage fingerprint differs from the current suite."));
                    progress?.Invoke(new WorkerDiagnostic(diagnostics[^1]));
                    return Finish(VerificationOutcome.Error);
                }
                var law = discovery.Laws.FirstOrDefault(item => item.Identifier == replayAddress.LawId);
                if (law is null || !ValidCaseAddress(replayAddress, law, domains[law.Identifier]))
                    throw new FormatException("Case indices, law, or trace depth are invalid.");
                selected = [law];
            }
            catch (FormatException ex)
            {
                diagnostics.Add(new("InvalidCase", ex.Message));
                progress?.Invoke(new WorkerDiagnostic(diagnostics[^1]));
                return Finish(VerificationOutcome.Error);
            }
        }
        else
        {
            var selection = discovery.Select(selector);
            if (!selection.IsValid)
            {
                diagnostics.AddRange(selection.Diagnostics.Select(d => new Diagnostic(d.Code, d.Message, LawId: d.Identifier)));
                foreach (var diagnostic in diagnostics) progress?.Invoke(new WorkerDiagnostic(diagnostic));
                return Finish(VerificationOutcome.Error);
            }
            selected = selection.Laws;
        }
        selectedIds = selected.Select(law => law.Identifier).ToImmutableArray();
        var requiredByLaw = replayAddress is null
            ? selected.Select(law => RequiredCases(law, domains[law.Identifier])).ToArray()
            : new long?[] { 1 };
        requiredTotal = Sum(requiredByLaw);
        progress?.Invoke(new WorkerReady(selectedIds));

        for (var i = 0; i < selected.Count; i++)
        {
            var law = selected[i];
            var state = new LawState(law, domains[law.Identifier], requiredByLaw[i], limits,
                cancellationToken, timer, checkedTotal, progress, fingerprint!);
            if (replayAddress is not null) RunCase(state, replayAddress);
            else if (law.Kind == DiscoveredLawKind.Finite) RunFinite(state);
            else RunTrace(state);
            checkedTotal += state.Checked;
            var result = state.ToResult();
            results.Add(result);
            progress?.Invoke(new LawCompleted(result));
        }
        return Finish(OutcomeRules.Aggregate(results.Select(result => result.Outcome)));
    }

    private static void RunFinite(LawState state)
    {
        var indices = new int[state.Domains.Length];
        var sizes = state.Domains.Select(domain => domain.Values.Count).ToArray();
        while (true)
        {
            if (!state.CanStart()) return;
            var args = new object[indices.Length];
            for (var i = 0; i < args.Length; i++) args[i] = state.Domains[i].Values[indices[i]];
            if (!state.Invoke(args, indices, [])) return;
            if (!Advance(indices, sizes)) return;
        }
    }

    private static void RunTrace(LawState state)
    {
        var initial = state.Domains[0];
        var actions = state.Domains[1];
        var declared = state.Law.MaxDepth!.Value;
        var effective = Math.Min(declared, state.Limits.TraceDepth);
        var makeTrace = typeof(LawExecutor).GetMethod(nameof(CreateTrace), BindingFlags.Static | BindingFlags.NonPublic)!
            .MakeGenericMethod(actions.ValueType).CreateDelegate<Func<object[], object>>();
        for (var depth = 0; depth <= effective; depth++)
        {
            for (var stateIndex = 0; stateIndex < initial.Values.Count; stateIndex++)
            {
                var indices = new int[depth];
                var sizes = Enumerable.Repeat(actions.Values.Count, depth).ToArray();
                while (true)
                {
                    if (!state.CanStart()) return;
                    var values = new object[depth];
                    for (var i = 0; i < depth; i++) values[i] = actions.Values[indices[i]];
                    object[] args = [initial.Values[stateIndex], makeTrace(values)];
                    if (!state.Invoke(args, [stateIndex], indices)) return;
                    if (!Advance(indices, sizes)) break;
                }
            }
            if (depth == effective) break;
        }
        if (effective < declared)
            state.MarkIncomplete("TraceDepthLimit", $"Execution depth cap {effective} is below declared depth {declared}.");
    }

    private static bool ValidCaseAddress(CaseAddress address, LawDescriptor law, ParameterDomain[] domains)
    {
        if (law.Kind == DiscoveredLawKind.Finite)
            return address.ParameterIndices.Length == domains.Length && address.ActionIndices.IsEmpty &&
                address.ParameterIndices.Where((index, i) => index >= domains[i].Values.Count).Any() == false;
        return address.ParameterIndices.Length == 1 &&
            address.ParameterIndices[0] < domains[0].Values.Count &&
            address.ActionIndices.Length <= law.MaxDepth &&
            address.ActionIndices.All(index => index < domains[1].Values.Count);
    }

    private static void RunCase(LawState state, CaseAddress address)
    {
        if (state.Law.Kind == DiscoveredLawKind.Trace && address.ActionIndices.Length > state.Limits.TraceDepth)
        {
            state.MarkIncomplete("TraceDepthLimit", "The selected case exceeds the execution depth cap.");
            return;
        }
        if (!state.CanStart()) return;
        if (state.Law.Kind == DiscoveredLawKind.Finite)
        {
            var args = address.ParameterIndices.Select((index, i) => state.Domains[i].Values[index]).ToArray();
            state.Invoke(args, address.ParameterIndices.ToArray(), []);
        }
        else
        {
            var actions = state.Domains[1];
            var makeTrace = typeof(LawExecutor).GetMethod(nameof(CreateTrace), BindingFlags.Static | BindingFlags.NonPublic)!
                .MakeGenericMethod(actions.ValueType).CreateDelegate<Func<object[], object>>();
            var values = address.ActionIndices.Select(index => actions.Values[index]).ToArray();
            object[] args = [state.Domains[0].Values[address.ParameterIndices[0]], makeTrace(values)];
            state.Invoke(args, address.ParameterIndices.ToArray(), address.ActionIndices.ToArray());
        }
    }

    private static object CreateTrace<TAction>(object[] values)
    {
        var builder = ImmutableArray.CreateBuilder<TAction>(values.Length);
        foreach (var value in values) builder.Add((TAction)value);
        return builder.MoveToImmutable();
    }

    private static bool Advance(int[] indices, int[] sizes)
    {
        for (var i = indices.Length - 1; i >= 0; i--)
        {
            if (++indices[i] < sizes[i]) return true;
            indices[i] = 0;
        }
        return false;
    }

    private static long? RequiredCases(LawDescriptor law, ParameterDomain[] domains)
    {
        if (law.Kind == DiscoveredLawKind.Finite)
        {
            long? count = 1;
            foreach (var domain in domains) count = Multiply(count, domain.Values.Count);
            return count;
        }
        var states = domains[0].Values.Count;
        var actions = domains[1].Values.Count;
        var depth = law.MaxDepth!.Value;
        if (actions == 1) return Multiply(states, (long)depth + 1);
        long? total = 0, width = 1;
        for (var i = 0; i <= depth; i++)
        {
            total = Add(total, Multiply(width, states));
            if (total is null || i == depth) return total;
            width = Multiply(width, actions);
        }
        return total;
    }

    private static long? Sum(IEnumerable<long?> values)
    {
        long? total = 0;
        foreach (var value in values) total = Add(total, value);
        return total;
    }
    private static long? Add(long? a, long? b) => a is null || b is null || a > long.MaxValue - b ? null : a + b;
    private static long? Multiply(long? a, long b) => a is null || a > long.MaxValue / b ? null : a * b;

    private sealed class LawState(LawDescriptor law, ParameterDomain[] domains, long? required,
        VerificationLimits limits, CancellationToken cancellationToken, Stopwatch timer,
        long precedingCases, Action<WorkerMessage>? progress, string fingerprint)
    {
        private VerificationOutcome _outcome = VerificationOutcome.Passed;
        private readonly List<Diagnostic> _diagnostics = [];
        private Counterexample? _counterexample;
        public LawDescriptor Law => law;
        public ParameterDomain[] Domains => domains;
        public VerificationLimits Limits => limits;
        public long Checked { get; private set; }

        public bool CanStart()
        {
            if (cancellationToken.IsCancellationRequested || timer.Elapsed >= limits.WallClockDuration)
                return MarkIncomplete("Interrupted", "Execution was cancelled or reached its deadline.");
            if (Checked >= limits.CasesPerLaw)
                return MarkIncomplete("CasesPerLawLimit", "Cases per law limit reached.");
            if (precedingCases + Checked >= limits.TotalCases)
                return MarkIncomplete("TotalCasesLimit", "Total case limit reached.");
            return true;
        }

        public bool Invoke(object[] args, int[] parameterIndices, int[] actionIndices)
        {
            bool passed = false;
            Exception? thrown = null;
            try { passed = (bool)law.Method.Invoke(null, args)!; }
            catch (TargetInvocationException ex) { thrown = ex.InnerException ?? ex; }
            catch (Exception ex) { thrown = ex; }
            Checked++;
            progress?.Invoke(new CaseCompleted(law.Identifier, Checked));
            if (passed && thrown is null)
            {
                if (cancellationToken.IsCancellationRequested || timer.Elapsed >= limits.WallClockDuration)
                    return MarkIncomplete("Interrupted", "Execution was cancelled or reached its deadline.");
                return true;
            }

            _outcome = VerificationOutcome.Failed;
            _diagnostics.Add(new("LawFailed", thrown is null ? "returned false" :
                $"threw {thrown.GetType().FullName}", LawId: law.Identifier));
            var remaining = limits.FormattedCounterexampleCharacters;
            var slots = parameterIndices.Length + actionIndices.Length + (thrown is null ? 0 : 1);
            var truncated = false;
            var parameters = ImmutableArray.CreateBuilder<ParameterSnapshot>();
            for (var i = 0; i < parameterIndices.Length; i++)
            {
                var index = parameterIndices[i];
                parameters.Add(new(law.Parameters[i].Parameter.Name ?? $"arg{i}",
                    Snapshot(domains[i].Values[index], domains[i].CanonicalValues[index],
                        ref remaining, ref slots, ref truncated)));
            }
            var actionSnapshots = ImmutableArray.CreateBuilder<ValueSnapshot>();
            foreach (var index in actionIndices)
                actionSnapshots.Add(Snapshot(domains[1].Values[index], domains[1].CanonicalValues[index],
                    ref remaining, ref slots, ref truncated));
            ExceptionSnapshot? exception = null;
            if (thrown is not null)
            {
                var messageBudget = slots == 0 ? 0 : remaining / slots;
                var message = Bound(thrown.Message, messageBudget);
                truncated |= message.Length < thrown.Message.Length;
                remaining -= message.Length;
                exception = new(thrown.GetType().FullName ?? thrown.GetType().Name, message);
            }
            var address = new CaseAddress(WorkerProtocol.CaseAddressVersion, law.Identifier, fingerprint,
                parameterIndices.ToImmutableArray(), actionIndices.ToImmutableArray());
            var stableId = StableCaseId.Encode(address);
            _counterexample = new(address, stableId, $"godot-laws verify --case {stableId}",
                parameters.ToImmutable(), actionSnapshots.ToImmutable(), exception, truncated);
            return false;
        }

        private ValueSnapshot Snapshot(object value, string canonical, ref int remaining,
            ref int slots, ref bool anyTruncated)
        {
            var name = canonical[..canonical.IndexOf(':')];
            var budget = slots == 0 ? 0 : remaining / slots;
            slots--;
            try
            {
                var formatted = DomainValueCodec.Format(value, Math.Max(12, budget),
                    new DomainOptions(limits.ValuesPerDomain, limits.ObjectGraphDepth,
                        limits.CanonicalValueCharacters, limits.CollectionElements));
                var truncated = formatted.EndsWith("…[truncated]", StringComparison.Ordinal) || formatted.Length > budget;
                var display = Bound(formatted, budget);
                remaining -= display.Length;
                anyTruncated |= truncated;
                return new(name, display, truncated);
            }
            catch (Exception)
            {
                var display = Bound("[display unavailable]", budget);
                remaining -= display.Length;
                anyTruncated = true;
                return new(name, display, true);
            }
        }

        private static string Bound(string value, int budget)
        {
            if (value.Length <= budget) return value;
            if (budget == 0) return "";
            const string marker = "…[truncated]";
            var suffix = budget >= marker.Length ? marker : "…";
            return value[..Math.Max(0, budget - suffix.Length)] + suffix;
        }

        public bool MarkIncomplete(string code, string reason)
        {
            if (_outcome == VerificationOutcome.Passed)
            {
                _outcome = VerificationOutcome.Incomplete;
                _diagnostics.Add(new(code, reason, LawId: law.Identifier));
            }
            return false;
        }

        public LawResult ToResult()
        {
            var exhausted = _outcome != VerificationOutcome.Incomplete &&
                required is { } count && Checked == count;
            return new(law.Identifier, law.Name, _outcome,
                new(Checked, required, exhausted, false), _diagnostics.ToImmutableArray(),
                _counterexample, Source: SourceLocator.GetLocation(law.Method), DeclaredTraceDepth: law.MaxDepth,
                ExecutionTraceDepthLimit: law.Kind == DiscoveredLawKind.Trace ? Math.Min(law.MaxDepth!.Value, limits.TraceDepth) : null);
        }
    }
}
