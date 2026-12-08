# Headless verification gate

In an initialized game, obtain its pinned release, verify the checksum, extract
it, then run the **newly extracted CLI** with `update --project-dir <game>` to
restore managed binaries using the committed manifest. See [installation and
updates](how-to.md). If the game has no installation yet, initialize deliberately
and review the generated requirements/layout before adopting the CI gate.

Run from the game root:

```sh
dotnet .godot-laws/tool/GodotLaws.Cli.dll verify --require-full-suite --format json > verification.json
```

Preserve the exit code and retain the report even on failure. Build/law logs go
to stderr. A focused replay is not this gate; timeout is incomplete (exit 3).
Review laws, domains and configuration separately from implementation changes.

The public repository's Verify workflow checks the verifier and extracted
release on Linux, Windows and macOS. A workflow definition is not evidence of
successful execution. These checks compile a Godot C# fixture but do not launch
the editor or establish input/rendering acceptance on any platform.
