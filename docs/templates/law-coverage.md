# Coverage notes: <game / milestone>

Copy this template into the game and replace every `<placeholder>`. Link the
current requirements, laws, and evidence; keep historical runs dated separately.
These are game-owned review notes, not verifier-generated quality or reachability
claims. See the [authoring guide](../game-authoring.md) and
[runnable authoring examples](../../samples/AuthoringQuality/README.md) in the
Godot Laws repository; adjust links when copying this file elsewhere.

## Requirements and oracle review

- Scope / revision: `<milestone, source revision or dated snapshot>`
- Product requirements: `<links to exact SPEC sections / approved amendments>`
- Scenarios and API decisions: `<links>`
- Law and domain source: `<links>`

| Requirement link | Law / assertion | Independent expected result | Shared dependencies and review risk |
| --- | --- | --- | --- |
| `<requirement>` | `<method and assertion>` | `<how the expectation was derived from the requirement>` | `<helpers, initializer, projection or reducer reused; how shared mistakes are addressed>` |

For initializer/restart checks, identify the complete intended initial state and
show that the initializer itself is called. Restart expectations must not derive
solely from that same initializer. A fixture produced by replay can be reachable
while its expected output still shares an implementation mistake. Record oracle
independence and reachability separately.

## Declared candidates and applicable witnesses

A **candidate** is an enumerated input or state/sequence pair. An **applicable
witness** satisfies the independently stated premises of the behavior being
checked. Define the counting unit explicitly; do not equate a passing Boolean
result with applicability.

| Law / fixture revision | Declared candidates and counting unit | Explicit premises | Exact expected applicable count / identities | Observed applicable count and check evidence | Inapplicable cases and reasons |
| --- | --- | --- | --- | --- | --- |
| `<law>` | `<count; targets, tuples, or complete traces>` | `<predicate / requirement links>` | `<fixed count and named cases; require nonzero for substantive coverage>` | `<count, test command, actual result>` | `<count and reason for each excluded category>` |

For overlapping rejection categories, state the counting order or list candidate
identities so totals are not double-counted. If no witnesses are applicable, say
so; a green conditional law does not repair missing coverage. If an exact count
cannot yet be established, record it as unknown and explain the review gap,
rather than copying the verifier's required-case count into this column.

For hidden-world preview checks, record:

- World validity: `<state invariants satisfied separately by each world; check evidence>`.
- Relevant hidden difference: `<field / target and why it matters>`.
- Complete public observation: `<projection contract, fields, structural equality>`.
- Valid action premise: `<conditions shared by both worlds>`.
- Premise evidence: `<explicit equivalence/validity assertion and invalid-pair check>`.
- Preview assertion: `<same action, independently required public result>`.

State how inapplicable inputs are handled: `<rejected during fixture validation,
failed explicit premise assertion, or intentionally retained conditional case>`.
An invalid pair advertised as a witness must fail its explicit premise check.
A law returning true because its implication's premise is false is an ordinary
passing case under the current Boolean API. It is **not** skipped, assumed away,
or reported by the verifier as an applicable witness. These notes and game-owned
tests provide the separate applicability evidence; no new verifier semantics are
introduced.

## Fixture provenance

| Fixture | Label | Construction / invariant evidence | Reachable-route evidence | Limitations |
| --- | --- | --- | --- | --- |
| `<boundary fixture>` | Synthetic | `<hand-authored overrides; required invariants>` | Not established | `<why useful; no reachable-history claim>` |
| `<route fixture>` | Action-replayed reachable | `<initializer and explicit seed/config>` | `<ordered inputs, replay command/result, revision>` | `<one route only; expected values reviewed separately>` |

Do not describe a manually plausible state as replay-proven. Do not infer that
players can discover a recorded route from available clues merely because it
reaches the goal. Preserve routes rather than silently replacing them with the
resulting state after implementation changes.

## Enumeration boundaries

| Law | State / parameter domains | Action alphabet, including omissions | Declared depth / configured cap | Required candidates | Coverage limits |
| --- | --- | --- | --- | --- | --- |
| `<finite law>` | `<names and sizes>` | `<actions or not applicable>` | Not applicable | `<Cartesian product>` | `<unrepresented boundaries>` |
| `<trace law>` | `<initial fixture count S>` | `<named actions A; excluded combinations>` | `<D / cap>` | `<S × (1 + A + … + A^D)>` | `<longer paths, inputs and interactions omitted>` |

Depth-zero traces count. One state/sequence pair is one verifier case even when
it performs several transitions. Record overflow as unknown, and distinguish
declared depth from a smaller execution cap. Budgets and limits:
`<configuration link; total/per-law cases, depth and setup limits>`.

Inspection evidence: `<command, retained report, date, required counts/warnings>`.
`ready` means planning completed without executing law bodies. It establishes
neither applicability, reachability, assertion strength, nor game correctness.

## Review and actual evidence

- Independent reviewer / date / reviewed revision: `<record>`.
- Requirement-to-oracle comparison: `<findings, fixes, unresolved gaps>`.
- Applicable witness check, including invalid premises: `<command and result>`.
- Controlled bad implementation, if used: `<specific mistake; weak/strong results;
  unchanged domains/requirements; restored implementation and evidence>`.
- Full verification: `<command, report, actual outcome/counts/full-suite exhaustion>`.
- Focused replay, if used: `<case ID, original report, current result; focused only>`.
- Ordinary tests and reachable routes: `<commands and actual results>`.
- Graphical / player-facing checks: `<actual interactions and evidence, separately>`.
- Authorized requirement changes: `<approval/amendment links; never inferred from hashes>`.
- Remaining omissions and required follow-up: `<named gaps / owner>`.

Do not claim a red-test history for an assertion added after the implementation.
Controlled examples establish sensitivity to named mistakes, not a general
quality score. Passing finite laws, route replay, independent review, and playing
the game remain distinct evidence.
