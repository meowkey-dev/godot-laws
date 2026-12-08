# Godot Laws — Product Specification

Status: MVP contract draft

This document defines product behavior and acceptance criteria. Implementation
tasks, sequencing, and dependencies are tracked in [PLAN.md](PLAN.md).

## 1. Summary

Godot Laws is a law-driven, agent-friendly verification harness for games built
with Godot and C#.

Humans define rules that must never be broken. Coding agents implement or modify
the game logic. A deterministic command-line verifier checks every declared law
before changes are accepted and reports small, reproducible counterexamples when
a law fails. A Godot editor plugin presents the same results inside the editor.

The initial verifier uses exhaustive checking over explicitly finite domains and
bounded action traces. It does not claim to prove arbitrary C# programs.

## 2. Goals

- Make important game rules explicit, executable, and human-owned.
- Give coding agents precise failures and shortest failing action traces.
- Completely check laws over declared finite domains.
- Check invariants across bounded sequences of game actions.
- Keep the verified game core independent from Godot and other side effects.
- Provide one verification command for local development, agents, and CI.
- Display law status and counterexamples inside the Godot editor.
- Require little formal-methods knowledge from game developers.

## 3. Non-goals for the MVP

- Proving arbitrary C# code correct.
- Verifying Godot's engine, SceneTree, renderer, physics, or networking.
- Symbolic execution or an SMT/Z3 backend.
- Verifying floating-point identities.
- Verifying unbounded collections or action histories.
- Replacing unit, integration, performance, or visual tests.
- Supporting GDScript, Unity, or other engines in the first release.
- Publishing to the Godot Asset Library or NuGet before the local workflow is
  validated.

## 4. Core model

Game rules are expressed as a pure state transition:

```csharp
TransitionResult Reduce(GameState state, GameAction action);
```

`TransitionResult` contains the next state and declarative events. The Godot
layer translates those events into animation, audio, particles, scene changes,
and other effects.

```text
input
  |
  v
Game.Core: State + Action -> State + Events
  |                              |
  |                              v
  +------------------------> Godot presentation
```

The verified core must not read clocks, files, input devices, engine nodes, or
global random state. Time and randomness must be explicit inputs.

The MVP targets small, synchronous game-rule reducers. State, actions, events,
and domain values must be transitively immutable data: primitives, enums,
strings, records, and immutable collections of supported values. Records with
mutable members do not satisfy this contract. Object graphs must be acyclic;
arbitrary engine objects, delegates, lazy sequences, and identity-dependent
objects are unsupported. The sample uses records and `ImmutableArray<T>`.

The initial domain codec deliberately supports a narrower shape: boolean,
character, string, fixed-width integer, float/double/decimal, enum, non-inherited
records with public stored get/init properties and no hidden instance state,
and `ImmutableArray<T>` of supported values. Null values/members, default
immutable arrays, computed properties, mutable fields/setters, and malformed
UTF-16 strings are rejected. Scalar floating-point values may be supplied by
custom domains; this does not add floating-point identity verification to the
MVP. Expanding the supported data shape is an explicit future API change.

Reducers must accept every state/action pair reachable from the declared initial
states and action domains. An action that is unavailable in the current state
must return an unchanged state with no events, or an explicit rejection event;
it must not throw. Rejection must not emit successful gameplay events. This
makes actions such as attacking while dead or buying without enough currency
ordinary inputs that laws can check.

Laws and domain providers must also be deterministic and free of shared mutable
state. The runner may reuse immutable values between cases; it does not clone
arbitrary objects or prove purity. Violating these authoring restrictions makes
verification results unsupported, even if the runner cannot detect it.

## 5. Project architecture

Godot Laws consists of four deliverables:

### 5.1 GodotLaws.Core

A .NET library containing:

- law and domain attributes;
- finite-domain definitions;
- law discovery metadata;
- exhaustive Cartesian-product enumeration;
- bounded action-trace enumeration;
- failure and counterexample models;
- deterministic report models.

It must not depend on Godot.

