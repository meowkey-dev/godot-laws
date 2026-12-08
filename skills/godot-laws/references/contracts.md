# Implementation contracts

These implementation decisions support SPEC.md; they do not replace its product
requirements. APIs are provisional during the preview releases.

## Authoring

The shared namespace is `GodotLaws.Core`. Public, static, synchronous `bool`
methods use `[Law("display name")]` or `[TraceLaw("display name", MaxDepth = N)]`.
Integer domains use inclusive `[IntRange(min, max)]`; custom values use
`[FromDomain(typeof(Provider))]` and `IFiniteDomain<T>.GetValues()`.

Trace methods have an initial-state parameter and `IReadOnlyList<TAction>`.
The action parameter's domain describes elements, not complete lists. Domain
providers may return any finite indexed list, but each value must obey the
immutable data contract. Providers and laws remain trusted, deterministic code.

Canonical encoding supports primitive scalar values, strings, enums, immutable
records with stored public get/init properties, and `ImmutableArray<T>` of
supported values. Computed getters and mutable members are outside the initial
shape. Record inheritance, hidden instance fields, null values/members, default
immutable arrays, and malformed UTF-16 strings are rejected. Floats/doubles are
encoded by their bits and decimals by their stored representation; duplicate
checking uses that exact representation rather than numeric equality.
Immutability remains an authoring obligation: reflection checks do not
prove arbitrary C# pure. The domain module defines exact rejection/limit errors.

## Results and coverage

`VerificationOutcome` is independent of `Coverage`. A failure can leave cases
unchecked; a focused pass can exhaust its selected scope without exhausting the
suite. Unknown required-case totals are nullable, not zero. Startup errors need
neither an assembly identity nor a case. `OutcomeRules` centralizes precedence
and exit codes; an empty aggregate is an error.

Only the aggregate report can set `FullSuiteExhausted`; a per-law result always
leaves it false. After `ready`, report scope identifiers are the resolved,
ordered IDs from that message, including for a suite run. Request identifiers
may instead contain a short selector. Before resolution, a setup failure may
leave report identifiers empty. The supervisor checks scope kind and resolved
report/progress agreement. Focused selections must match the requested signature
ID or resolve a short method name unambiguously, without extra laws. This is
protocol validation of the worker's selection, not a second reflection scan.

The counterexample character limit is shared across value displays and exception
text. `Counterexample.DisplayTruncated` records omissions even when the remaining
budget cannot fit a marker; individual value snapshots also mark truncation.

`CaseAddress` stores the law ID, coverage fingerprint, and domain/action indices.
Formatting is for display only. Counterexamples include stable replay identifiers
and reproduction commands; startup failures may lack case data. Trace law results retain both
declared depth and the execution depth cap. Reports separately identify executed assemblies. Timing
fields are operational metadata and are excluded from semantic snapshots.

`VerificationLimits` validates explicit positive budgets (trace depth may be
zero). The CLI supplies measured sample defaults and accepts partial config
overrides; the in-process API requires explicit limits. Domain-specific
options are mapped from these shared limits by the executor.

## Execution kernel

`LawExecutor.Run(types, limits, selector, progress, cancellationToken)` discovers
and validates the full supplied type set before invoking any law. A selector
narrows execution, not validation. Cartesian cases and trace sequences stream
in deterministic order; case-count estimates become unknown (`null`) if they
exceed `long.MaxValue`. A finite budget still stops such a search normally.

The kernel calls the optional synchronous `Action<WorkerMessage>` callback for
validated setup, completed cases/laws, diagnostics, and the final report.
Cancellation and elapsed-time checks are cooperative around work; an in-process
call cannot interrupt a hung law or provider. Production verification must use
the supervisor. `Trace.Apply` folds immutable actions through a reducer returning
`TransitionResult<TState,TEvent>` and returns the final state. Event-sensitive
laws inspect transition results explicitly.

## Worker protocol v1

T02 defines DTOs; T07 implements transport and lifecycle, and T10 connects them
to public CLI verification. Tests already exercise real kernel messages through
a fixture worker. A supervisor sends one `WorkerRequest` per worker run.
Every envelope includes protocol version, run ID, and a sequence starting at zero
and increasing by one. Unsupported versions, wrong run IDs, out-of-order
sequences, unknown message kinds, or invalid payloads are infrastructure errors.

A worker emits these message kinds:

- `ready`: emitted after discovery and domain validation; contains ordered law IDs.
- `caseCompleted`: cumulative checked-case count for one law, emitted only after
  an invocation returns or throws. Counts must increase by one for that law.
- `lawCompleted`: the outcome, coverage, and any counterexample for a law.
- `diagnostic`: setup/execution diagnostics; it may precede `ready` on setup errors.
  Error-severity messages preclude a later pass and must be retained in the final
  report. Setup limits/cancellation use warning severity and incomplete outcome.
- `finished`: final report, emitted at most once. Setup errors or setup limits/
  cancellation may finish without `ready`, with error or incomplete status;
  successful execution requires `ready` first. No messages follow it.

The supervisor accepts only consistent progress and retains acknowledged cases
when a worker is terminated. A process that exits before `finished` unexpectedly
is an error. Cancellation/deadline termination is incomplete unless an earlier
error/failure takes precedence. The dedicated channel must remain separate from
law stdout/stderr. Deadlines and process cleanup are supervisor responsibilities;
these DTOs do not themselves enforce them.

