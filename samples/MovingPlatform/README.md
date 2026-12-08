# Moving-platform timing and coverage fixture

This standalone deterministic fixture exercises coverage growth and temporal
boundaries. It has no
Godot scene, rendering, gravity, vertical jumping, collision, or landing.

## Behavior and API

`MovingPlatform.Core.Frame(CycleTick, PlatformX, RiderX, Riding)` is an immutable
stored-property record. `PlatformCycle.Step(Frame, Input)` accepts valid reachable
states and the declared `Idle`/`Jump` inputs. There is no clock or random state.
Each input advances exactly one tick:

- Platform positions follow the eight-phase cycle `0,1,2,3,4,3,2,1`, then repeat.
- An attached idle rider is carried by the platform's displacement that tick.
- Jump detaches **before** carry, leaving RiderX unchanged on that tick.
- A detached rider remains at its horizontal coordinate, even if the platform
  returns underneath it. This deliberately isolates carry/detachment timing.

Acceptance scenarios:

- **MP-A:** Given an attached rider immediately before or after a reversal,
  when idle advances one tick, both move by the same signed displacement.
- **MP-B:** Given an attached rider moving in either direction, when jump occurs,
  the platform advances and the rider detaches without receiving that tick's carry;
  further idle/jump inputs do not reattach it.
- **MP-C:** Given phase zero and an attached rider, when eight idle ticks occur,
  every intermediate position matches the explicit sequence and the whole state
  returns to its initial value.

## Human-owned laws and coverage

[CycleLaws](Game.Laws/CycleLaws.cs) owns the initial requirements and domains.
Do not reduce them to repair the implementation. Four explicit attached fixtures
start at phases 0, 3, 4, and 7, covering either side of both reversals. They do not
use the implementation to construct expected values. Local law assertions use
departure direction, exact carry, and a position table; the implementation computes
the destination from the next phase. Unit tests separately assert concrete ticks
and a complete period. Independent review is still necessary: similar oracles
can share a mistake.

| Law | Declared domain | Required cases |
| --- | --- | ---: |
| SingleStep | Four states × two inputs | 8 |
| ShortTrace | Four states × both inputs, lengths 0 through 3 | 60 |
| LongTrace | Four states × both inputs, lengths 0 through 12 | 32,764 |
| Whole suite | All three laws | 32,832 |

Trace counts are `4 × (1 + 2 + … + 2^depth)`. The long law checks about 546 times as many
cases as the short law (32,764 / 60 ≈ 546.1); this compares the same initial states
and alphabet at different bounds, not different gameplay requirements. Short
boundary fixtures expose reversal and detachment bugs without waiting many ticks
to reach them. Longer paths additionally exercise complete periods and action
ordering. Neither proves arbitrary states, trace lengths, or real platform physics.
One case is one state/sequence, not the number of reducer calls inside it.

## Commands and limit comparison

From the repository root:

```sh
dotnet test samples/MovingPlatform/Game.Tests -c Release
dotnet run --project src/GodotLaws.Cli -c Release -- verify --config samples/MovingPlatform/godot-laws.json --require-full-suite --format json
dotnet run --project src/GodotLaws.Cli -c Release -- inspect --config samples/MovingPlatform/godot-laws.json --format json
dotnet run --project src/GodotLaws.Cli -c Release -- inspect --config samples/MovingPlatform/godot-laws.default-cap.json --format json
```

The ordinary config explicitly sets traceDepth 12. The comparison config omits
limits and therefore uses the CLI's depth cap 8. At that cap only 2,044 of the long
law's declared 32,764 cases fit. Required coverage remains unchanged; verification
cannot report a passing full suite. Inspection should warn about the cap without
running any law. An inspection-ready result means domains and estimates were
prepared, not that these gameplay laws passed.
