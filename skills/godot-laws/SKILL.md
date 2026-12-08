---
name: godot-laws
description: Install and use Godot Laws to verify deterministic C# game rules, author finite laws and bounded traces, inspect coverage, and replay counterexamples. Use for Godot Laws integration and game-rule verification, not as evidence of rendering or input correctness.
---

# Godot Laws

Use the project's installed `.godot-laws/tool/GodotLaws.Cli.dll` when present.
For installation, updates, or missing prerequisites, read
[the how-to](references/how-to.md). Obtain the pinned public release or build a
fresh clone; do not assume sibling game repositories or a developer checkout.
The preview needs the .NET 8 SDK; runtime migration and non-Linux acceptance
remain pending. The skill does not bundle an executable in its own directory.

Read the game's `AGENTS.md` and requirements before changing rules. Keep the
reducer deterministic and independent of Godot; pass time/random state as inputs.
Laws, domains, declared trace depths, configuration and protected build inputs
are human-owned requirements. Author or change them only within the user's
explicit scope. Never weaken them to make an implementation repair pass.

For law authoring, read [authoring guidance](references/authoring.md) and the
[API contract](references/contracts.md). Prefer independently specified expected
results; a passing assertion that repeats the implementation can share its bug.
Use small meaningful finite domains and bounded traces. Inspect growth before
execution; do not silently shrink coverage after a budget warning.

Run from the game's root:

```sh
dotnet .godot-laws/tool/GodotLaws.Cli.dll inspect --format json
dotnet .godot-laws/tool/GodotLaws.Cli.dll verify --require-full-suite --format json
```

`inspect` builds and invokes domain providers but does not run laws. Its `ready`
status is not verification. Neutral initialization intentionally reports
`EmptySuite` until requirements are added.

On failure, retain the JSON report and stable case token. Explain the concrete
counterexample, add a focused regression test, repair the implementation, replay
the original token, then run the unchanged full suite:

```sh
dotnet .godot-laws/tool/GodotLaws.Cli.dll verify --case '<stable-case-id>'
dotnet .godot-laws/tool/GodotLaws.Cli.dll verify --require-full-suite --format json
```

A stale token is an error. A passing focused replay is one case, not a full-suite
pass. Exit codes: 0 passed selected scope, 1 law failure, 2 error, 3 incomplete.
Require exit 0, `outcome: passed`, suite scope, and
`coverage.fullSuiteExhausted: true` for full verification. Report checked cases
and remaining boundaries; never claim universal correctness or graphical testing
from a law report. Missing/malformed JSON is infrastructure failure.

Update using the **new release's** CLI, not the old copy installed in the game.
Managed-file conflicts need inspection; do not delete the manifest to force an
update. Preserve game-owned files and intentional deletions. Rebuild and restart
Godot after addon updates, then verify the full suite again.
