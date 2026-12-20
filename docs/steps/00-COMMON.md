# Common rules for every step

Read this file fully before your step file. Then read `docs/OPTIMIZATION-PLAN.md` sections 1 and 3.
You are implementing exactly one step. Do not start work that belongs to another step.

## 1. Project

MahjongXIV is a read-only advisor plugin for FFXIV's Doman Mahjong (Japanese riichi mahjong).

| Path | What it is |
|---|---|
| `MahjongXiv.Engine/` | Pure C# decision engine. No game dependencies. This is where almost all work happens. |
| `MahjongXiv/` | Dalamud plugin (reads the game UI, shows advice). Windows-only at runtime, but it builds on this machine. |
| `tools/MahjongXiv.Simulator/` | Console simulator used to measure the engine. |
| `tests/MahjongXiv.Engine.Tests/` | xUnit tests for the engine. |
| `docs/steps/` | These prompts and `RESULTS.md`. |

Key engine files: `TurnPolicy.cs` (discard, push/fold, riichi/dama), `CallPolicy.cs` (pon/chi/kan), `DiscardEvaluator.cs` (discard value ranking, also defines `EvalContext` and `EvalOptions`), `DangerCalculator.cs` (deal-in risk, defines `ThreatInfo`), `UkeireCalculator.cs`, `ShantenCalculator.cs`, `YakuCalculator.cs`, `DomanScoring.cs`.

Conventions:

- Tiles are indices 0–33: `0-8` = 1m–9m, `9-17` = 1p–9p, `18-26` = 1s–9s, `27-30` = East/South/West/North, `31-33` = White/Green/Red. `Tiles.ParseCounts("123m456p789s11z")` builds a count array; `0` in notation is a red five.
- Hands are `int[34]` count arrays. "counts13" is a hand waiting for a tile, "counts14" a hand that must discard. With melds, concealed tiles are `13 − 3×melds` or `14 − 3×melds`.
- Winds are 0–3 (East, South, West, North). Seat wind 0 is the dealer.
- Shanten: `-1` complete (`ShantenCalculator.Complete`), `0` tenpai, `1` one away, and so on.
- `EvalContext.RemainingDraws` is the number of live-wall tiles left (70 at the deal).
- C# style: file-scoped namespaces, `var` only when the type is obvious, XML doc comments on public members, no new NuGet packages unless the step says so.

## 2. Commands

Run from the repository root. The machine has .NET SDK 11 and the projects target `net10.0`, hence the roll-forward flags.

```bash
# Unit tests (about 10 s)
DOTNET_ROLL_FORWARD=Major dotnet test tests/MahjongXiv.Engine.Tests/MahjongXiv.Engine.Tests.csproj -c Release

# Build the simulator
dotnet build tools/MahjongXiv.Simulator/MahjongXiv.Simulator.csproj -c Release

# Run the simulator (arguments depend on the step)
dotnet --roll-forward Major tools/MahjongXiv.Simulator/bin/Release/net10.0/MahjongXiv.Simulator.dll <args>

# Build the plugin (these two flags are required on this SDK)
dotnet build MahjongXiv/MahjongXiv.csproj -c Release -nr:false --disable-build-servers
```

Simulator runs take minutes. Run long ones in the background or with a long timeout; never shorten a required run to save time.

## 3. Git

- Work directly on `main`. Do not create branches.
- Before starting, check that `docs/steps/RESULTS.md` has a section for the previous step (Step 1 needs none) and that `git status` is clean. If either is not true, stop and say so.
- Commit your work on `main` with clear messages; every commit message starts with `Step NN:`. Do not push. Do not rewrite or revert existing commits.
- Never commit `bin/`, `obj/`, model weights, or anything over 1 MB.

## 4. Objective

Rating changes linearly with placement: 1st `+30`, 2nd `+10`, 3rd `−10`, 4th `−30` (plus a term that is the same for every place). So the only thing that matters is **average placement, lower is better**. Do not add logic that treats 4th as worse than "one place below 3rd" or 2nd as worth protecting more than its 20 points.

## 5. How behaviour changes are introduced (Steps 5–9)

