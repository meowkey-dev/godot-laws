# Godot C# integration smoke recipe (T28)

Rule tests and Godot Laws check game logic; they do not establish that Godot loaded
its C# scene or packaged the .NET runtime. This optional Linux recipe demonstrates
those checks independently, using a small disposable project. See the [integration scenarios](behaviors.md#godot-c-integration-recipe-t28).

## Build the project that Godot will load

Keep the root Godot `.csproj` next to `project.godot`. Set
`[dotnet] project/assembly_name` explicitly to the assembly/project name and keep
the matching `.sln` in the project root for this recipe. Godot documents both
[assembly naming and solution location](https://docs.godotengine.org/en/4.6/classes/class_projectsettings.html#class-projectsettings-property-dotnet-project-assembly-name).
A custom solution directory is possible; this worked fixture deliberately uses
the ordinary root layout.

Use an engine-independent Core project for game rules, referenced by the root
Godot project. Exclude nested Core, Laws and Tests sources from the root project's
implicit C# compile glob. Keep disposable test harnesses outside the game root;
a harness under `TestResults` can accidentally become game code without a matching
Compile exclusion. The smoke fixture uses an external temporary directory.

Development scene loading uses a Debug build. ExportRelease is a different build
configuration. Run normal restore/build when changing configuration or after a
runtime-targeted export; a preceding successful build does not make `--no-restore`
safe with assets produced for another configuration/runtime. Preserve the actual
build logs and use explicit project paths.

A reliable scene smoke assertion comes from the scene's C# callback after it calls
Core and checks its result. Require the expected marker, clean process completion
and no engine error diagnostics. A process that exits zero without running the
callback must fail this check. In a real game, use a game-owned smoke mode that
exercises the intended scene setup and exits; do not print its success marker from
a wrapper before loading the scene.

## Run the worked example

Prerequisites: Python 3, .NET 8 SDK, Godot 4.6.3 .NET, and matching official .NET
Linux x86_64 export templates. Ordinary Godot Laws Core/CLI tests still do not
require Godot. Nothing in this recipe installs system packages or starts a desktop.

The script uses a caller-supplied project-local template cache. Supply your own cache directory:

```sh
python3 -m unittest discover -s scripts/tests -p 'test_godot_smoke.py'
python3 scripts/godot_smoke.py run \
  --template-cache /absolute/path/to/template-cache \
  --output-dir TestResults/godot-smoke
```

The cache contains the official `templates.tpz`, release `SHA512-SUMS.txt` and
extracted `linux_release.x86_64`. The runner checks the cached manifest and archive against a pinned official
release SHA512 digest, then compares the extracted template with the archive
member. This verifies the selected template, not every file in an arbitrary cache.
Obtain these files from
the [official 4.6.3 release](https://github.com/godotengine/godot-builds/releases/tag/4.6.3-stable).

Use a new output directory for each run: the runner refuses to overwrite one.
It copies [the fixture](../samples/GodotSmoke) outside the repository, creates its
root solution, runs Core tests, builds Debug, and checks actual headless C# scene
execution. It deliberately removes the assembly setting and reruns the unchanged
Core tests alongside the failing scene check. ExportRelease is built with normal
restore and the Linux preset is generated with the verified custom template.

The runner also removes the root solution in its isolated copy, checks preflight
rejection, and invokes the real exporter into a separate negative output directory.
It later removes the game assembly and native CoreCLR library independently to
check audit rejection, restoring and checking the exact file bytes afterwards.

The audit is specific to this fixture, not a generic game packager. It requires:

- `GodotSmoke.x86_64` (executable x86_64 ELF) and `GodotSmoke.pck` (PCK header).
- Under `data_GodotSmoke_linuxbsd_x86_64/`: `GodotSmoke.dll`, `Game.Core.dll`,
  `GodotSharp.dll`, `GodotSmoke.runtimeconfig.json`, `GodotSmoke.deps.json`,
  `System.Private.CoreLib.dll`, `libcoreclr.so`, `libhostfxr.so`, `libhostpolicy.so`.
- Nonempty regular payload files, self-contained runtime metadata and a linux-x64
  dependency target. These checks do not validate every assembly's semantics.

To repeat just the artifact audit on a retained export:

```sh
python3 scripts/godot_smoke.py audit --directory TestResults/godot-smoke/export
```

Adapt the exact expected names to your own game's assembly/dependency layout;
do not accept any recursively discovered DLL as a substitute for the required
file. `run` also launches the actual exported ELF from its export directory and
requires a fresh C# callback marker. It does not substitute the installed Godot
editor running a PCK for the bundled runtime launch.

Logs and `summary.json` are retained in the selected output directory. The summary
separately reports scene, export, native execution and negative checks. It is not
a Godot Laws verification report and claims no law coverage. Record the actual results on your machine.

## Export evidence has limits

Godot export requires a configured preset and matching templates; see the
[4.6 export instructions](https://docs.godotengine.org/en/4.6/tutorials/export/exporting_projects.html)
and [Linux export layout](https://docs.godotengine.org/en/4.6/tutorials/export/exporting_for_linux.html).
For this self-contained .NET fixture, a nonempty executable/PCK alone is not
sufficient: the artifact must also contain the game and Core assemblies, Godot's
managed API, runtime metadata and native .NET runtime. Audit a freshly created
output, not an old directory whose files might conceal a failed export.

A file audit checks named payload presence and basic consistency; it cannot prove
that arbitrary nonempty binaries execute correctly. Headless scene loading checks
engine integration, not rendering or input. A native export launch is further
host-specific evidence. In particular, an upstream Linux executable may need a
compatible ELF loader/native libraries on NixOS; running with the installed Godot
editor is not acceptance of that standalone executable. Keep this limitation
explicit rather than silently installing a runtime or rewriting the artifact.

Graphical gameplay acceptance remains separate: record actual interactions and outcomes.
Linux checks do not establish native Windows/macOS launch, installer correctness,
signing, notarization, or gameplay quality.
