# v0.1.0-preview.1

First public preview of Godot Laws: a finite-domain verifier for deterministic
C# game rules, with bounded traces, coverage inspection, stable case replay,
neutral/Combat initialization, managed updates, and a Godot editor dock.

The release includes a portable framework-dependent CLI bundle, standalone
how-to, agent skill with references, and an executable release acceptance check.
The repository includes tool tests and small instructional fixtures.

Requires the .NET 8 SDK (8.0.400+ in the 8.0 series); Godot integration targets
Godot 4.6.3 .NET. Linux is the initial validation target. Windows/macOS and
interactive editor acceptance on another machine are not established by this
release's headless checks. .NET 8 is end-of-support; migration to a supported
runtime remains required before a stable release.

Download the ZIP and SHA256SUMS together. Follow docs/how-to.md in the archive.
No NuGet tool installation or Godot Asset Library listing is provided yet.
