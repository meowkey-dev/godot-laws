# Working in Godot Laws

## Source of truth

- Read `SPEC.md` for product behavior, `PLAN.md` for task scope/dependencies, and
  `docs/contracts.md` for current API decisions before changing implementation.
- Use `docs/behaviors.md` for concrete acceptance scenarios. Scenarios and tests
  must agree with the spec; passing tests alone do not establish spec compliance.
- Keep product requirements in SPEC, task status in PLAN, and implementation
  details in code or contract documentation. Link rather than duplicate them.
- Make routine implementation choices within the contract autonomously. Surface
  conflicting or missing product requirements to the driving agent/user, with
  a proposed resolution; continue independent work while that is resolved.
  Do not silently weaken requirements, limits, coverage, or acceptance criteria.

## Development loop

Use spec-driven, behavior-driven, and test-driven development together:

1. Identify the plan task and relevant spec rule. State the observable behavior
   and scope before implementing it.
2. Express uncertain or substantial behavior as small Given/When/Then scenarios,
   covering success, failure, and relevant boundaries. Reuse existing scenarios;
   add missing ones to `docs/behaviors.md` when they clarify the contract.
3. For new behavior and bug fixes, add a focused automated test and run it before
   the implementation change. Confirm it fails for the expected missing behavior
   or regression, not an unrelated setup error. A missing API may initially fail
   compilation; once its skeleton exists, seek a behavioral assertion failure.
4. Implement the smallest coherent change that satisfies the behavior. Run the
   focused tests, then refactor while keeping them green.
5. Run relevant integration checks. The driving agent runs the combined build
   and suite for milestone completion, reviews contract compliance, and updates
   PLAN only when the stated completion criteria are met.

Use ordinary xUnit tests with descriptive names and Arrange/Act/Assert sections;
Given/When/Then is a way to clarify behavior, not a requirement for a BDD framework.
Reference the task/scenario ID in a test comment when the relationship is not
obvious. Assert externally observable results, ordering, counts, errors, and
cleanup rather than private implementation details.

Do not invent a failing-test history for tests added after implementation.
Report actual evidence. Existing behavior and pure refactors can use existing
regression tests. Documentation, scaffolding, and other low-impact changes need
appropriate checks, not ceremonial tests. Add regression tests for bugs found
during review; do not loosen assertions just to get green results. Stop repeating
checks once they pass unless changes or unresolved risks justify another run.

## Coordinating agents

- The driving agent defines the milestone, assigns tasks and file ownership,
  agrees shared APIs, integrates changes, and decides when the milestone is done.
- Workers stay within assigned scope and files. Ask the driving agent to resolve
  shared-contract changes; do not edit another worker's files or revert their work.
- Respect plan dependencies. Independent tasks can proceed in parallel after
  their shared contracts are agreed. Do not spawn additional agents unless the
  user or driving agent explicitly delegates that authority.
- Shared-workspace builds can temporarily fail while another worker edits. Report
  the failing file/diagnostic to its owner; do not mask or work around unfinished
  changes with unrelated fixes.
- Hand off: task/scenarios covered, changed APIs/files, test commands and actual
  results (including the initial failure when observed), and remaining gaps.
- Use an independent review for substantive milestone work. Review spec and
  scenarios as well as code and tests; tests can share an implementation mistake.

## Project boundaries

- Keep Core independent of Godot. Target small, synchronous, deterministic game
  reducers and the supported immutable data shape; do not build a general C# prover.
- Human-owned game laws, domains, and coverage configuration define requirements.
  Do not weaken them to fix a failing game. Verifier unit/integration tests are
  implementation work and should evolve to cover legitimate behavior changes.
- A focused test or case replay does not establish a full-suite pass. Never label
  incomplete verification as passed or claim checks that were not run.
- Follow PLAN for implemented and accepted behavior; do not assume an unchecked
  task's deliverables are already available or verified.

## Commands

```sh
dotnet build GodotLaws.sln --configuration Release
dotnet test GodotLaws.sln --configuration Release
dotnet test tests/GodotLaws.Core.Tests --filter FullyQualifiedName~TestName
```

On NixOS, prefix commands with
`nix shell nixpkgs#dotnet-sdk_8 --command` when `dotnet` is not on PATH.
See README for prerequisites. No Godot editor is needed for Core/CLI tests.
