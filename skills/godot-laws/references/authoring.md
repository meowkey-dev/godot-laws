# Authoring a game with Godot Laws

Start with observable game behavior, then choose a small deterministic core that
can express it. [SPEC](https://github.com/meowkey-dev/godot-laws/blob/v0.1.0-preview.1/SPEC.md) defines the verifier's supported model and
[contracts](https://github.com/meowkey-dev/godot-laws/blob/v0.1.0-preview.1/docs/contracts.md) records the current APIs. Laws complement unit tests
and playable acceptance checks; each answers a different question.

## Separate rules from presentation

Keep game state and actions in `Game.Core`, independent of Godot. A transition
takes immutable state and explicit input and returns new state, optionally with
declarative events. Godot owns input delivery, tick scheduling, drawing, sound,
and persistence. The verified core must not read engine objects, wall clocks,
files, or global random state.

Store RNG state explicitly, or pass random decisions as explicit inputs. Given
the same state and action, the reducer must produce the same result. Specify
when RNG advances, how choices map to available outcomes, and any integer
overflow behavior. A seed alone does not define a reproducible sampling rule.

Use supported immutable records and `ImmutableArray<T>` values. Avoid computed
properties, hidden state, null members, and default immutable arrays in domain
values; see the precise [data contract](https://github.com/meowkey-dev/godot-laws/blob/v0.1.0-preview.1/docs/contracts.md#authoring). Record equality
does not make `ImmutableArray<T>` equality structural: compare sequence contents
when that is the intended game requirement.

Actions that are unavailable in a reachable state should be ordinary inputs:
preserve state or return an explicit rejection, without successful gameplay
events. Keep programmer-error validation separate from those game rules.

## Specify behavior and choose coverage

Write short Given/When/Then scenarios for ordinary play, failure, and boundaries.
Agree API decisions separately. For example, a movement game's collision rule
needs an explicit answer about a cell vacated by the tail in the same tick.
Choose that behavior before writing either the implementation or its oracle.

Build finite domains from meaningful fixtures: initial states, queued actions,
paused and terminal states, boundary positions, and states one action away from
winning or losing. Fixtures should satisfy the game's state invariants. Do not
rely on long random play to reach a rare boundary that a small fixture can expose.
For hand-built boundary fixtures, keep construction independent of the reducer
under test. Also retain selected reachable examples built by replaying named
inputs from the initializer; record their paths separately. Replay establishes
how that fixture was obtained, not whether its expected result is correct.

Use ordinary laws for construction and individual transitions. Use trace laws
for interactions such as queuing, pausing, resuming, then moving. A trace's action
domain contains individual actions; the verifier enumerates their sequences.
Inspect transition events inside the trace law when events are part of the
requirement, rather than checking only final state.

For `S` initial states, `A` actions, and depth `D`, a trace law requires
`S × (1 + A + … + A^D)` cases, including the empty trace. Each state/sequence pair
is one case even if it performs several reducer calls. Record domain choices,
depth, expected case counts, and omissions beside the laws. A passing suite
checks those declared cases; it does not prove every possible state, seed, or
unbounded game session correct. Budget exhaustion is incomplete verification,
not permission to silently lower the declared coverage.

## Review what each counted case actually asserts

Use the runnable [AuthoringQuality examples](https://github.com/meowkey-dev/godot-laws/blob/v0.1.0-preview.1/samples/AuthoringQuality/README.md)
and copy the [coverage-note template](https://github.com/meowkey-dev/godot-laws/blob/v0.1.0-preview.1/docs/templates/law-coverage.md) into the game.
The examples contrast weak and independent assertions.

### Write an independent expectation

An initializer law must call the initializer, not merely inspect a hand-built
fixture. For restart, compare the result with the independently specified initial
state, including every relevant public field. Comparing `Restart(state)` with
`NewGame()` alone can let a shared mistake survive both operations: if both use
battery 41 when the requirement says 42, equality still passes. Hand-author the
expected state from the requirement. Sharing state types or equality helpers is
reasonable; deriving expected values from the operation under test is not an
independent oracle.

Review initialization and restart separately, and use a progressed state that
makes reset/carryover behavior observable. Check complete intended results, not
just a convenient field. A deliberately bad implementation can demonstrate
whether an assertion detects that specific mistake; it cannot establish the
quality or completeness of every law.

### Validate the premise of information laws

For a hidden-world preview requirement, first state exactly what the player can
observe and which action is valid. Assert that each world satisfies the game's
state invariants; equal observations from two invalid worlds are not sufficient.
Construct worlds with different relevant
hidden truth but equal **complete public observations**, including published
numbers, flags, resources, and any other fields visible to that player. Compare
those observations structurally. Then require equal previews for the same valid
action. Changing a hidden hazard while changing a visible neighboring number
does not create an indistinguishable pair.

Make this premise an explicit fixture assertion or a domain-construction check
that rejects an invalid intended pair. If a fixture presented as an applicable
witness fails equivalence or action validity, report that failure; do not silently
return true before comparing the previews. The example includes an invalid pair
so premise rejection is observable, separately from detecting a leaking preview.

An implication such as `!premise || previewsEqual` may legitimately describe a
conditional requirement. Under the existing Boolean API, a false premise makes
that law return true: the verifier counts an ordinary passing case. There is no
skip, assume, discarded-case, or applicable-witness status. This differs from
explicit premise rejection, which is a failed fixture assertion or setup error.
If the domain intentionally includes inapplicable candidates, retain their count
and reasons in the game's coverage notes and check that applicable witnesses
actually exist.

### Separate candidates, witnesses, and reachable histories

For a fixed small candidate set, add an example-owned check of the **exact**
applicable witness count and, where useful, its identities. Define applicability
before executing the assertion under test; do not count cases as applicable just
because their previews agree or their law returns true. A positive total alone
can hide the loss of an important witness. An exact count of zero means this
fixture exercises no instance of the conditional behavior and needs review.

Keep these numbers separate from verifier cardinality. A declared set of targets
can include invalid actions or distinguishable world pairs; those candidates do
not become substantive information checks merely because enumeration completed.
For trace laws, say whether a witness count refers to an initial-state/sequence
pair or to individual transitions: those are different denominators. `inspect`
reports declared enumeration size, not which premises hold inside law bodies.

Label a hand-edited resource or terminal boundary **synthetic**. Label an
**action-replayed reachable** fixture with its initializer/seed, ordered inputs,
and actual replay evidence. A valid synthetic fixture can expose rare boundaries
without claiming a route reaches it. A successful replay demonstrates that one
route under that implementation, not all reachable states, player discoverability,
or oracle independence. Preserve both kinds of evidence and list omissions.

## Inspect the cost before running laws

From an installed game, ask the tool to materialize and validate domains without
calling law bodies:

```sh
dotnet .godot-laws/tool/GodotLaws.Cli.dll inspect
dotnet .godot-laws/tool/GodotLaws.Cli.dll inspect --law TraceSafety --format json
```

Read the declared case count alongside domain sizes, declared/effective trace
depth and budget warnings. `ready` means inspection completed, not that gameplay
passed. Domain providers still run in a supervised worker and may fail or time out.
Inspection cannot estimate reducer execution time or establish reachable-state
coverage. Overflow counts remain explicitly unknown instead of appearing small.

For 21 states and six trace inputs, depth three requires 5,439 trace
cases. Extending that same alphabet to depth eight requires 42,326,319 cases.
Inspect before increasing depth blindly. Keep a small boundary fixture for
immediate contracts, selected bounded sequences for interactions, and separately
recorded longer routes for reachability. Do not silently shrink agreed domains or
depths to suppress a warning; discuss the coverage change or resource budget.

For moving platforms, distinguish carrying, reversing, and jumping off. A
four-state/two-action trace needs 60 cases through depth three, but 32,764 through
depth twelve. These counts describe the declared fixture; they do not mean all
platforming trajectories or all real-time inputs were covered.

## Develop and review the implementation

For a new behavior or bug fix, first add a focused unit test from the agreed
scenario and run it. Confirm that it fails for the expected reason. Implement
the smallest coherent fix, rerun the focused check, and then run the relevant
integration checks and full law suite. Report the actual red/green evidence;
tests added after implementation provide coverage without establishing that
they previously caught the defect.

Review expected results independently. A law that repeats an implementation's
algorithm can repeat its mistake. For example, a pause
round-trip assertion could accept an identity operation; asserting the exact
phase-only transition closes that gap. Use explicit examples, structural assertions,
invariants, and separately derived expectations. Determinism alone is insufficient:
a consistently wrong reducer is still deterministic. Ask a reviewer to compare
the laws and tests with the game specification, including whether the fixtures
exercise the important boundaries.

Laws, domains, declared depths, and verification/build configuration are
human-owned requirements. Agents may author an initial set when explicitly
authorized, but implementation repair must not weaken them to obtain green
results. Propose legitimate requirement changes separately for authorization.

## Repair a reported failure

Run these commands from the installed game's root:

```sh
dotnet .godot-laws/tool/GodotLaws.Cli.dll verify --require-full-suite --format json
dotnet .godot-laws/tool/GodotLaws.Cli.dll verify --case '<stable-case-id>'
```

Use the case ID or reproduction command from the failing report; retain that
report before editing. Explain the counterexample against the intended behavior
and add a focused regression test in the game's test project. Fix the game
implementation, replay the same case, then run the unchanged full suite again
with `--require-full-suite`. A passing replay is one focused case, not acceptance
of the whole repair. Requirement changes can invalidate the case fingerprint;
a stale-case error must not be presented as successful reproduction.

Require a passing report with full-suite coverage and a successful CLI exit
before claiming verification. Distinguish a false law or reducer exception from
build/discovery/infrastructure errors and incomplete runs. Preserve failures and
gaps in the handoff instead of describing an interrupted run as a pass.

## Keep graphical evidence separate

Laws check the declared game-rule cases. Unit tests can cover targeted API errors
and regressions. Godot integration and graphical checks establish whether input
arrives, ticks advance at the intended rate, state is visible, focus pauses the
game, and saved data survives restart. GPU rendering requires its own runtime
evidence. A screenshot alone establishes neither input behavior nor a law-suite
pass; record actual interactions and distinguish observations from automated
tests.
