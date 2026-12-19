# Step 02 — Frozen baseline, policy adapters, measurement harness

Read `00-COMMON.md` first. Branch: `opt/step-02` from `opt/step-01`.

## Goal

1. Snapshot the engine at commit `6bcddb5` as a separate, never-edited assembly.
2. Make every simulated opponent use that snapshot instead of the live engine.
3. Replace the simulator's command line with the modes the later steps need, including `gate`.

**No engine behaviour changes.** Do not edit `MahjongXiv.Engine/` or `MahjongXiv/` in this step.

## Part A — Frozen baseline assembly

1. Extract the engine exactly as it was at `6bcddb5`:

   ```bash
   mkdir -p /tmp/mjx-baseline && git archive 6bcddb5 MahjongXiv.Engine | tar -x -C /tmp/mjx-baseline
   mkdir -p tools/MahjongXiv.Engine.Baseline
   cp /tmp/mjx-baseline/MahjongXiv.Engine/*.cs tools/MahjongXiv.Engine.Baseline/
   ```

2. Create `tools/MahjongXiv.Engine.Baseline/MahjongXiv.Engine.Baseline.csproj`: same properties as `MahjongXiv.Engine/MahjongXiv.Engine.csproj`, plus

   ```xml
   <AssemblyName>MahjongXiv.Engine.Baseline</AssemblyName>
   <RootNamespace>MahjongXiv.Engine</RootNamespace>
   ```

3. The `.cs` files must be **byte-identical** to the commit. Verify and paste the (empty) output in `RESULTS.md`:

   ```bash
   for f in tools/MahjongXiv.Engine.Baseline/*.cs; do git show 6bcddb5:MahjongXiv.Engine/$(basename $f) | diff -q - $f; done
   ```

4. Add a `README.md` in that folder: "Frozen copy of MahjongXiv.Engine at 6bcddb5. Never edit."
5. Add the project to `MahjongXiv.slnx` under `/tools/`.
6. Reference it from the simulator with an alias so its types do not collide with the live engine's identical names:

   ```xml
   <ProjectReference Include="..\MahjongXiv.Engine.Baseline\MahjongXiv.Engine.Baseline.csproj" Aliases="Baseline" />
   ```

   In C#, files that use it start with `extern alias Baseline;` and `using B = Baseline::MahjongXiv.Engine;`.

The simulator keeps using the **live** engine for the rules of the game (`ShantenCalculator`, `YakuCalculator`, `DomanScoring`, `Meld`, `Tiles`) and for building inputs. Only *decisions* of baseline policies go through the snapshot.

## Part B — Engine-neutral policy interface

`HandSimulator` currently reads engine result types directly. Change `SimPolicy` so results are simulator-owned types and calls carry everything a future engine might need.

```csharp
internal readonly record struct SimTurn(int Discard, bool DeclareRiichi, IReadOnlyList<int> Fallbacks);
internal readonly record struct SimCall(bool Take, int ConsumeA, int ConsumeB, int BestDiscard);   // pon: ConsumeA/B unused (-1)
internal readonly record struct SimKan(bool Take, int Tile, bool IsAnkan);

internal sealed record CallQuery
{
    public required int[] Counts13 { get; init; }
    public required IReadOnlyList<Meld> Melds { get; init; }
    public required int Tile { get; init; }
    public required bool TileIsAka { get; init; }          // the discarded tile is a red five
    public required EvalContext Context { get; init; }
    public required bool OpponentRiichi { get; init; }
    public required int[] Seen { get; init; }
    public required IReadOnlyList<ThreatInfo> Threats { get; init; }   // same list BuildInput builds
    public required IReadOnlyList<int> OwnRiver { get; init; }
}

internal sealed record KanQuery
{
    public required int[] Counts14 { get; init; }
    public required IReadOnlyList<Meld> Melds { get; init; }
    public required EvalContext Context { get; init; }
    public required bool OpponentRiichi { get; init; }
    public required bool OwnRiichi { get; init; }
    public required int[] Seen { get; init; }
    public required int DrawnTile { get; init; }
    public required bool AnyHardOpenThreat { get; init; }
}

internal sealed record SimPolicy(
    string Name,
    Func<TurnInput, SimTurn> Turn,
    Func<CallQuery, SimCall> Pon,
    Func<CallQuery, SimCall> Chi,
    Func<KanQuery, SimKan> SelfKan);
```

