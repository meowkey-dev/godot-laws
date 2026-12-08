# Use Godot Laws in a C# game

This guide works with a downloaded release or a fresh public clone. No existing
local game, agent conversation, or developer-machine directory is required.

## Prerequisites

- .NET **8 SDK**, 8.0.400 or newer in the 8.0 series, on PATH. A runtime alone
  cannot build law projects. Check `dotnet --list-sdks` and `dotnet --list-runtimes`.
- Godot **4.6.3 .NET** for creating/building a game and using the addon.
- Network access to NuGet for the first restore, or an appropriate package cache.
- Python 3 only if running the optional automated release acceptance script.

This preview retains .NET 8, which reached end of support on November 10, 2026.
Migration is tracked before a stable release; see
[Microsoft's notice](https://devblogs.microsoft.com/dotnet/dotnet-8-9-end-of-support/).
Linux is the initial validation target. The DLL package is platform-neutral,
but that does not establish Windows/macOS or Godot editor acceptance.
Commands below use shell-style paths; in PowerShell use your actual Windows paths.

## Obtain the tool

Download `godot-laws-0.1.0-preview.1.zip` and `SHA256SUMS` from
[the release](https://github.com/meowkey-dev/godot-laws/releases/tag/v0.1.0-preview.1).
Verify the ZIP's SHA-256 against that file, then extract the **whole ZIP** into a
permanent tool directory. Keep `Templates/` next to the DLLs.

On Linux, with both files in the current directory:

```sh
sha256sum -c SHA256SUMS
unzip godot-laws-0.1.0-preview.1.zip -d godot-laws-tool
```

On macOS use `shasum -a 256 -c SHA256SUMS`; in PowerShell use
`Get-FileHash .\godot-laws-0.1.0-preview.1.zip -Algorithm SHA256` and compare the
printed hash, then `Expand-Archive .\godot-laws-0.1.0-preview.1.zip .\godot-laws-tool`.
Checksums detect mismatched downloads; they are not independent signatures.

Alternatively, build a fresh clone:

```sh
git clone https://github.com/meowkey-dev/godot-laws.git
cd godot-laws
git checkout v0.1.0-preview.1
dotnet publish src/GodotLaws.Cli -c Release -p:UseAppHost=false -o dist/tool
```

In the commands below, `/absolute/path/to/tool` means the extracted ZIP directory
or the clone's `dist/tool` directory. Confirm the tool launches:

```sh
dotnet /absolute/path/to/tool/GodotLaws.Cli.dll --help
```

## Install into a game

Create a Godot .NET project and its C# project first (for example, attach a C#
script and build). Its directory must contain `project.godot` and exactly one
root `.csproj` using `Godot.NET.Sdk`. Keep a checkpoint of an existing game before
initialization so the project-file edits can be reviewed.

```sh
dotnet /absolute/path/to/tool/GodotLaws.Cli.dll init --project-dir /absolute/path/to/game
```

Initialization adds:

- `Game.Core/`: engine-independent rules.
- `Game.Laws/`: human-owned requirements and finite domains.
- `Game.Tests/`: ordinary xUnit tests.
- `.godot-laws/tool/` and `.godot-laws/manifest.json`: managed tool and manifest.
- `addons/godot_laws/`: managed Godot dock.
- `godot-laws.json`, `GODOT_LAWS.md`, and a section in `AGENTS.md`.

It adjusts the root C# project to reference Core and exclude nested sources from
its compile glob. Existing conflicting paths cause an explicit error; initialization
does not merge an established `Game.Core`/`Game.Laws` layout automatically. Resolve
those layout choices deliberately rather than deleting existing requirements.

The default starter has **no laws**. From the game directory, this intentionally
returns exit 2 with `EmptySuite` until you add a real requirement:

```sh
dotnet .godot-laws/tool/GodotLaws.Cli.dll verify --require-full-suite --format json
```

For a disposable working demonstration instead, select `--template combat` on
fresh initialization. It includes example requirements and 472 declared cases;
those requirements become game-owned. Do not use a passing example as evidence
about your own gameplay.

## Write and run your first law

For a neutral starter, agree this rule: for nonnegative HP and damage, damage
reduces HP by that amount, stopping at zero. The tutorial covers values 0–5
inclusive for each input: **36 cases**. Adding this initial requirement is an
intentional authoring step; it does not authorize later weakening of it.

Create `Game.Core/Health.cs`:

```csharp
namespace Tutorial;

public static class Health
{
    public static int Damage(int hp, int damage) => hp - Math.Min(hp, damage);
}
```

Create `Game.Laws/HealthLaws.cs`:

```csharp
using GodotLaws.Core;
using Tutorial;

public static class HealthLaws
{
    [Law("damage removes HP and stops at zero")]
    public static bool DamageMatchesRule(
        [IntRange(0, 5)] int hp,
        [IntRange(0, 5)] int damage)
        => Health.Damage(hp, damage) == Math.Max(0, hp - damage);
}
```

From the game directory:

```sh
dotnet .godot-laws/tool/GodotLaws.Cli.dll inspect --format json
dotnet .godot-laws/tool/GodotLaws.Cli.dll verify --require-full-suite --format json
```

Inspection should report `ready`, `lawsExecuted: false`, and 36 required cases.
Verification should exit 0, report `outcome: passed`, and set
`coverage.fullSuiteExhausted: true`, with 36 checked cases. Inspection is not a pass.
This law says nothing about negative inputs, overflow, or values outside its domain.
For sequence-dependent rules use bounded trace laws; read the
[authoring guide](https://github.com/meowkey-dev/godot-laws/blob/main/docs/game-authoring.md).

## Find a bug and replay the fix

In this tutorial's disposable implementation, change only the expression in
`Health.Damage` to `hp + damage`. Keep the law and configuration unchanged:

```sh
dotnet .godot-laws/tool/GodotLaws.Cli.dll verify --require-full-suite --format json > failure.json
```

The command should exit 1. Save `laws[0].counterexample.stableCaseId` from the
JSON report (a token starting with `glc1.`). Substitute that whole token below:

```sh
dotnet .godot-laws/tool/GodotLaws.Cli.dll verify --case '<stable-case-id>'
```

The replay should also fail. Restore the original implementation, replay the
**same token**, and then run the full suite again:

```sh
dotnet .godot-laws/tool/GodotLaws.Cli.dll verify --case '<stable-case-id>'
dotnet .godot-laws/tool/GodotLaws.Cli.dll verify --require-full-suite --format json
```

The replay now passes one case; only the final full run establishes all 36 cases.
Changing laws, domains, or protected build inputs can make old IDs stale; that is
an error, not successful reproduction. Preserve the failure report before repair.
For real bugs add a focused regression test before fixing the implementation.

## Use the Godot dock

Build the root game `.csproj` in Debug, then open Godot and enable **Godot Laws**
under **Project Settings → Plugins**. The dock's **Run Laws** uses the installed
CLI; source navigation is best-effort when debug symbols are available. Rebuild
and restart the editor after addon updates. Keep input, rendering, and gameplay
checks separate from law results. The tutorial adds rules, not a playable scene.

## Give the skill to an agent

The release and clone both contain `skills/godot-laws/`. Copy the **entire folder**
(including `references/`) into your agent's skill directory, or point an agent
directly at its `SKILL.md`. For Codex's usual user skill directory:

```sh
mkdir -p ~/.codex/skills
cp -R /absolute/path/to/release-or-clone/skills/godot-laws ~/.codex/skills/
```

If you use a custom Codex home, use its `skills` directory instead. Check for an
existing skill before copying; review an update rather than nesting or overwriting
an unrelated folder. Start a new agent session after installation. Other agents
can read `SKILL.md` directly; the CLI and generated `AGENTS.md` are agent-agnostic.

Example task:

> Read the Godot Laws skill and this game's AGENTS.md. Implement the agreed health
> behavior. Preserve laws and coverage configuration. Run the full verification
> suite and report its exit code, scope, outcome, and checked-case count.

The skill's references travel with it, so it works outside the clone. Installing
it does not install the CLI; obtain the release or build the clone as above.

## Update an existing installation

Extract the new release into a **new** directory, then run its CLI:

```sh
dotnet /absolute/path/to/new-tool/GodotLaws.Cli.dll update --project-dir /absolute/path/to/game
```

Running the game's old installed tool only reinstalls its old bytes. Update
preserves game-owned code, laws, tests, configuration, guidance, and intentional
deletions. Edited managed files produce conflicts instead of being overwritten.
Keep the manifest with the game; it records hashes needed for safe updates.
After updating, rebuild, restart Godot, and run the unchanged full suite.

For a fresh game clone whose tool binaries are ignored, obtain the pinned release
and run `update` if its manifest is committed. If no installation exists, run
`init`; pre-existing human scaffold paths can conflict, so commit the manifest
when committing an initialized game. Treat addon/tool updates as reviewed changes.

## CI and troubleshooting

Use `verify --require-full-suite --format json` as the gate and preserve its exit
code. Exit 0 means the selected scope passed; with this flag it must be the full
suite. Exit 1 means a law failed; exit 2 is configuration/build/discovery/infrastructure
error; exit 3 is incomplete verification. No JSON or malformed JSON is an error.
See the [CI guide](https://github.com/meowkey-dev/godot-laws/blob/main/docs/ci.md).

- **SDK/runtime missing:** install the .NET 8 SDK and check PATH; .NET 10 alone
  does not supply the .NET 8 runtime required by this preview.
- **Templates missing:** extract the complete release, not just its DLLs.
- **EmptySuite:** add meaningful laws; there is no allow-empty bypass.
- **Conflict:** inspect the named existing file or managed-file modification.
  Do not delete laws or the manifest just to suppress the conflict.
- **Incomplete:** inspect case/depth/time budgets. Do not lower requirements to
  turn an incomplete run green; review the intended coverage and resources.
- **Godot plugin missing/broken:** use the .NET edition, build the root project,
  and restart. A successful headless law run does not prove editor integration.
- **Stale case:** retain the old evidence and review the protected-input changes.

## Test on a different machine

Use only the published ZIP or a fresh tagged clone. Record OS/architecture, SDK,
Godot version, release version, and any failing command. Complete these checks:

1. Verify the archive checksum (release route) or check out the release tag (clone route).
2. Initialize a disposable Godot C# project; observe the expected empty-suite error.
3. Follow the 36-case tutorial, including failing replay, repaired replay, and full pass.
4. Build the game, enable the dock, and confirm it shows the same law result.
5. Run update from the extracted tool and confirm your human-owned files are preserved.

For automated headless installation/replay/update checks, the release also includes:

```sh
python3 /absolute/path/to/tool/scripts/release_smoke.py --tool /absolute/path/to/tool
```

It creates temporary games and leaves your projects untouched. It builds the
root Godot C# project through NuGet but does not launch the editor or establish
visual acceptance. From a clone, use the repository's script against its published
`dist/tool` (plain `dotnet publish` does not copy scripts):

```sh
python3 scripts/release_smoke.py --tool dist/tool
```