### 5.2 GodotLaws.Cli

A .NET command-line tool that builds a game's law project, loads its assembly, runs the
verifier, prints a human-readable report, optionally writes JSON, and exits with
a reliable status code.

The CLI is the source of truth for agents and CI.

### 5.3 GodotLaws.Editor

A Godot C# `EditorPlugin` that invokes the CLI and displays its JSON result. It
provides:

- a **Run Laws** button;
- pass/fail counts and verification duration;
- law names and checked-case counts;
- counterexample and action-trace views;
- source-file navigation when locations are available;
- scaffolding for a core project, a law project, and agent instructions.

The editor plugin must not implement separate verification semantics.

### 5.4 Agent integration

A generated `AGENTS.md` section tells coding agents:

- do not modify human-owned laws, domains, or verification configuration unless
  the human explicitly requests a change to those requirements;
- keep `Game.Core` deterministic and independent from Godot;
- pass time, randomness, and external data explicitly;
- run the verifier after every rule change;
- require a passing full-suite run before claiming a rule change is verified;
- if verification is blocked, report the failure or incomplete result rather
  than weakening coverage to obtain a pass.

A distributable agent skill accompanies the release. The CLI remains
agent-agnostic.

## 6. Suggested game layout

```text
MyGame/
  project.godot
  MyGame.csproj
  godot-laws.json

  Game.Core/
    Game.Core.csproj
    State.cs
    Actions.cs
    Rules.cs

  Game.Laws/
    Game.Laws.csproj
    LAWS.cs
    Domains.cs

  addons/
    godot_laws/
      plugin.cfg
      GodotLawsPlugin.cs
      LawDock.cs
```

Allowed dependency direction:

```text
Game.Godot  ---> Game.Core
Game.Laws   ---> Game.Core
```

`Game.Core` must not reference Godot or `Game.Laws`.

## 7. Law authoring API

The exact API may change during prototyping. The desired authoring experience is
similar to:

```csharp
public static class Laws
{
    [Law("damage never heals")]
    public static bool DamageNeverHeals(
        [IntRange(0, 100)] int hp,
        [IntRange(0, 100)] int damage)
    {
        var before = new Player(Hp: hp, MaxHp: 100);
        var after = Combat.ApplyDamage(before, damage);
        return after.Hp <= before.Hp;
    }
}
```

The verifier discovers the method, enumerates all 10,201 input pairs, and
requires every invocation to return `true`.

Custom finite domains must be supported:

```csharp
[Law("dead players cannot act")]
public static bool DeadPlayersCannotAct(
    [FromDomain(typeof(CombatStateDomain))] CombatState state,
    [FromDomain(typeof(CombatActionDomain))] CombatAction action)
{
    var result = Combat.Reduce(state, action);
    return state.Player.IsAlive || !result.Events.ContainsPlayerAction();
}
```

Enums and booleans have built-in finite domains. Integers require an explicit
finite range or a custom finite domain; there is no implicit integer domain.

MVP laws are public static, non-generic, synchronous methods returning `bool`.
Parameters cannot use `ref`, `out`, or optional defaults. Unsupported attributed
methods are discovery errors, not silently skipped. Attributes are the discovery
mechanism; an explicit registry and source generation are deferred.

Custom domains implement this conceptual interface and have a public
parameterless constructor:

```csharp
public interface IFiniteDomain<T>
{
    IReadOnlyList<T> GetValues();
}
```

The provider returns a finite, nonempty, ordered list whose contents remain
unchanged for the run. Empty domains, invalid ranges, unsupported value types,
and mismatched parameter types are errors. The runner validates and materializes
domains before invoking any laws. Domain setup is subject to the run timeout and
a configurable maximum domain size. A parameterless law runs once.

Boolean order is `false`, then `true`; integer ranges are inclusive and ascending;
enum domains contain distinct declared underlying values in numeric order
(including for flags enums; combinations require a custom domain). Custom domains
use provider order. Duplicate custom values are rejected using canonical value
encoding. Cartesian products use parameter declaration order, with the last
parameter changing fastest.

