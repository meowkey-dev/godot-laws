# Authoring quality: a small green suite can still be weak

This runnable, Godot-free scout example demonstrates weak oracles, invalid
premises, and vacuous assertions. Its deliberate mistakes are educational fixtures.

## Sample requirements

The board has three numbered cells, 0–2. Bit masks use those cell indices. The only
action is `Scout(target)`; there is no movement, collection, damage, or trace law.

- `NewGame` produces the complete world `(Battery=42, Cargo=0, Position=0,
  RevealedMask=1, DangerMask=2, Phase=Running)`: cell zero is revealed and safe;
  cell one contains the single danger.
- Complete public observation contains battery, cargo, position, revealed mask,
  known danger mask, published total danger count, and phase. Initially these are
  `(42, 0, 0, 1, 0, 1, Running)`. Hidden target danger is not individually public.
- `Restart` restores that entire initial world and public observation regardless
  of prior progress. Its expectation must not call `NewGame`.
- Scouting requires Running, at least two battery, an in-bounds target, and a target
  not yet revealed. A valid preview is exactly `(true, target, 2,
  "Scout an unrevealed cell")`. An invalid preview is exactly `(false, target, 0,
  "Scouting unavailable")`. Preview must not inspect hidden target danger.
- A valid scout subtracts two battery and reveals exactly the target. Every other
  field is preserved. An invalid scout preserves the complete world. No action
  changes cargo, position, danger layout, or phase.

Fixture validity is an explicit sample premise: battery is 0–42 inclusive,
cargo is nonnegative, position is 0–2 inclusive, both masks are 0–7 inclusive,
and phase is a declared value (`Running` or `Finished`). These structural bounds
do not establish that a fixture is reachable. The hidden-world comparison also
requires a valid scout in both worlds and different secret truth at that target.

The pure implementation is [ScoutRules.cs](Game.Core/ScoutRules.cs). Requirements,
fixtures and the default law suite are in [AuthoringLaws.cs](Game.Laws/AuthoringLaws.cs).
Independent expected records are literals in the law/test layer, not production
initializers or copied production constants.

## Run from the repository root

```sh
dotnet build src/GodotLaws.Cli --configuration Release
dotnet test samples/AuthoringQuality/Game.Tests --configuration Release
dotnet src/GodotLaws.Cli/bin/Release/net8.0/GodotLaws.Cli.dll inspect --config samples/AuthoringQuality/godot-laws.json --format json
dotnet src/GodotLaws.Cli/bin/Release/net8.0/GodotLaws.Cli.dll verify --config samples/AuthoringQuality/godot-laws.json --require-full-suite --format json
```

The correct default suite has **7 laws and 12 declared cases**. Inspection does not
execute these laws; full verification must separately report exhaustion. Tests
also run deliberately bad, test-only implementations through the actual executor.
To see only these contrasts:

```sh
dotnet test samples/AuthoringQuality/Game.Tests --configuration Release --filter FullyQualifiedName~AuthoringContrastTests
```

## What the contrasts demonstrate

[AuthoringContrastTests.cs](Game.Tests/AuthoringContrastTests.cs) contains the only
mutants; the default `Game.Laws` assembly does not reference them.

1. Battery **41** is the wrong initializer. Restart calling the same bad initializer
   still passes `Restart(previous) == NewGame()`. Two independent complete-state
   requirements fail: initialization and restart. The correct production battery
   remains 42; tests expect the mutant verification results to fail.
2. Two worlds swap danger between unrevealed cells one and two. Their **complete**
   public observations agree, their target truth differs, and scouting that target
   is valid. The strict law asserts this premise with `&&`; it does not return true
   when the pair is invalid. A preview that reads hidden danger produces different
   messages and fails the named witnesses.
3. A bad pair with battery 41 in only one world is publicly distinguishable. A weak
   `observations differ || previews equal` guard returns true for every candidate,
   while there are **zero applicable witnesses**. The strict premise rejects it;
   the exact expected witness count of two rejects the bad fixture collection.

## Coverage notes

| Law | Declared cases | What those cases establish |
| --- | ---: | --- |
| `Initialization` | 1 | Complete independently specified initial world/public record |
| `Restart` | 2 | Same independent reset expectation from one reachable and one synthetic state |
| `HiddenPreview` | 2 | Explicit valid premise and preview equality for targets 1 and 2 |
| `CandidatePreview` | 4 | Targets 0–3; only targets 1 and 2 are applicable witnesses |
| `ApplicableWitnesses` | 1 | Exactly four candidates, exactly two applicable witnesses |
| `ReplayedFixture` | 1 | NewGame followed by Scout(2), checked against an independent result |
| `SyntheticFixture` | 1 | Terminal/resource boundary rejects scouting unchanged |

`CandidatePreview` is an ordinary Boolean implication. Target zero is already
revealed; target three is out of bounds. These two cases return true before any
preview comparison. **Four enumerated candidates do not mean four substantive
information-leak checks.** The strict two-witness law repeats the meaningful pairs;
adding its counts does not create additional independent worlds.

The reachable fixture actually executes `NewGame` then `Scout(2)`. Its expected
world is `(40, 0, 0, 5, 2, Running)`, with public record `(40, 0, 0, 5, 0, 1, Running)`.
This proves this one fixture is produced by that history under the current reducer;
it is not a general reachability proof. The synthetic fixture
`(1, 7, 2, 7, 4, Finished)` is hand-constructed. Cargo seven and Finished cannot be
reached through this sample's only action. It deliberately tests reset and terminal
boundaries without claiming a playable history.

Observation equivalence uses production `Observe`. Independently expected initial
and replayed observations, and tests that change each public field, provide focused
protection; they do **not** prove arbitrary projection correctness. These laws do
not cover all hidden worlds, all action histories, player deductions, UI behavior,
balance, or arbitrary initial resource values. There are **no trace laws** here.
Reachability evidence, oracle independence, applicability, and declared counts are
separate facts; this sample does not compute a completeness score.
