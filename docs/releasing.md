# Maintaining a release

Keep VERSION, Directory.Build.props Version, WorkerProtocol.ToolVersion and the
release links/notes in sync. Update the portable skill references when changing
its source guides. Use a fresh checkout and review source and artifact contents.
Do not add consumer games, verification outputs, screenshots, interviews, local
machine paths, credentials, or desktop-management tools to this repository.

Run:

```sh
dotnet build GodotLaws.sln -c Release
dotnet test GodotLaws.sln -c Release --no-build
python3 scripts/acceptance.py
python3 scripts/package_release.py
python3 -m zipfile -e dist/godot-laws-0.1.0-preview.1.zip /absolute/path/to/empty-extraction
python3 /absolute/path/to/empty-extraction/scripts/release_smoke.py --tool /absolute/path/to/empty-extraction
```

The package builder copies an explicit DLL payload, templates, public docs and
skill; it omits PDBs, apphosts, build directories, and test results. Review ZIP
entries and scan its contents before publishing. The smoke uses temporary games,
the extracted CLI and SDK/NuGet; it never references tool source projects.
It checks neutral rejection, the documented law, failure/fix replay, full-suite
gates, root Godot project compilation, managed updates and Combat initialization.
It does not launch Godot or establish graphical acceptance.

Run independent contract/public-content review. Commit the reviewed source, tag
that exact commit, and publish the ZIP and SHA256SUMS as release assets. Mark
preview versions as prereleases. Never replace assets for an existing release:
fix problems in a new version. After publication, download the public archive
and compare its checksum; verify a public clone can build without sibling repos.

The Verify workflow runs tests and release smoke across Linux, Windows and
macOS. Workflow results supply headless evidence only. The manual Package workflow
produces checked artifacts for a selected commit; a maintainer publishes a release
only after reviewing the results. No workflow automatically publishes on every push.
