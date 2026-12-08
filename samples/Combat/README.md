# Combat verification exercise

This deliberately small game model has player/enemy health from 0 through 3,
three actions, and declarative events. Rejected actions preserve state and emit
`Rejected`. Game.Core has no dependency on Godot or the verifier.

Game.Laws is human-owned. Its four laws cover 472 cases: 16 damage cases,
48 dead-player cases, 48 health-bound cases, and 360 traces through depth 3.
The trace law starts with living characters and catches a death followed by an
illegal attack. Domains and law limits are requirements, not knobs to turn down
when fixing game code.

From this directory in a source clone, run:

```sh
dotnet run --project ../../src/GodotLaws.Cli -- verify --require-full-suite --format json
```

To introduce the controlled bug, edit only Game.Core/CombatRules.cs: remove
`state.PlayerHp > 0 &&` from the **PlayerAttack** guard. Keep the EnemyAttack
guard intact. Verification must fail, including a two-action trace:
EnemyAttack, PlayerAttack, starting from player health 1.

Save the reported stable case ID, restore the PlayerAttack guard, and replay it
with `dotnet run --project ../../src/GodotLaws.Cli -- verify --case <id>`. This must pass as a focused result with the
same coverage fingerprint. Finally run the full-suite gate again. A focused
pass alone does not accept the fix. Changing the law/domain sources instead
makes the saved case stale.
