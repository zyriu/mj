# Step 08 — Wait quality and open-hand acceptance

Read `00-COMMON.md` first. Branch: `opt/step-08` from `opt/step-07`.

## Goal

Two independent refinements of how `DiscardEvaluator` values a hand:

- **`WaitQuality`** — not all winning tiles are equally likely to be discarded by opponents. Honors, terminals, and tiles that look safe because of our own discards come out more; middle tiles and dora come out less. *Prior-based* (see below).
- **`OpenCallability`** — once the hand is open, tiles we can also claim from opponents arrive faster than tiles we must draw ourselves.

All edits in `MahjongXiv.Engine/DiscardEvaluator.cs`. Read `Rank`, `AnalyzeTenpai`, `FastTenpaiValue`, `ConcaveWinProb`, `ShapeAcceptance`, `OneShantenValue`, and `ProgressValue` first.

Flags (default `false`, `false` in `Legacy`): `WaitQuality`, `OpenCallability`.

## Part A — `WaitQuality`

### A.1 Factor

```csharp
/// Relative likelihood that opponents discard this winning tile (1.0 = average).
internal static double WaitRonFactor(int tile, IReadOnlyList<int>? ownRiver, IReadOnlyList<int>? doraIndicators, EvalContext ctx)
```

| Tile | Factor |
|---|---|
| Honor that is not a yakuhai for us or the round (guest wind) | 1.30 |
| Yakuhai honor (dragon, seat wind, round wind) | 1.15 |
| 1 or 9 | 1.20, or 1.35 if the tile 3 ranks inward (4 for a 1, 6 for a 9) is in `ownRiver` |
| 2 or 8 | 1.08, or 1.18 if the 5 of that suit is in `ownRiver` |
| 3 or 7 | 1.00, or 1.10 if the 6 (for 3) / 4 (for 7) is in `ownRiver` |
| 4, 5, 6 | 0.90, or 1.00 if **both** suji partners that exist (tile−3 and tile+3 within the suit) are in `ownRiver` |

Then, if the tile is a dora (`YakuCalculator.DoraFromIndicator` of any indicator), multiply by 0.80.

Only "is it a yakuhai for the table" matters for honors here: use dragons, `ctx.RoundWind`, and `ctx.SeatWind` (opponents hold on to round wind and dragons; our seat wind is a guest wind to them, so treat **our own seat wind as a guest wind** unless it equals the round wind).

### A.2 Applying it

A win is about 58% ron and 42% self-draw in this evaluator. The factor applies only to the ron part:

```
weight(tile) = 0.42 + 0.58 × WaitRonFactor(tile, …)        // ≈ 1.0 for an average tile
```

In `AnalyzeTenpai` and `FastTenpaiValue`, when the flag is on and the hand is not furiten:

- Keep all reported integers as they are (`LiveWinTiles`, `AvgPoints`, `Waits`, …).
- Compute `effectiveLive = Σ accept.Remaining × weight(accept.Tile)` over waits that score.
- Use `effectiveLive` (a `double`) instead of the integer tile count as the input to the win-probability calculation. Add an overload `ConcaveWinProb(double liveTiles, …)` and have the `int` version call it.
- For the dama value in `AnalyzeTenpai` do the same with the dama waits.

When furiten (self-draw only) the factor does not apply.

Plumbing: `AnalyzeTenpai` and `FastTenpaiValue` need `ownRiver` and the options. Add optional trailing parameters (`IReadOnlyList<int>? ownRiver = null, EvalOptions? opts = null`) so existing external callers (`CallPolicy`, `LiveBoard`) still compile; pass them from `Rank` and `OneShantenValue`. `FastTenpaiValue` already receives `ownRiver`.

### A.3 Tests

1. Factor table: one assertion per row, including each "in own river" variant and the dora multiplier.
2. Two tenpai choices with the same number of live tiles and the same points, one waiting on a guest-wind tanki and one on a middle-tile kanchan: with the flag on the honor wait ranks first; with the flag off they tie or keep the old order (assert the old order explicitly).
3. Suji trap: with 4m in our river, a 1m wait is valued above the same wait without the 4m.
4. Furiten hand: value identical with the flag on and off.
5. `LiveWinTiles` and `AvgPoints` are unchanged by the flag.

### A.4 Gate (prior-based)

The simulated opponents use suji and honor safety when folding, so the simulator measures part of this effect, but they are not humans. Accept on no regression:

```bash
... MahjongXiv.Simulator.dll gate waitquality=on prior
```

If it prints ACCEPT (no regression), turn the default on. If REJECT, halve every factor's distance from 1.0 (e.g. 1.30 → 1.15, 0.90 → 0.95) and try once more; if still rejected leave it off.

## Part B — `OpenCallability`

### B.1 Weight

```csharp
/// How much faster an accepted tile arrives when it can also be claimed from opponents' discards.
private static double CallabilityWeight(ReadOnlySpan<int> hand13, int tile, EvalContext ctx, EvalOptions opts)
```

- Flag off, or `ctx.Closed` → 1.0.
- `hand13[tile] >= 2` (we could pon it from any of three opponents) → 2.0.
- Number tile and we hold two tiles that form a run with it — (`tile−2`,`tile−1`), (`tile−1`,`tile+1`), or (`tile+1`,`tile+2`), all within the same suit — (we could chi it from the player on our left) → 1.3.
- Otherwise 1.0.

Mind suit boundaries: check `Tiles.Rank` so 9m and 1p are never treated as neighbours.

### B.2 Applying it

Only above tenpai (shanten ≥ 1); tenpai waits are not affected (a winning tile can always be claimed).

- `ShapeAcceptance`: multiply each `accept.Remaining` by the weight (accumulate in `double`, round at the end). Add `ctx` and `opts` parameters.
- The non-lookahead fallback `option.UkeireCount * UkeireWeight`: when the flag is on and the hand is open, use `Σ accept.Remaining × weight` instead of `UkeireCount`.
- `OneShantenValue`: `total += accept.Remaining × weight × best`.

Do not change `DiscardOption.UkeireCount` itself; other code reads it as a real tile count.

### B.3 Tests

1. Weight function: closed hand → 1.0; open hand with a pair → 2.0; open with `45m` and tile `3m` or `6m` → 1.3; open with `89m` and tile `1p` → 1.0; isolated → 1.0.
2. Open hand, two candidate discards with equal ukeire where one keeps two pairs and the other keeps a single-sided shape: with the flag on, the cut that keeps the pairs ranks first.
3. Closed hand: ranking identical with the flag on and off.
4. Tenpai hand: values identical with the flag on and off.

### B.4 Gate

```bash
... MahjongXiv.Simulator.dll gate opencallability=on
```

Normal acceptance. Permitted retunes: the 2.0 and 1.3 weights only.

## After both parts

Cumulative runs, recorded as usual. Also record `self 300 42` speed; `WaitQuality` adds work inside the 1-shanten lookahead, so check the half-speed rule.

## Do not

- Do not add block-counting, "5-block" bonuses, or penchan/kanchan penalties. They were considered and dropped.
- Do not change `ProgressValue`'s existing weights.
- Do not apply `WaitRonFactor` to danger estimation.
