# Step 05 — Tenpai push/fold and riichi/dama on placement utility

Read `00-COMMON.md` first (especially sections 5 and 6). Branch: `opt/step-05` from `opt/step-04`.

## Goal

When the hand is tenpai, decide push vs fold and riichi vs dama by expected **rating** change instead of expected points. One flag: `EvalOptions.PlacementEv` (default `false` until the gate accepts it).

All edits are in `MahjongXiv.Engine/TurnPolicy.cs` plus the flag in `DiscardEvaluator.cs`, and tests.

## Background

Read `TurnPolicy.DecideUnderThreat`, `EstimateTenpaiPushEv`, `EstimateFoldDrain`, `ComputeRiskAversion`, and `ShouldDeclareRiichi` fully before editing.

Today, tenpai against a threat compares `bestPushEv` (points) with `foldBaseline` (points), scaled by a hand-written `riskAversion` that depends on placement. With the flag on, the same comparison is done in rating units using `PlacementEval` from Step 4, and `riskAversion` is fixed at 1.0 because the placement model already contains that information.

Units: every `PlacementEval` helper returns rating points (one placement step = 20).

## Part A — Flag

Add to `EvalOptions`:

```csharp
/// <summary>Evaluate tenpai push/fold and riichi/dama by expected placement utility instead of raw points.</summary>
public bool PlacementEv { get; init; }
```

and `PlacementEv = false` in `EvalOptions.Legacy`.

## Part B — Shared helpers in `TurnPolicy`

1. **Per-threat deal-in cost in rating units.**

   ```csharp
   private static double ThreatCostU(int tile, IReadOnlyList<ThreatInfo> threats, TurnInput input, int[] seen, PlacementEval pe)
   ```

   For each threat `t`: call `DangerCalculator.Assess(tile, [t], seen, input.Context.RoundWind, input.Context.DoraIndicators, input.Context.RemainingDraws)`. If `DealInProbability <= 0` skip. `loss = ExpectedLoss / DealInProbability`. Add `DealInProbability × pe.DealInLoss((int)loss, t.SeatWind)` (pass −1 when `t.SeatWind` is not 0–3). Return the sum. Reuse one single-element array to avoid allocating per call.

2. **Win probability and points, factored out.** `EstimateTenpaiPushEv` computes `winProb` and `avgPoints` in its first half. Move that half into

   ```csharp
   private static (double WinProb, int AvgPoints, bool TsumoOnly, int RiichiThreats, double AvgThreatLoss)
       TenpaiWinEstimate(in EvaluatedOption cand, IReadOnlyList<ThreatInfo> threats, EvalContext ctx, bool willRiichi)
   ```

   and make `EstimateTenpaiPushEv` call it. The numbers it produces must be identical to before (flag-off behaviour must not change).

3. **Win value mix.**

   ```csharp
   private static double WinU(PlacementEval pe, int points, bool tsumoOnly)
       => tsumoOnly ? pe.WinGain(points, tsumo: true)
                    : 0.6 * pe.WinGain(points, tsumo: false) + 0.4 * pe.WinGain(points, tsumo: true);
   ```

## Part C — Tenpai push vs fold under a hard threat

In `DecideUnderThreat`:

- `bool useU = input.Options.PlacementEv;`
- `PlacementEval? pe = useU ? PlacementEval.Create(input.Context) : null;`
- `double riskAversion = useU ? 1.0 : ComputeRiskAversion(input.Context, input.Options);`
  (This also applies to the soft-threat and 1-shanten branches: with the flag on they run with `riskAversion = 1.0`. That is intended.)

In the tenpai section (after the yakuless/keiten block), when `useU`:

For each live tenpai candidate, compute for dama and (when legal and viable, same conditions as today) for riichi:

```
(winProb, avgPoints, tsumoOnly, riichiThreats, avgThreatLoss) = TenpaiWinEstimate(cand, threats, ctx, willRiichi)
tableBonus   = ctx.Honba * 300 + ctx.RiichiSticks * 1000
gainU        = winProb × WinU(pe, avgPoints + tableBonus, tsumoOnly)
immediateU   = ThreatCostU(cand.Scored.Option.Tile, threats, input, seen, pe)

primaryWind  = seat wind of the threat with the largest EstimatedLoss (−1 if unknown)
expectedFutureDraws = min(remainingDraws / 4.0, riichiThreats > 0 ? 4.2 : 5.0) × 0.75          // same as today

if willRiichi:
    perDrawDealIn  = riichiThreats > 0 ? 0.056 × min(2, threats.Count) : 0.038                    // same as today
    cumFutureDealIn = (1 − winProb × 0.60) × (1 − (1 − perDrawDealIn)^expectedFutureDraws)       // same as today
    ongoingU = cumFutureDealIn × pe.DealInLoss((int)avgThreatLoss, primaryWind)
             + (1 − winProb) × pe.PointLoss(1000)
else:
    basePoints = (yakuless dama vs riichi) ? 520 : (riichiThreats > 0 ? 220 : 120)                // same as today
    ongoingU = pe.PointLoss((int)(basePoints × threats.Count))

pushU = gainU − immediateU − ongoingU
```

Fold baseline:

