# Optional Godot C# smoke fixture

This fixture is copied into a private temporary directory by
[`scripts/godot_smoke.py`](../../scripts/godot_smoke.py). It is deliberately absent
from the normal repository solution: Godot and native export templates are not
prerequisites for Core/CLI verification.

`Main._Ready()` reads battery 42 from the separate Core assembly, prints a fresh
per-run token, and requests a clean exit. The runner requires that marker, exit 0,
and clean logs. The display title intentionally differs from the C# assembly name
so deleting `project/assembly_name` reproduces a detectable loading error while
the unchanged ordinary Core test still passes.

The script creates the root `GodotSmoke.sln`, performs ordinary Debug and
ExportRelease builds with restore, and exports using a checksum-verified official
Godot 4.6.3 .NET Linux template. It audits exact game/runtime payload paths and
launches the exported binary headlessly from its own directory. No installed-editor
`--main-pack` fallback is counted as exported-runtime acceptance.

See the [integration recipe](../../docs/godot-integration.md) for invocation,
prerequisites, negative cases, and the limits of this evidence. This smoke test is
separate from law verification and says nothing about graphical usability or
native Windows/macOS launch.