1. Add a `bool` property to `EvalOptions` (in `DiscardEvaluator.cs`), **default `false`**, with a doc comment. Also add it to `EvalOptions.Legacy` as `false`.
2. Implement the behaviour so that with the flag `false` the engine behaves exactly as before. Check this: `ab 200 42` (candidate with your new flags off against the current default engine) must print exactly `2.5000 ± 0.0000`. `vsbase 200 42` no longer prints 2.5000 by itself since Step 6 turned `OneShantenPushEv` on; it does only when every accepted flag is passed as `<flag>=off`, plus `redfivedora=off` since Step 7 (the called-red-five fix has no engine flag).
3. Add unit tests that set the flag to `true`.
4. Run the gate for that flag (Section 6).
5. If the gate says ACCEPT, change the default to `true`, re-run the unit tests, and fix any old test that legitimately changes by setting the flag `false` in that test with a comment. Never delete or weaken an assertion to make it pass.
6. If the gate says REJECT, you may retune constants and re-run **at most twice**. If it still fails, leave the default `false`, keep the code and tests, and record the numbers.
7. One flag at a time. Accept or reject it before starting the next.

## 6. The gate (available after Step 2)

```bash
dotnet --roll-forward Major tools/MahjongXiv.Simulator/bin/Release/net10.0/MahjongXiv.Simulator.dll gate <flag>=on
```

It runs three seat-rotated A/B runs of the candidate (flag on) against three copies of the current default engine and prints `zq`, `zf`, `zc` and a verdict:

- **ACCEPT**: `(zq + zf)/√2 ≥ 2`, `min(zq, zf) > −1`, `zc > 0`.
- **ACCEPT (no regression)**, only for flags a step marks *prior-based*: run `gate <flag>=on prior`; passes when `(zq + zf)/√2 > −1` and `zc > −1`.
- Anything else is **REJECT**.

The gate stops early when the verdict can no longer be anything but REJECT (after `zq` if `zq ≤ −1`, or after `zf` if `zq` and `zf` already fail). It then prints `zc=skipped` and `REJECT (early: …)`. That is a normal, valid REJECT: record the line as printed and do not re-run the gate to obtain the skipped numbers.

**Do not run cumulative `vsbase` / `lobby` runs.** Earlier steps ran four of them after every step; they are now run once by the reviewer after Step 9. If a step file still says "cumulative runs", skip them. The only end-of-step run is `self 300 42` (about 20 seconds), for the speed rule. In the `RESULTS.md` template, write `not run (reviewer runs them after Step 9)` under "Cumulative" and give the `self 300 42` line.

Run gates one at a time, never two in parallel: parallel runs take longer in total.

## 7. Hard rules

- **Never edit anything under `tools/MahjongXiv.Engine.Baseline/`** once it exists. It is the frozen reference.
- **The plugin is read-only.** Never add code that clicks, fires callbacks, sends input, or hooks game functions.
- Never fabricate, round favourably, or summarise away a result. Paste the simulator's own output lines.
- Never change the gate thresholds, seeds, or match counts.
- Do not refactor code the step does not require. Do not rename public members other steps depend on.
- If the step text contradicts the code you find, trust the code, do the closest sensible thing, and write the discrepancy under "Deviations" in `RESULTS.md`.
- If you are blocked (a build you cannot fix, a missing prerequisite, an instruction you cannot satisfy), stop and report. Do not work around it by weakening a check.
- Simulator speed (hands/s printed by the quick self-play run: arguments `300 42` in Step 1, `self 300 42` from Step 2 on) must not fall below half of the value recorded by the previous step. If it does, optimise or report.

## 8. Finishing

Before you stop, all of these must be true:

1. Unit tests pass with 0 failures in **both** test projects (`tests/MahjongXiv.Engine.Tests` and `tests/MahjongXiv.Simulator.Tests`). Run both; a clean build is not enough.
   If your step turned a flag on by default, add `<Flag> = false` to `LivePolicies.BaselineEquivalentOptions` in `tools/MahjongXiv.Simulator/LivePolicies.cs`, otherwise the simulator test `VsBase_IdenticalEnginesPlaceExactlyHalfEveryMatch` fails. The fidelity check is then `vsbase 200 42` with every such flag passed as `<flag>=off` and `redfivedora=off`; it must print exactly `2.5000 ± 0.0000`.
2. The simulator builds with 0 warnings and 0 errors.
3. The plugin builds with 0 warnings and 0 errors.
4. `git status` shows only intended changes, all committed on `main`.
5. You appended a section to `docs/steps/RESULTS.md` using this template:

```markdown
## Step NN — <title>   (commits <first hash>..<last hash>, date)

### What changed
- <file>: <one line>

### Flags
| Flag | zq | zf | zc | Verdict | Default now |
|---|---|---|---|---|---|

### Cumulative (paste the simulator output lines)
vsbase quick: ...
vsbase full: ...
lobby quick: ...
lobby full: ...
self 300 42 speed: ... hands/s

### Tests
<total passed / failed>

### Deviations and open questions
- ...
```

Your final message to the user must state plainly what passed, what failed, and what you did not do.
