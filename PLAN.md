# Release plan

Product behavior is defined in [SPEC.md](SPEC.md); APIs in
[docs/contracts.md](docs/contracts.md); scenarios in [docs/behaviors.md](docs/behaviors.md).

## R01 — Standalone public preview

- [x] Prepare tool source, addon, tests and instructional fixtures with Apache-2.0 licensing.
- [x] Provide a fresh-clone and release-only guide and portable agent skill.
- [x] Build and test a versioned archive, including initialization, bug replay,
  full-suite verification and managed-only updates outside the checkout.
- [x] Review public contents and installation independently before publishing.

## Follow-up

- [ ] Migrate from the end-of-support .NET 8 baseline and validate generated games and editor integration together.
- [ ] Validate Windows and macOS process lifecycle and Godot editor behavior.
- [ ] Evaluate NuGet / Asset Library distribution after preview feedback.

Do not infer platform acceptance from a workflow definition or a passing focused case.

Release validation: 230 .NET tests and eight Python integration-helper tests
passed on Linux. Extracted-bundle acceptance passed, including the 36-case
tutorial and 472-case Combat fixture. The corrected generated update guidance
was checked with 23 initialization tests. Interactive editor and other-machine
acceptance remain separate. See the public release page for published assets.