## 8. Trace laws

The verifier must support bounded sequences of actions because many game bugs
appear only after several valid transitions.

Conceptual API:

```csharp
[TraceLaw("currency is conserved", MaxDepth = 5)]
public static bool CurrencyIsConserved(
    [FromDomain(typeof(EconomyStateDomain))] EconomyState initial,
    [FromDomain(typeof(EconomyActionDomain))] IReadOnlyList<EconomyAction> actions)
{
    var final = Trace.Apply(initial, actions, Economy.Reduce);
    return final.TotalCurrency == initial.TotalCurrency;
}
```

For a trace law, the second parameter's domain supplies individual actions, not
lists. Built-in boolean/enum domains and integer ranges also apply to action
elements. The MVP requires exactly two parameters: one initial state and one
`IReadOnlyList<TAction>`. Action domains are fixed for the entire law; state-based
action generation, precondition filtering, and trace pruning are deferred.

The runner checks every action sequence of lengths zero through `MaxDepth`,
inclusive, for every declared initial state. Depth must be nonnegative. Ordering
is depth first, then initial-state domain order, then lexicographic action-index
order. With S initial states and A actions, the total is
`S * (1 + A + A^2 + ... + A^MaxDepth)`. Each state/sequence pair is one case,
regardless of how many reducer calls it makes.

Each invocation starts from its initial state; no mutable state is carried
between traces. `Trace.Apply` returns the final state after applying the reducer
in order. The example checks conservation at the endpoint; checking every length
also checks every prefix from each initial state. Laws about emitted events must
explicitly inspect transition results inside their own action loop.

The runner stops a law at its first false result or exception. Provided all
shorter cases completed successfully, this is a shortest failing trace across
all declared initial states. It is not necessarily the smallest state or action
value, and ordinary finite laws report the first counterexample without a
minimality claim. Other laws continue unless a run-wide limit is reached.

## 9. Verification semantics

### 9.1 Completeness boundary

A law is completely checked only for the domain and trace depth declared by the
law. Reports must never describe a bounded result as a universal proof.

Good wording:

```text
PASS: DamageNeverHeals — all 10,201 declared cases checked
PASS: CurrencyIsConserved — all traces through depth 5 checked
```

Forbidden wording:

```text
The entire game is mathematically proven correct.
```

### 9.2 Determinism

Given the same tool version, law and game assemblies, configuration, and
compliant domain providers, enumeration order and semantic results must be
stable across completed runs. Laws are ordered by their fully qualified method
signature using ordinal comparison; that signature is their identifier.

Canonical value encoding records concrete type identity (assembly simple name
and fully qualified type name, excluding build hashes) and supported data
members in ordinal name order, preserves collection order, and uses
culture-independent primitive representations. It does not rely on `ToString`,
object identity, or runtime hash codes. Unsupported or cyclic values are errors.

Timing metadata is excluded from deterministic comparisons and report snapshots.
Wall-clock timeouts and external cancellation may stop at different cases on
different runs; their checked-case counts are not promised to be identical.

### 9.3 Failures

Each law has one outcome:

- `passed`: every case in the selected scope returned `true`;
- `failed`: an invocation returned `false` or threw, including reducer exceptions;
- `error`: invalid law/domain metadata, a domain exception, unsupported values,
  or a worker/protocol failure prevented evaluation;
- `incomplete`: a limit or cancellation prevented a conclusive result.

Build/load failures, zero discovered laws, and selectors matching no laws are
run errors. There is no allow-empty option in the MVP. Discovery and domain
validation complete before case execution so invalid laws cannot be hidden by
first-failure behavior.

Results preserve both outcome and coverage: a failed law can have unchecked
cases. A run-wide limit marks remaining unstarted laws incomplete. Overall
status precedence is `error`, then `failed`, then `incomplete`, then `passed`;
individual outcomes and reasons remain available in the report.

### 9.4 Counterexamples

Every failed law report includes:

