# Using Godot Laws while building a game

Keep small deterministic rules in Game.Core. The Godot layer translates input
into actions and consumes returned state/events for visuals, sound, and scene
changes. A reducer accepts every state/action combination reachable from the
declared domains, including invalid gameplay requests: return unchanged state
and a rejection event where appropriate. Avoid clocks, randomness, mutable
globals, scene objects, async work, and I/O in verified rules.

Before implementing a rule, agree its observable behavior and finite coverage.
Write a short example (Given/When/Then), a focused regression test for a concrete
edge case, and a law for the broader invariant. Use trace laws when action order
matters. Keep initial domains small and meaningful; trace cost grows
exponentially with action count and depth. Coverage is finite, not a proof about
every possible C# input or arbitrary game execution.

## Fixing a reported bug

1. Run the full suite and read the counterexample, including trace actions.
2. Save its stable case ID and reproduce it with `verify --case <id>`.
3. Fix Game.Core without weakening laws, domains, declared depths, or coverage
   configuration. Add a focused behavior regression test when it improves the
   explanation of the bug.
4. Replay the saved case. Its result must be labeled focused.
5. Run `verify --require-full-suite --format json` and retain the report.
   Exit 0 is the gate; failures, errors, and incomplete runs do not pass it.

`samples/Combat` supplies a controlled exercise and `scripts/acceptance.py`
automates its bug → replay → fix workflow in a temporary copy.

## Ownership and review

Humans own requirements: law/domain source, domain order, trace depths,
godot-laws.json, law project references, and build inputs that affect those
requirements. Agents may propose changes to that scope with an explanation;
they must not quietly weaken it to repair game code. Review requirement changes
separately from implementation fixes. Protect these paths using the repository's
normal code review/ownership mechanism, including ancestor Directory.Build
files, global.json, and any explicit protected inputs.

The coverage fingerprint identifies the declared, supported scope and canonical
inputs. It deliberately excludes game implementation binaries. Reports also
hash executed assemblies so reviewers can distinguish replay against a fix from
the original failure. Hashes are not signatures or evidence of trustworthy code
review, purity, correct law intent, or a clean repository. They do not make an
untrusted arbitrary MSBuild project safe to run.

## First real game exercise

After MVP acceptance, choose a small playable game from the user's ideas. Start
with one playable loop, identify its deterministic rules, and add laws as those
rules become concrete. Record problems encountered while authoring domains,
interpreting failures, replaying fixes, and using the editor. Preserve a minimal
reproduction before changing the verifier. Let the game reveal which restrictions
need adjustment instead of expanding into general-purpose C# verification.