`SimTurn.Fallbacks` is the policy's remaining discards in preference order (from `TurnDecision.Alternatives`), used by `ChoosePostCallDiscard` when the first choice is illegal.

Update `HandSimulator` to build these queries. `TileIsAka` is the `akaLeft` value already computed at the discard. Extract the threat-list construction from `BuildInput` into a helper and reuse it for `CallQuery.Threats`.

## Part C — Adapters and policies

Create two files.

**`LivePolicies.cs`** (live engine):

```csharp
internal static class LivePolicies
{
    public static SimPolicy Create(string name, EvalOptions options);   // TurnPolicy.Decide with Options = options; CallPolicy as today
    public static readonly SimPolicy Shipped = Create("Shipped", EvalOptions.Default);
}
```

**`BaselinePolicies.cs`** (frozen engine, `extern alias Baseline`). Write explicit converters from the live input types to the baseline types, field by field, for every property that exists on the baseline type: `EvalContext`, `ThreatInfo`, `Meld` (including `IsOpen`), `TurnInput`. Use only fields the baseline type has. Then expose:

| Policy | Definition (all on the baseline engine) |
|---|---|
| `V4Baseline` | `TurnPolicy.Decide` with `EvalOptions.Default`; `CallPolicy.EvaluatePon/EvaluateChi/EvaluateSelfKan` exactly as `Policies.Shipped` does today. |
| `Legacy` | Same but turn uses `EvalOptions.Legacy`; self-kan without the hard-open-threat argument, as today. |
| `FastCaller` | Port of today's `Policies.FastCaller`, `FastCallerPon`, `FastCallerChi`, calling the baseline `DiscardEvaluator`, `ShantenCalculator`, `CallPolicy`. Logic unchanged. |
| `AggroRiichi` | Turn: baseline `TurnPolicy.Decide` with `EvalOptions.Default with { SmartDama = false, ScoreAwareness = false, OpenHandDefense = false, Sakigiri = false }`, and before calling it, if the hand's best achievable shanten after a discard is ≤ 1, pass an **empty** threat list (it ignores riichi when close). Calls: same as `V4Baseline`. Kan: same as `V4Baseline`. |

Delete the old `Policies.cs` content that these replace. Keep a small `Policies` class holding `Candidate` and the option parser (Part D).

## Part D — Command line

Replace `Program.cs` argument handling with this grammar. The word `full` anywhere selects East+South matches; otherwise Quick (East only). `key=value` tokens configure the candidate. Remaining integers are `matches` then `seed`.

| Mode | Subject | Opponents | Purpose |
|---|---|---|---|
| `self [n] [seed]` | — | 4× `Shipped` | sanity and speed |
| `ab [n] [seed] k=v…` | Candidate | 3× `Shipped` | does this flag help against the current engine |
| `vsbase [n] [seed] k=v…` | Candidate | 3× `V4Baseline` | cumulative progress |
| `lobby [n] [seed] k=v…` | Candidate, then `V4Baseline` | `FastCaller`, `AggroRiichi`, `Legacy` | progress against weak styles, paired |
| `gate k=v… [prior] [scale=F]` | Candidate | 3× `Shipped` | accept/reject a flag |

Defaults: `n = 100`, `seed = 42`. No mode keyword means `self`.

**Candidate options.** `Candidate = LivePolicies.Create("Candidate", options)` where `options` starts as `EvalOptions.Default` and each `key=value` sets the public property of `EvalOptions` whose name matches `key` case-insensitively, using reflection (`bool`: `on/true/1` or `off/false/0`; `int`: parse). Unknown key → print an error listing valid keys and exit with code 2. Keep `legacy=on` as a special key meaning `EvalOptions.Legacy`. With no keys the candidate equals `Shipped`.