System.Text.Json polymorphic message discriminators define the internal protocol.
Public JSON uses `ReportRenderer`, camelCase names, string enum values, and
schema version 1; raw DTO serialization is not the public report format.

## Process supervision

`WorkerSupervisor.RunAsync` accepts a `ProcessCommand`, `WorkerRequest`, shared
`SupervisionBudget`, and cancellation token. `BuildSupervisor.RunAsync` uses the
same budget so a later worker does not reset time spent building. Both return
captured stdout/stderr separately from structured results. Worker messages use
length-prefixed JSON over a dedicated named pipe; frames are bounded to 1 MiB,
and each captured console stream to 65,536 characters.

A final worker message is provisional until protocol EOF and successful process
exit. Crashes, malformed progress, and inconsistent coverage are errors. On a
deadline or cancellation, the supervisor retains acknowledged results and
terminates the process tree with a separate bounded cleanup period.

The implementation uses .NET process APIs and is tested on Linux in this
milestone; Windows/macOS execution remains follow-up validation. This is trusted-process
supervision, not containment of arbitrary detached processes. Parent process exit
alone does not prove descendants have exited; the cancellation fixture checks
the child's exit separately. See the [.NET process termination contract](https://learn.microsoft.com/en-us/dotnet/api/system.diagnostics.process.kill?view=net-8.0).

## Replay and reporting

`LawExecutor.Run` accepts optional `ReplayContext` and `caseId` arguments after
the existing cancellation token. The CLI supplies protected file hashes and
executed assembly identities. Direct in-process callers without protected inputs
receive a canonical-domain/signature fingerprint only; that lower-level API
does not claim to have protected law source.

`StableCaseId` encodes a bounded, canonical `glc1.` token with law ID, suite-wide
fingerprint, parameter indices, and action indices. `VerificationScope.CaseId`
retains the requested token separately from resolved law identifiers. Replay
validates the entire suite before checking exactly the addressed case.

The CLI protects files under the law-project directory, excluding generated
outputs, plus its config and ancestor Directory.Build.props/targets/global.json.
Additional protected input files may be declared explicitly. Paths are relative
to the configuration directory, with normalized separators; leading parent
segments represent ancestor inputs. Custom law-project imports/tasks/targets and
external/dynamic Compile items are restricted for the MVP. Keep requirement
sources in Game.Laws; do not hide requirements in implementation projects.

`ReportRenderer.ToJson`, `FromJson`, and `ToHuman` provide the public report
boundary. The schema artifact is
`src/GodotLaws.Core/Reporting/report.schema.json`. The reader rejects missing
required fields and inconsistent passing reports. Interrupted supervisor reports
can retain completed laws and acknowledged cases with unknown aggregate required
count; their overall scope is not complete.

`SourceLocator.GetLocation(MethodInfo)` performs best-effort adjacent portable
PDB lookup. It returns the first visible sequence point, or null without usable
symbols. Navigation availability never affects law outcome. Enum diagnostics
show names and numeric values; canonical encoding still uses numeric identity.

## T17/T18 initialization revision

CLI: `init [--project-dir PATH] [--template neutral|combat]`; neutral is the fresh
installation default. `update [--project-dir PATH]` requires a valid installed
manifest. Existing-manifest init performs managed-only update, never reseeding
human paths or modifying the root csproj / AGENTS / config. Reject template flags
on update and unknown template values. Preserve compatibility with manifest v1.
An explicit template on an existing installation does not re-scaffold it.
Neutral scaffolding includes buildable Core/Laws projects with no sample gameplay
or passing placeholder law; empty-suite failure remains the correct result.

## Coverage inspection (T23–T25)

`inspect [--config PATH] [--law SELECTOR] [--format json]` shares configuration,
build, full-suite discovery/domain validation, protected inputs and fingerprinting
with verify. It rejects `--case` and `--require-full-suite`. A distinct supervised
worker operation returns a distinct coverage inspection report; the verification
report schema and meaning are unchanged. Law bodies are not called; domain code,
reflection and canonical value traversal remain bounded by process supervision.

Core API: `CoverageInspector.Inspect(types, limits, selector = null,
cancellationToken = default, replayContext = null)`. The inspection DTO and renderer
live in Core's Planning directory. JSON uses camelCase/string enums, schemaVersion
1, kind `coverageInspection`, and status `ready`, `error` or `incomplete`.
`lawsExecuted` is false. Scope is suite or laws; case scope is unsupported.

Each law reports ordered domain names/counts, kind, declared/effective trace depth,
required cases, depth-limited cases, and whether required cases exceed its budget.
Aggregate required count is nullable on signed-64-bit overflow. Warning diagnostics
identify count overflow, case budget excess and depth restriction without turning
a successfully calculated inspection into a verification result. No counterexample
or checked-case/exhaustion data is fabricated. Arithmetic for one-action huge-depth
traces is constant-time; multi-action counting stops once overflow is established.

Worker transport distinguishes verification and inspection requests/final messages.
Inspection cannot emit case/law completion progress. A final result remains
provisional until EOF and successful process exit; malformed messages, wrong modes,
crashes, setup deadlines and cleanup failures cannot produce a ready result.

Inspection's public JSON schema is `src/GodotLaws.Core/Planning/inspection.schema.json`.
Validate wire fields before deserialization can discard read-only/computed values;
round-tripping a DTO alone does not validate those incoming claims. In particular,
`lawsExecuted` must be present and false, and budget flags must agree with counts.
