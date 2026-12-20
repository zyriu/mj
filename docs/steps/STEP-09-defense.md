# Step 09 — Defense refinements

Read `00-COMMON.md` first.

## Goal

Three independent defensive improvements, each behind its own flag (default `false`, `false` in `Legacy`):

- **`CommonSafe`** — when folding, among equally safe tiles prefer ones that are also safe against the players who have *not* declared anything.
- **`DangerRefine`** — two corrections to the riichi danger model.
- **`DamaAwareness`** — late in a hand with a hopeless hand, stop feeding middle tiles to quiet opponents. *Prior-based.*

## Plumbing

Add to `TurnInput` (in `TurnPolicy.cs`):

```csharp
/// <summary>The three opponents' discard rivers (any order). Used for multi-opponent safety; may be empty.</summary>
public IReadOnlyList<IReadOnlyList<int>> AllOpponentRivers { get; init; } = Array.Empty<IReadOnlyList<int>>();
```

Populate it:

- Simulator `HandSimulator.BuildInput`: the `River` of each of the three other players.
- Plugin `LiveBoard` where `TurnInput` is built: `seatDiscardHistory[1]`, `[2]`, `[3]`.

The baseline adapter ignores the new field. Confirm `ab 200 42` is exactly `2.5000 ± 0.0000` after the plumbing.

## Part A — `CommonSafe`

In `TurnPolicy.SelectBestFoldIndex` (pass `TurnInput` and the `seen` array in). Add a helper:

```csharp
/// Number of opponents against whom `tile` has no evidence of safety.
private static int UnsafeOpponentCount(int tile, IReadOnlyList<IReadOnlyList<int>> rivers, int[] seen)
```

For each river in `AllOpponentRivers`: the tile counts as safe against that opponent if the river contains it, or `seen[tile] >= 4`, or the tile is an honor with `seen[tile] >= 3`. Return how many opponents it is **not** safe against.

Where to use it: in the comparison between candidates `a` and `b`, after the primary (expected loss differs by more than 15) and secondary (different danger score) rules, and **before** the existing "tertiary" block. When the flag is on and `AllOpponentRivers.Count > 0`: if the two counts differ, prefer the lower one and `continue`.

Tests:

1. Two genbutsu tiles against the riichi player; one is also in both other rivers, the other in neither → the common one is chosen.
2. Flag off → the old choice (assert which).
3. A tile with lower expected loss still wins over a "more common" tile with higher expected loss (primary rule untouched).
4. Empty `AllOpponentRivers` → identical to flag off.

Gate: `gate commonsafe=on`.

## Part B — `DangerRefine`

In `DangerCalculator.cs`. `Assess` has no options parameter; add an optional trailing `bool refine = false` to `Assess` and thread it to `AssessRiichiNumber` and `AssessRiichiHonor`. In `TurnPolicy`, pass `input.Options.DangerRefine` at every `Assess` call (including `ThreatCostU` from Step 5). In `CallPolicy` (Step 7 calls), pass `extras.Options.DangerRefine`.

### B.1 One-chance for inner tiles

Background: "one-chance" means three of the four copies of a tile needed for a two-sided wait are visible, so that wait is unlikely. The current code handles ranks 1, 2, 8, 9 only. A two-sided wait on rank `r` is made from the two tiles just below (`r−2`, `r−1`, waiting on the high side) or just above (`r+1`, `r+2`).

With `refine` on, in the "live" branch (the final `else` in `AssessRiichiNumber`, where `oneChance` is applied), extend the `oneChance` computation:

| Rank | One-chance when |
|---|---|
| 3 | `seen[tile+1] == 3 \|\| seen[tile+2] == 3` (the only two-sided shape hitting a 3 is 4-5) |
| 7 | `seen[tile-1] == 3 \|\| seen[tile-2] == 3` |
| 4, 5, 6 | (`seen[tile-2] == 3 \|\| seen[tile-1] == 3`) **and** (`seen[tile+1] == 3 \|\| seen[tile+2] == 3`) — both sides weakened |

For these new cases multiply the probability by `0.80` (not the existing `0.72`) and use the tag `"One-chance"`. Ranks 1, 2, 8, 9 keep their current behaviour.

Note for rank 3: the lower side (1-2 waiting on 3) is an edge wait, already part of the base rate; do not try to model it.

### B.2 Dealer's double wind

In `AssessRiichiHonor`, with `refine` on: if `roundWind` is 0–3, `tile == 27 + roundWind`, `threat.SeatWind == roundWind`, and `unseen >= 2`, multiply `lossMult` by an additional `1.25` (the tile is worth two han to that player) and append `" (double wind)"` to the tag.

Tests:

1. Rank 3 with three visible 4s: probability with `refine` is 0.80× the probability without.
2. Rank 5 with only one side weakened: unchanged. Both sides weakened: 0.80×.
3. Rank 2 one-chance: identical with and without `refine`.
4. East tile against an East-seat riichi in the East round with 3 unseen: `ExpectedLoss` with `refine` is 1.25× without; against a South-seat riichi: unchanged.
5. `refine: false` leaves every existing `DangerTests` result unchanged (they already pass without the argument).

Gate: `gate dangerrefine=on`.

## Part C — `DamaAwareness` (prior-based)

Some opponents are tenpai without declaring riichi. Late in the hand, with no realistic chance of winning, discarding middle tiles and dora is how a player loses points for nothing.

In `TurnPolicy.Decide`, on the path where `threats.Count == 0` (just before the final `return Finish(evaluated[chosenIdx], …)`), when all of these hold:

- `input.Options.DamaAwareness`
- `input.Context.RemainingDraws <= 20`
- best shanten among `evaluated` is ≥ 2
- `input.AllOpponentRivers.Count > 0`

choose the discard by generic danger instead of by value:

```
genericDanger(tile) = base(tile) × (isDora ? 2.0 : 1.0) × UnsafeOpponentCount(tile, AllOpponentRivers, seen)

base(tile):
  honor:  seen >= 3 → 0.2 ;  seen == 2 → 1.0 ;  else 2.0
  1 or 9: 1.0
  2 or 8: 1.5
  3 or 7: 2.0
  4,5,6:  3.0
```

Among candidates whose shanten is at most `bestShanten + 1`, pick the lowest `genericDanger`; break ties by the existing order (higher value first). Return through `Finish(…, reason: "late defensive cut", isFold: false, …)`.

This rule deliberately ignores placement: it applies whenever the hand is hopeless and late.

Tests:

1. 3-shanten hand, 16 draws left, no declared threats, three opponent rivers: holds a live 5p (in nobody's river) and a 9s that is in two rivers → discards the 9s with reason "late defensive cut".
2. Same hand at 30 draws left → normal value-based discard.
3. Same hand but 1-shanten → normal discard.
4. Flag off → normal discard.

Gate (prior-based, since simulated opponents rarely sit on silent tenpai the way humans do):

```bash
... MahjongXiv.Simulator.dll gate damaawareness=on prior
```

## After all parts

No cumulative runs (see 00-COMMON §6). Report deal-in % and average deal-in size from the gate output lines of each flag (the `win … deal-in …` line of the `zq` run) next to the Step 7 value of 10.7% (avg 5129); do not run a separate `vsbase 2000 42` for it.

## Do not

- Do not change the existing base danger rates.
- Do not add a "double-count guard" for river plus pass-through; the code already returns on the first match.
- Do not make folding more aggressive at tenpai or 1-shanten here; those are Steps 5 and 6.