- law identifier and display name;
- source location when available;
- concrete parameter values;
- action trace, if applicable;
- thrown exception, if applicable;
- reproduction command or stable case identifier.

Value formatting must be deterministic and safe for recursive object graphs.
Unsupported graphs are reported as errors without unbounded traversal. Boolean
laws report `returned false`, their input values, and any trace; they do not
invent expected/observed values. Structured assertion diagnostics are deferred.
Errors and incomplete results need not have a concrete counterexample.

## 10. CLI contract

Proposed commands:

```bash
godot-laws init
godot-laws verify
godot-laws verify --format json
godot-laws verify --law DamageNeverHeals
godot-laws verify --case <stable-case-id>
godot-laws verify --require-full-suite --format json
```

Proposed exit codes:

```text
0  every case in the selected scope checked and passed
1  one or more laws failed
2  configuration, build, discovery, or infrastructure error
3  verification incomplete because of a limit, timeout, or cancellation
```

The default scope is `suite`; `--law` selects `laws`, and `--case` selects
`case`. These selectors are mutually exclusive. A short law name must match
unambiguously; the fully qualified identifier is always accepted. Output must
label focused runs and must not present them as a full-suite pass.
`--require-full-suite` rejects either selector with exit code 2 and is used by
the generated CI command. Exit codes follow the overall status precedence above.

`godot-laws.json` identifies one law project and its build configuration and
limits. `verify` builds it and its project references before running; the MVP
does not offer a stale-assembly/no-build mode. Discovery includes all attributed
laws in that assembly, without configurable exclusions. An execution depth cap
below a law's declared depth produces incomplete verification, not a smaller
passing suite.

A versioned case identifier encodes the law identifier, ordered domain indices,
and action indices where applicable, plus a coverage fingerprint. The fingerprint
covers protected law/domain source and project inputs, canonical domain values,
law signatures, declared depths, and enumeration/encoding version. It excludes
the `Game.Core` implementation, generated build outputs, and run timing. The
fingerprint is suite-wide even for a focused run. Unsupported dynamic build inputs
are outside the MVP. A changed coverage fingerprint makes replay an explicit
stale-case error rather than silently selecting different inputs.

This permits replay against a fixed game implementation while keeping the same
law and inputs. Reports separately record hashes of the executed law assembly
and game dependencies, so replay does not claim to use the original binaries.
Replaying one case successfully is a focused pass; a full-suite run is still
required to accept the fix.

Example human output:

```text
PASS DamageNeverHeals — 10,201 cases — 18 ms
FAIL DeadPlayersCannotAct — case 842 — 4 ms

First counterexample:
  state: { player: { hp: 0, maxHp: 100 } }
  action: PlayerAttack(5)
  result: returned false

Suite: 1 failed, 1 passed; 11,043 cases checked
```

Here `case 842` is a one-based display ordinal; actual output also includes the
stable case identifier and copyable reproduction command.

## 11. JSON report

The editor and other tools consume a versioned JSON schema. Its top-level fields
must include:

- schema version;
- tool version;
- overall status;
- start time and duration;
- law assembly and game dependency identities and hashes;
- coverage fingerprint;
- scope (`suite`, `laws`, or `case`) and selected identifiers;
- law results;
- checked-case totals;
- completeness information;
- diagnostics and counterexamples.

The schema must distinguish `failed`, `incomplete`, and `error`.
Completeness records both whether the selected scope was exhausted and whether
the full suite was exhausted. `--format json` writes exactly one report to stdout,
including for handled errors; build and law output goes to stderr. Report
consumers must treat a missing or malformed report as an infrastructure error.

## 12. Godot editor experience

The plugin is installed under `addons/godot_laws` with a standard `plugin.cfg`.
Its C# class is marked `[Tool]` and derives from `EditorPlugin`.
For MVP addon updates, rebuild the game C# project and restart the editor.
Live replacement of the addon's C# assembly is outside this initial workflow;
disable/re-enable and loading from saved settings after restart are supported.

The initial dock contains:

- current verification status;
- a run/cancel control;
- a filterable law list;
- a detail panel for the selected law;
- counterexample values and traces;
- an **Open Source** action;
- a **Copy Reproduction** action.

Verification runs outside the editor process so crashes, timeouts, and stdout
capture can be handled cleanly. Cancel, closing, or disabling the plugin must
request cancellation and terminate the CLI and its descendants after a bounded
grace period. The dock must display focused results as focused and must not
retain a previous passing status after a failed or cancelled run.

## 13. Agent and law ownership

The tool cannot, by itself, establish who is human. Repositories should enforce
law ownership using several layers:

- explicit instructions in `AGENTS.md`;
- `CODEOWNERS` review requirements for the whole `Game.Laws/` directory,
  `godot-laws.json`, and the CI/build configuration that determines coverage;
- CI detection of unauthorized law changes where the workflow permits it;
- clear separation between human-authored laws and generated files;
- reports that record the coverage fingerprint and executed assembly hashes.

Human ownership includes domain values, law selection, trace depths, project
references, and CI invocation. A passing report cannot itself establish that
these requirements were not weakened; repository review enforces that boundary.

Scaffolded sample laws and domains are handed over to human ownership and marked
accordingly. Only regenerable tool-owned files carry a do-not-edit header.

## 14. Performance and safety limits

Cartesian products and traces grow exponentially. Every verification run must
support configurable limits for:

- total cases;
- cases per law;
- trace depth;
- wall-clock duration;
- materialized values per domain;
- formatted counterexample size;
- collection and object-graph depth.

An execution limit that prevents checking required cases produces `incomplete`,
never `passed`. Finishing exactly at a case limit is complete if no cases remain.
Display-size limits truncate diagnostics with an explicit marker; they do not
change a known failure into an incomplete result or prevent case reproduction.
Limits that prevent domain validation or canonical encoding produce incomplete
verification, since coverage cannot be established.

The CLI is a supervisor and must run discovery, domain providers, laws, and value
encoding/formatting in a worker process. It starts a wall-clock deadline before
building and applies it to all work phases. On timeout or cancel,
it terminates the build/worker process tree and writes a report with results
acknowledged before termination. An invocation interrupted before returning is
not counted as checked. An unexpected worker exit is an error. Worker progress
uses a dedicated channel so game console output cannot corrupt the protocol.
Termination and report writing have a separate bounded cleanup grace period.

Process isolation is required for termination, not a security sandbox. Arbitrary
law assemblies remain trusted code and must not be presented as safe to execute
from untrusted sources. Memory quotas and recovery from machine-wide resource
exhaustion are outside the MVP.

## 15. Technical baseline

- C# and .NET 8.
- Godot 4 .NET edition.
- Desktop-first: Linux is the initial MVP acceptance target for the first game
  exercise. macOS and Windows remain intended targets, pending their own
  process-lifecycle and editor acceptance runs.
- A normal .NET solution with nullable reference types enabled.
- Unit tests for enumerators, discovery, reporting, and exit codes.
- Snapshot tests for human-readable and JSON reports.
- No dependency on a running Godot editor for CLI verification.

Godot 4 C# web export is outside the initial target. Mobile support is deferred
until the core desktop workflow is stable.

## 16. MVP acceptance criteria

The Linux MVP is complete when a fresh Godot 4 .NET project can:

1. initialize Godot Laws from the command line;
2. define a typed, Godot-independent combat reducer;
3. declare at least one finite law and one bounded trace law;
4. find an intentionally introduced bug and print a reproducible
   counterexample;
5. return a nonzero CLI status while the bug exists;
6. replay the failing case successfully and return zero for a full-suite run
   after fixing the implementation without changing laws, domains, declared
   depths, or verification/build configuration;
7. show the same result in a Godot editor dock;
8. run the same verification in CI without launching a graphical editor.

Contract checks must also cover empty-domain rejection, shortest traces across
multiple initial states, stale-case rejection, focused-run labeling and CI
rejection, timeout termination of a hung law/domain provider, mixed-result exit
precedence, and stable semantic report snapshots with timing metadata removed.