**Seat rotation** stays as it is today (`RunSeatRotated`): for each match index, the same wall is played four times with the subject in each seat, and the per-match value is the mean over the four. Standard error is over matches.

**Output for `ab`, `vsbase`, and each half of `lobby`** (exact layout, one block per run):

```
<label> (<quick-east|hanchan>): <n> matches x 4 seats, seed <seed>, <hands> hands, <sec>s
  avg place:     2.4310 ± 0.0089   z = +7.75
  places:        1st 27.1%  2nd 25.9%  3rd 24.6%  4th 22.4%
  rating/game:   +1.38   (= 20 x (2.5 - avg place))
  score vs table: +412 ± 96
  win 19.2%  deal-in 9.1% (avg 5012)  riichi 20.5%  call 24.3%  draws 21.4%
```

`z = (2.5 − mean) / SE`, with `z = 0` printed when `SE` is 0. "draws" is exhaustive draws over hands, across the matches of that run. Remove the old "adv rating/game" line and `AdvancedRatingDelta`. Add second- and third-place counters to the statistics.

**`lobby`** runs the block twice on the same seeds (subject = Candidate, then subject = `V4Baseline`) and then prints the paired difference:

```
  paired (Candidate - V4Baseline): avg place -0.0420 ± 0.0105   z = +4.00
```

computed from per-match differences of the seat-averaged placement (`z` positive when the candidate places better).

**`gate`** runs three `ab` runs and prints a verdict:

1. Quick, `2000 × scale` matches, seed 42 → `zq`
2. Full, `1000 × scale` matches, seed 42 → `zf`
3. Quick, `2000 × scale` matches, seed 7 → `zc`

```
GATE <options>: zq=+2.31 zf=+1.12 zc=+0.85 combined=+2.43  => ACCEPT
```

`combined = (zq + zf) / sqrt(2)`. Normal rule: ACCEPT iff `combined ≥ 2 && min(zq, zf) > −1 && zc > 0`. With the word `prior`: ACCEPT iff `combined > −1 && zc > −1`, printed as `ACCEPT (no regression)`. Otherwise `REJECT`. `scale` defaults to 1 and exists only for smoke-testing the mode; if `scale != 1` append ` [NOT A VALID GATE: scale=<F>]` to the verdict line. Exit code 0 for ACCEPT, 1 for REJECT.

## Part E — Fidelity checks (these are the acceptance tests for this step)

At this commit the live engine and the snapshot are the same code, so:

1. `vsbase 200 42` must print **exactly** `avg place:     2.5000 ± 0.0000` and `score vs table: +0 ± 0`. If it does not, an adapter drops or alters a field. Find and fix it; do not move on.
2. `vsbase full 100 42`: same requirement.
3. `ab 200 42` (no options): exactly 2.5000 ± 0.0000.
4. `self 300 42` twice: identical output apart from the timing figures (determinism).
5. `gate legacy=on scale=0.1` must finish, print three z values, and say REJECT (the legacy options are worse).
6. `lobby 300 42`: the `V4Baseline` half is the new lobby reference. Record it.

Add to `tests/MahjongXiv.Simulator.Tests`:

- Candidate option parsing: `shapelookahead=off` sets that property; unknown key throws/returns an error.
- The gate verdict function (extract it as a pure function of `zq, zf, zc, prior`): table of cases covering each condition's boundary.
- A 20-match `vsbase`-style run asserting the subject's seat-averaged placement is exactly 2.5 for every match.

## Acceptance

- All tests pass; simulator and plugin build with 0 warnings.
- The five fidelity checks above hold; paste their output lines in `RESULTS.md`.
- Record `self 300 42` hands/s. It must be at least half of Step 1's figure.

## Do not

- Do not edit any `.cs` file in `tools/MahjongXiv.Engine.Baseline/` after copying.
- Do not change engine code, add engine flags, or tune anything.
- Do not make opponents call the live engine anywhere.