```
foldU = −ThreatCostU(safest tile, threats, input, seen, pe)
        − pe.PointLoss((int)EstimateFoldDrain(threats, ctx.RemainingDraws, riskAversion: 1.0))
```

Decision, mirroring the existing structure:

1. Pick the candidate and riichi/dama choice with the highest `pushU`.
2. If the chosen cut has `Danger.Score <= 12` → push (existing rule, unchanged).
3. Else if `pushU >= foldU` → push.
4. Else fold.

Keep the reason strings as they are; append ` [U]` to them when the utility path made the decision so logs can tell the paths apart.

When `useU` is false, the existing code path must run unchanged.

## Part D — Uncontested riichi vs dama

In `ShouldDeclareRiichi`, after the existing guards for `canRiichi`, `SmartDama`, `liveWaits <= 0`, the yakuman check, and the furiten check — and **before** the `if (tenpai.DamaLiveWinTiles == 0)` block — insert:

```
if (input.Options.PlacementEv)
{
    PlacementEval pe = PlacementEval.Create(input.Context);
    if (pe.IsStateKnown && input.Context.IsLateMatch)
        return DecideRiichiByUtility(choice, input, tenpai, pe, out isDama);
}
```

`DecideRiichiByUtility`:

```
bonus = ctx.Honba * 300 + ctx.RiichiSticks * 1000
pR = tenpai.AvgPoints > 0 ? clamp(tenpai.RiichiValue / (100.0 × tenpai.AvgPoints), 0, 0.90) : 0
lockRisk = 0.07 × min(1.0, rem / 40.0) × pe.DealInLoss(5600, -1)           // extra deal-in exposure from being locked
riichiU = pR × WinU(pe, tenpai.AvgPoints + bonus, tsumoOnly: choice.IsFuriten)
          − (1 − pR) × pe.PointLoss(1000)
          − lockRisk

if tenpai.DamaLiveWinTiles > 0:
    pD = tenpai.DamaAvgPoints > 0 ? clamp(tenpai.DamaValue / (100.0 × tenpai.DamaAvgPoints), 0, 0.90) : 0
    damaU = pD × WinU(pe, tenpai.DamaAvgPoints + bonus, tsumoOnly: choice.IsFuriten)
else:                                    // no yaku without riichi: dama can only win by self-draw
    damaU = (pR × 0.35) × pe.WinGain(tenpai.DamaTsumoAvgPoints + bonus, tsumo: true)

riichi = riichiU > damaU
isDama = !riichi
return riichi
```

Outside the late half of the match, or when the state is unknown, the existing rule ladder runs unchanged.

## Unit tests (`tests/MahjongXiv.Engine.Tests/PlacementEvTests.cs`)

Every test sets `Options = EvalOptions.Default with { PlacementEv = true }` and builds a full context: `AllScores`, `AllSeatWinds`, `SeatWind`, `RoundNumber`, `IsQuickMatch = true`, `OwnScore`. Use existing tests in `TurnPolicyTests.cs` as templates for hands and threats. For each test also assert the reason or flags so a wrong path cannot pass by accident.

1. **Last hand, 1st place with a 12,000 lead, non-dealer, closed tenpai with a yaku (e.g. tanyao pinfu), no threats:** stays dama (`DeclareRiichi == false`, `IsDama == true`).
2. **Last hand, 4th place, 6,000 behind 3rd, non-dealer, closed tenpai whose dama value is about 2,000 but riichi value averages above 6,000:** declares riichi.
3. **Last hand, 4th place, facing one non-dealer riichi, live tenpai, the only tenpai cut is a dangerous live middle tile:** pushes (deal-in cannot lower the placement).
4. **Last hand, 1st place with a 10,000 lead, facing one riichi, cheap tenpai (about 2,000), the tenpai cut is a live middle tile:** folds.
5. **First hand, equal scores, same hand and threat as test 4:** record what the flag-off engine does and assert the flag-on engine makes the same push/fold choice (early in the match rating and points are nearly proportional).
6. **Flag off equivalence:** for three of the existing `TurnPolicyTests` scenarios with threats, `Decide` with `PlacementEv = false` returns the same discard, riichi flag, and fold flag as `EvalOptions.Default` did before this step (i.e. unchanged).
7. **Mid-match (`RoundNumber = 1`, not late):** uncontested riichi decision is identical with the flag on and off.

If a scenario does not produce the stated result, first check your hand actually has the properties described (print the alternatives). Fix the scenario, not the assertion, unless the engine logic is wrong per this spec.

## Gate

```bash
... MahjongXiv.Simulator.dll vsbase 200 42          # must still be exactly 2.5000 ± 0.0000 (flag off)
... MahjongXiv.Simulator.dll gate placementev=on
```

Follow `00-COMMON.md` section 5 for accept/reject. If rejected, the two permitted retunes may only touch: the `0.6 / 0.4` ron/tsumo mix, the `0.07` lock-risk factor, and the `0.35` self-draw factor. Do not touch the win-probability formula or the fold-drain constants.

Then run and record the cumulative runs from `00-COMMON.md` section 6.

## Do not

- Do not delete `ComputeRiskAversion` or the points path.
- Do not change 1-shanten or 2+-shanten logic (Step 6).
- Do not change `DangerCalculator` or `DiscardEvaluator` beyond adding the flag.