## 17. Future directions

- Roslyn analyzers that enforce purity boundaries in `Game.Core`.
- Source generators for domains and serializers.
- Counterexample shrinking beyond breadth-first traces.
- Coverage metrics for state and action domains.
- Parallel enumeration with deterministic result ordering.
- SMT-backed symbolic domains.
- Deterministic replay files and in-editor replay visualization.
- NuGet and Godot Asset Library distribution.
- Engine-independent adapters for MonoGame and other .NET game frameworks.

## 18. Open questions

- How should law source locations be captured reliably?
- How should plugin installation update project references without surprising
  the user?
- Which default limits keep the sample useful on an ordinary development laptop?

The MVP uses attribute discovery, the finite-list domain interface, a standalone
CLI supervisor, first failure per law, and immutable records/collections.
`dotnet test` integration and collecting multiple failures per law are deferred.

## 18. Game-driven installation improvements

New `init` installations default to a game-neutral starter: Core/Laws project
structure and authoring guidance, without Combat game types or fabricated passing
laws. `init --template combat` explicitly selects the existing example. An empty
law project remains a verification error, not a successful suite.

Human-owned files are seeded once. Repeating initialization preserves edits and
intentional deletions, including installations with existing version-1 manifests.
A new `update` command requires an existing installation and updates only managed
tool/addon files and installation metadata; it never scaffolds game files or edits
human-owned root projects/guidance/configuration. Existing managed-file conflict,
path-boundary, and obsolete-file cleanup rules continue to apply. Repeating init
on an existing installation has the same preservation boundary as update; explicit
template selection cannot replace a customized game.

## 19. Game-owned visual replay workflow

A game may adapt a verified stable case address into its own visual replay.
The tool does not provide a generic scene/CLR serializer. Existing verifier
reports and focused `verify --case` remain authoritative for case identity,
coverage freshness, and current outcome. Diagnostic display strings are never
used to reconstruct game state. The adapter maps explicitly supported law IDs
and domain indices into typed initial state and tick inputs owned by the game.

Export and load validate the case through the CLI against current protected
inputs/domains. Invalid, stale, unsupported, or incomplete data is rejected.
Implementation-only changes may replay the same case; the UI distinguishes the
original failure from the current outcome and executed implementation identity.
Visual replay is focused evidence, not full-suite acceptance. Game replay code
must not modify laws/domains to obtain a pass or infer arbitrary law semantics.

## 20. Coverage inspection before execution

`inspect` builds and validates the declared suite and reports its finite coverage
without invoking law methods. It supports the whole suite or one `--law` selector,
and human or JSON output. It does not accept case replay or the full-suite CI gate.
Domain providers and value inspection still execute trusted user code and must run
inside the same supervised process/deadline boundary as verification.

Inspection reports domain cardinalities, each law's required case count, declared
and effective trace depths, the count permitted by the depth cap (before case
budgets), configured limits and coverage fingerprint. Finite counts are products;
trace counts include depth zero through the declared maximum. Counts exceeding
signed 64-bit range are explicitly unknown due to overflow, never wrapped or
silently truncated. Arithmetic must remain bounded for huge declared depths.

Limit warnings identify per-law/total case budgets and trace caps that prevent
full declared coverage; exact equality fits. Inspection never changes limits,
laws, domains or declared depths. Domain/discovery validation covers the entire
suite even when selecting one law, consistent with verification.

Inspection uses a distinct report kind and ready/error/incomplete status. Ready
means inspection completed, not that a law passed or that coverage is affordable.
No laws were executed and no coverage exhaustion is claimed. CLI exit 0 means
ready (including case/depth budget warnings), 2 means error, and 3 means interrupted
or setup-limited inspection. Build and setup logs stay on stderr in JSON mode.
This is declared case accounting, not reachable-state coverage, a runtime estimate,
or proof that the game is correct. Existing verification/replay semantics remain.
