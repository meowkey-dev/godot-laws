# Godot Laws

Finite-domain verification for deterministic C# game rules, with a CLI and a
Godot editor dock. Declare laws and bounded action traces; get concrete
counterexamples and stable case IDs when a rule fails.

**Preview:** Linux is the initial validation target. This version requires the
.NET 8 SDK (8.0.400 or newer in the 8.0 series) and targets Godot 4.6.3 .NET.
.NET 8 reached end of support on November 10, 2026; a supported-runtime migration
is pending. This preview preserves the existing runtime contract for evaluation.
See the [Microsoft lifecycle notice](https://devblogs.microsoft.com/dotnet/dotnet-8-9-end-of-support/).
Windows/macOS testing and graphical acceptance on your machine remain separate.

## Start here

1. Download the ZIP and `SHA256SUMS` from the
   [v0.1.0-preview.1 release](https://github.com/meowkey-dev/godot-laws/releases/tag/v0.1.0-preview.1),
   or clone this repository and build it.
2. Follow the [how-to guide](docs/how-to.md) for installation, your first law,
   bug replay, updates, and a different-machine checklist.
3. Give your coding agent the [Godot Laws skill](skills/godot-laws/SKILL.md).
   The entire skill directory is portable; installation is covered in the guide.

The release ZIP contains the CLI DLLs, addon/templates, documentation, and agent
skill. It needs a .NET SDK to build your laws; no Godot editor is needed for
headless verification. Use Godot's **.NET** edition for the editor addon.

## Build from a fresh clone

```sh
git clone https://github.com/meowkey-dev/godot-laws.git
cd godot-laws
git checkout v0.1.0-preview.1
dotnet build GodotLaws.sln -c Release
dotnet test GodotLaws.sln -c Release --no-build
dotnet publish src/GodotLaws.Cli -c Release -p:UseAppHost=false -o dist/tool
```

Then run `dotnet /absolute/path/to/dist/tool/GodotLaws.Cli.dll --help`.
On NixOS, use `nix shell nixpkgs#dotnet-sdk_8 --command` before .NET commands
when the required SDK is not installed. Python 3 is used only by packaging and
acceptance scripts, not by the verifier.

## What verification means

A full-suite pass exhausts the declared finite domains and bounded traces. It
is not a proof of all reachable game states, arbitrary C#, engine physics,
rendering, input, or unbounded sessions. Laws and domains are trusted code;
worker supervision provides timeouts, not a security sandbox.

Human-owned requirements, domains, trace depths, and configuration must not be
weakened to repair game code. A focused replay cannot replace a full-suite pass.

## Documentation

- [How-to and troubleshooting](docs/how-to.md)
- [Authoring meaningful laws](docs/game-authoring.md)
- [Verification and repair workflow](docs/game-development.md)
- [CI gate](docs/ci.md)
- [Public API contracts](docs/contracts.md), [specification](SPEC.md), and [scenarios](docs/behaviors.md)
- [Instructional fixtures](samples/README.md)
- [Optional Godot integration checks](docs/godot-integration.md)
- [Release maintenance](docs/releasing.md)

Licensed under [Apache-2.0](LICENSE).
