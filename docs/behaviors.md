# Acceptance scenarios

These scenarios turn selected rules in [SPEC.md](../SPEC.md) into concrete
examples for development. They supplement the spec and the task completion
criteria in [PLAN.md](../PLAN.md); they are not a separate requirements source
or an exhaustive test inventory. An example listed here is not evidence that it
has been implemented or tested. Track completion and evidence in PLAN.

## Execution kernel milestone (T05–T07)

These scenarios drive the execution milestone. They have corresponding xUnit
tests in [LawExecutorTests](../tests/GodotLaws.Core.Tests/Execution/LawExecutorTests.cs)
and [WorkerSupervisorTests](../tests/GodotLaws.Cli.Tests/Supervision/WorkerSupervisorTests.cs).
Process-level fixtures exercise termination and protocol behavior before the
public verification CLI is connected in T10. See PLAN for verification evidence.

### T05-S01 — Exhaust a finite law

**Given** a law with two inclusive integer domains from 0 through 100 that returns
true for every pair, **when** it runs with sufficient limits, **then** it invokes
the law exactly 10,201 times in parameter order with the last parameter changing
fastest, reports passed, and records that the selected scope was exhausted.

Source: SPEC, Law authoring API and Completeness boundary.

### T05-S02 — Stop one law without hiding other results

**Given** two valid laws and the first returns false on its third invocation,
**when** the suite runs with sufficient limits, **then** the first law reports
failed with those concrete inputs and three checked cases, it is not invoked
again, and the second law is still checked. The overall result is failed even
if the second law passes. A throwing invocation likewise fails and preserves
exception details.

Source: SPEC, Trace laws (first failure per law) and Failures.

### T05-S03 — Distinguish a reached limit from missing coverage

**Given** a law with four cases that all return true, **when** the case limit is
four, **then** it passes with four checked cases. **When** the limit is three,
**then** it is incomplete with three checked cases and one required case left.

Source: SPEC, Performance and safety limits.

### T06-S01 — Find the shortest trace across initial states

**Given** initial states A then B, a fixed action domain, and depth two, where A
first fails at length two and B fails at length one, **when** the trace law runs,
**then** it reports B's length-one counterexample after all depth-zero cases.
It must not first exhaust A through depth two and report A's longer failure.

Source: SPEC, Trace laws.

### T06-S02 — Include the empty trace and preserve the declared depth

**Given** two initial states, two actions, and declared depth two, **when** all
cases pass with sufficient limits, **then** 14 cases are checked, including two
empty traces. **When** the execution depth cap is one, **then** six cases are
checked and the result is incomplete, with the declared depth still reported as
two. A law declared at depth zero checks the empty trace for each initial state.

Source: SPEC, Trace laws and CLI contract.

### T07-S01 — Terminate a hung worker and retain acknowledged progress

**Given** a fixture worker that reports two completed cases and then hangs during
the next invocation, **when** the supervisor deadline expires, **then** the worker
and its descendants are terminated within the cleanup grace period, coverage
counts only the two acknowledged cases, and the result is incomplete. Exercise
equivalent hangs during domain setup and value formatting. User cancellation
has the same cleanup obligation.

Source: SPEC, Performance and safety limits.

### T07-S02 — Separate console output from the worker protocol

**Given** a worker that writes arbitrary console text while sending valid progress
on its dedicated channel, **when** it completes, **then** that console text does
not corrupt progress or the report. **Given** a worker that instead sends an
unsupported protocol version, an out-of-order sequence, or exits unexpectedly
without a final message, **then** the supervisor reports an infrastructure error,
not a pass.

