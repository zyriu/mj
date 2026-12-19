# Step 06 — 1-shanten push/fold on placement utility

Read `00-COMMON.md` first.

## Goal

Against a riichi or other hard threat, a hand one tile from tenpai currently folds unless a cut has danger score exactly 0, or the hand is worth at least 7,600 (10,500 as dealer). That throws away many hands where the cut is almost safe (a last-copy honor, a suji terminal) and the hand is decent. Replace the fixed cutoff with an expected-utility comparison. One flag: `EvalOptions.OneShantenPushEv`.

This step depends on Step 5's helpers (`ThreatCostU`, `WinU`) and Step 4's `PlacementEval`. It works whether or not `PlacementEv` was accepted: create the `PlacementEval` whenever **either** flag is on.

**Pricing rule from the Step 5 review.** `WinU`, `ThreatCostU` and `DealInU` in `TurnPolicy` already price a win or a deal-in against "the hand goes on without us" (`PlacementEval.Otherwise`), not against "nothing happens" (`PlacementEval.Neutral`). Always go through these three helpers. Never call `pe.WinGain` or `pe.DealInLoss` directly in decision code: against `Neutral` a win is worth nothing to a leader in the last hand, which was the bug that made Step 5 fail its first gate. `PlacementRiichi` (the riichi/dama half of Step 5) was rejected and stays off; do not touch it.

## Where

`TurnPolicy.DecideUnderThreat`, the block `if (offensive.Scored.Option.Shanten == 1) { … }` (the one computing `bestSafeOne` and `bestPushOne`).

## Flag

```csharp
/// <summary>At 1-shanten against a hard threat, push or fold by expected placement utility instead of a fixed point cutoff.</summary>
public bool OneShantenPushEv { get; init; }
```

`false` in `EvalOptions.Legacy` too.

## Logic when the flag is on

Keep the existing `bestSafeOne` rule first, unchanged: if some 1-shanten cut has `Danger.Score == 0`, `UkeireCount >= 6`, and `AvgWinPoints > 0`, take it.

Otherwise evaluate every 1-shanten candidate `cand` that satisfies all of:

- `cand.Scored.AvgWinPoints > 0`
- `cand.Scored.Option.UkeireCount >= 4`
- `cand.Danger.DealInProbability <= 0.12`
- `input.Context.RemainingDraws >= 8`

For each:

```
rem          = ctx.RemainingDraws
ukeire       = cand.Scored.Option.UkeireCount
unseenPool   = max(18.0, rem + 53.0)
ownDraws     = min(rem, 24) / 4.0
pTenpai      = 1 − (1 − min(1.0, ukeire / unseenPool))^ownDraws
finish       = clamp(0.012 + 0.0056 × rem, 0.05, 0.30)        // chance a new tenpai still wins, with a threat present
if (hardThreatCount >= 2) finish ×= 0.6
pWin         = pTenpai × finish

bonus        = ctx.Honba * 300 + ctx.RiichiSticks * 1000
gainU        = pWin × WinU(pe, cand.Scored.AvgWinPoints + bonus, tsumoOnly: false)
immediateU   = ThreatCostU(cand tile, threats, input, seen, pe)

avgThreatLoss = mean of threats[i].EstimatedLoss
primaryWind   = seat wind of the threat with the largest EstimatedLoss (−1 if unknown)
futureU      = 0.09 × (hardThreatCount >= 2 ? 1.6 : 1.0) × DealInU(pe, (int)avgThreatLoss, primaryWind)
               // pushing a 1-shanten usually means pushing at least one more tile later

pushU        = gainU − immediateU − futureU
```

Fold value (computed once):

```
foldU = −ThreatCostU(safest tile, threats, input, seen, pe)
        − pe.PointLoss((int)EstimateFoldDrain(threats, rem, riskAversion: 1.0))
```

Decision: take the candidate with the highest `pushU`. If `pushU >= foldU + 0.10`, play it with reason `$"push 1-shanten ({tag}, danger {score}) [U]"` through `Finish(...)` (not a fold). Otherwise fold exactly as today.

Calibration targets these constants were chosen for (do not assert them in tests; they are for your sanity check): a 20-tile 1-shanten with 46 draws left gives `pWin ≈ 0.20`; a 10-tile one with 30 left gives `≈ 0.09`; with 12 left `≈ 0.03`.

When the flag is off, the existing `bestPushOne` logic with `minHighValue` runs unchanged.

## Unit tests (`tests/MahjongXiv.Engine.Tests/OneShantenPushTests.cs`)

All with `Options = EvalOptions.Default with { OneShantenPushEv = true }`, a single non-dealer riichi threat with a realistic river (8–10 discards), `Seen` filled consistently (hand + rivers), and a complete placement context (first hand of a quick match, equal scores) unless stated.

Construct hands deliberately and verify their properties in the test (shanten, ukeire, `AvgWinPoints`) before asserting the decision.

1. **Near-safe cut, decent hand → push.** A closed 1-shanten with two ryanmen shapes (ukeire ≥ 16), at least one dora (value around 3,900–5,200), 46 draws left. The efficient cut is an honor with three copies already visible (danger tag "1-live honor"). Expect that tile discarded, `IsFold == false`.
2. **Dangerous cut, cheap hand → fold.** Same shape but no dora (value around 1,300–2,000) and the only efficient cuts are live 4/5/6 tiles not in the threat's river. Expect `IsFold == true`.
3. **Late → fold.** Scenario 1 with `RemainingDraws = 10`. Expect fold or a danger-0 cut; assert the discard's danger score is 0 or `IsFold`.
4. **Protecting a lead in the last hand → fold.** Scenario 1's hand with `RoundNumber = 3`, self in 1st by 15,000, non-dealer. Expect `IsFold == true`.
5. **Last hand in 4th → push.** Scenario 2's hand (cheap, dangerous cut is excluded by the 0.12 cap, so give it a suji 2/8 cut instead) with self 4th and the hand's value enough to pass 3rd. Expect `IsFold == false`.
6. **Flag off:** scenario 1 folds (documents the old behaviour).
7. **Danger-0 cut still preferred:** when a 1-shanten cut with danger score 0 exists, it is chosen with the existing "safe 1-shanten" reason.

## Gate

```bash
... MahjongXiv.Simulator.dll gate oneshantenpushev=on
```

Retunes allowed (at most two): the `finish` line's two coefficients, the `0.09` future factor, the `0.10` margin, the `0.12` probability cap. Record every attempt's z values.

Also record from `self 300 42` before and after turning the flag on: exhaustive-draw percentage and win percentage. The expected direction is fewer draws and more wins; report the actual change either way.

Then the cumulative runs.

## Do not

- Do not change the tenpai or 2+-shanten branches.
- Do not push at 2-shanten or more against a hard threat.
- Do not modify `DangerCalculator`.