Source: SPEC, JSON report and Performance and safety limits;
[worker protocol contract](contracts.md#worker-protocol-v1).
# MVP integration scenarios

## T08/T11-S01 — Reproduce and repair a combat bug

Given the human-owned combat suite with 472 declared cases,
when only the PlayerAttack implementation loses its living-player guard,
then finite and trace laws fail and the trace contains EnemyAttack followed by
PlayerAttack from player health 1. Replaying its stable case fails once.
When that guard is restored without changing coverage inputs, replay passes
exactly one case with the same fingerprint and changed game assembly hash.
Only a subsequent exhaustive suite pass accepts the fix.

## T08/T10-S02 — Stale and focused runs cannot pass the CI gate

Given a saved failing case, when protected law source changes, replay reports
StaleCase and exits 2. Given either focused selector with --require-full-suite,
the CLI rejects the request with exit 2 before building or executing it.

## T14-S01 — Optional source metadata

Given portable PDB symbols, law results include source file and line. Assemblies
without accessible symbols still verify; absent navigation metadata is not a
verification error.

## T12-S01 — Initialize without overwriting a game

Given a fresh Godot .NET project, initialization installs the local tool and
addon, pure Core and Laws projects, verification configuration, and agent
guidance. The Godot project builds without compiling nested projects' source
twice. Repeating initialization preserves unchanged files. User edits survive;
conflicting generated files are reported explicitly rather than overwritten.

## T15-S01 — A dock run uses the CLI result

Given the installed addon in a built Godot project, enabling it creates one
dock. Run clears the previous result and invokes the CLI asynchronously. The
law list, details, trace actions, source navigation, and copied reproduction
correspond to the returned report. Filtering the visible list does not change
verification coverage.

## T15-S02 — Lifecycle failures never retain green

Given a prior passing result, a missing CLI, malformed/missing report, process
failure, or cancellation replaces that status with error or incomplete. Cancel
and plugin disable stop the CLI and its descendants within a bounded interval.
Re-enabling/reloading creates one usable dock without duplicate callbacks or
orphan processes.

## T17-S01 — Deleted examples stay deleted

Given an initialized Combat project whose owner replaced/deleted its example
files, repeating init preserves those deletions and all remaining human bytes.
Managed tool updates still succeed; modified managed files still cause conflicts.

## T18-S01 — Neutral start and managed-only update

Given a fresh Godot C# project, default init creates neutral project structure
that builds, contains no Combat types, and fails verification for no laws. Explicit
Combat init retains its working example. Update without installation fails before
writing; update with a valid installation changes only managed files/metadata.

## Coverage preflight

- **T24-S01:** Given finite and trace laws whose bodies throw or count invocations,
  when inspecting valid domains, then no body runs, domain cardinalities and exact
  counts are returned, and the result says ready/lawsExecuted=false, never passed.
- **T24-S02:** Given two-action traces, when declared depth grows, then required
  counts include every length from zero. Depth/case limits produce warnings;
  equality fits; declared count is not reduced to make the budget fit.
- **T24-S03:** Given counts beyond Int64 or huge declared depths, then inspection
  terminates boundedly and explicitly marks unknown overflow counts.
- **T24-S04:** Given an invalid unselected domain or ambiguous selector, inspection
  errors; selecting one law cannot hide invalid suite requirements.
- **T25-S01:** Given a domain provider that hangs, inspect times out and cleans up
  the worker; given a hanging law body with safe domains, inspect completes without
  invoking it. Neither result claims verification coverage.
- **T25-S02:** Given malformed/wrong-operation protocol or abnormal worker exit,
  inspection fails closed. JSON stdout contains only the inspection document;
  build/domain console output goes to stderr.
- **T26-S01:** Given the combat and moving-platform timing fixtures, inspect counts
  match completed full verification counts under sufficient limits. Restrictive
  fixture limits visibly warn without rewriting requirements; existing replay and
  full-suite verification retain their meanings.


## Authoring reliability examples (T27)

These are sample-owned game requirements using existing verifier semantics.

- **T27-S01:** Given an initializer required to produce a complete explicit public
  state, when a controlled initializer defect also affects restart, then equality
  between restart and initialization can remain true while independent expected
  state laws reject both. The repaired sample passes the same requirements.
- **T27-S02:** Given two valid hidden worlds and an applicable preview action,
  when their complete public observations are equal, then their public previews
  agree. A secret-reading preview defect is rejected; a pair with unequal public
  observations is rejected as a bad fixture, rather than silently counted as a
  substantive witness by returning true.
- **T27-S03:** Given a declared candidate set containing inapplicable actions,
  then sample-owned checks assert the exact nonzero applicable witness count.
  Documentation distinguishes that count from verifier case counts and separately
  identifies synthetic boundary fixtures and action-replayed reachable evidence.

## Godot C# integration recipe (T28)

These checks establish Linux integration evidence separately from law results.
They do not change the verifier or require Godot for ordinary Core/CLI tests.

- **T28-S01:** Given passing engine-independent rule tests and a minimal C# scene,
  when a fresh Debug build is launched with the matching assembly setting, then
  the scene's actual C# callback emits the expected smoke marker and exits cleanly.
  Removing the assembly-name setting must not be accepted merely because Godot
  exits zero or the same rule tests still pass.
- **T28-S02:** Given an explicit root solution and normal restore/build for the
  appropriate configuration, when exporting a fresh Linux .NET artifact, then
  the recipe audits the game assembly, dependency and self-contained runtime
  payload as well as process results/logs. A missing root solution is rejected;
  a successful exporter exit alone does not establish a usable artifact.
- **T28-S03:** Given a successfully audited artifact, when a required game or
  runtime payload is removed, then the same audit rejects it. Fixture runs use
  isolated output and bounded processes; stale files cannot supply missing output.
  Artifact audit, headless scene loading and native/graphical gameplay acceptance
  remain separately labeled evidence.
