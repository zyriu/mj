# Step 07 — Calling (pon / chi)

Read `00-COMMON.md` first.

## Goal

The engine opens its hand in about 18% of hands; strong human players do so in about 35%. This step widens calling in six separate, individually gated ways. Part A is a correctness fix with no flag. Parts B–F each have a flag.

All logic is in `MahjongXiv.Engine/CallPolicy.cs`. Read `EvaluatePon`, `EvaluateChi`, `ShouldAcceptYakuhaiCall`, `TryFindCleanTanyaoCut`, `TryFindAtozukeCut`, `TryFindFlushCut`, and `DoraValueAfterCut` fully first.

## Plumbing (do this first, no behaviour change)

1. New record in `CallPolicy.cs`:

   ```csharp
   public sealed record CallExtras
   {
       public bool OfferedIsAka { get; init; }
       public IReadOnlyList<ThreatInfo>? Threats { get; init; }
       public EvalOptions Options { get; init; } = EvalOptions.Default;
       public static readonly CallExtras None = new();
   }
   ```

2. Add a last optional parameter `CallExtras? extras = null` to `EvaluatePon`, `EvaluateChi`, and `ShouldPon`. Inside, `extras ??= CallExtras.None`.
3. Simulator `LivePolicies`: pass `new CallExtras { OfferedIsAka = q.TileIsAka, Threats = q.Threats, Options = options }`.
4. Plugin `LiveBoard.ComputeCallAdvice`: pass `new CallExtras { OfferedIsAka = lastDiscardIsAka, Threats = Threats }`.
5. Confirm `ab 200 42` prints exactly `2.5000 ± 0.0000` before going on (with all new flags off and `OfferedIsAka` not yet used).

Flags to add to `EvalOptions` (all default `false`, all `false` in `Legacy`): `CallToitoi`, `CallLoose`, `CallKeiten`, `CallThreatAware`, `CallPlacement`.

## Part A — Called red five counts as dora (no flag)

When the offered tile is a red five, the meld contains a guaranteed dora.

- In both `EvaluatePon` and `EvaluateChi`, build `openCtx = ctx with { Closed = false, MeldAka = ctx.MeldAka + (extras.OfferedIsAka ? 1 : 0) }` and use `openCtx` for `DiscardEvaluator.Rank`.
- Everywhere `DoraValueAfterCut(…, ctx, …)` is called inside these two methods and their helpers, pass `openCtx` so the extra red five is counted (it reads `ctx.MeldAka`).

Tests: a 0-dora kuitan pon that is declined with a normal 5p becomes accepted when `OfferedIsAka = true` (pick a case where the existing rule needs exactly 1 dora). And the reason string reports 1 dora.

This is a correctness fix, so it has no flag and no gate. Run `vsbase 2000 42` before and after Part A and record both outputs.

## Part B — Toitoi route (`CallToitoi`)

Only in `EvaluatePon`, tried after the flush route and before the final "no viable open yaku" return.

Conditions (all required):

1. `extras.Options.CallToitoi`.
2. No existing meld is a chi.
3. `ctx.RemainingDraws >= 12`.
4. Pick the cut: the first entry in `postDiscards` with `Option.Shanten == bestShanten` whose tile has exactly 1 copy in `after` (an isolated tile). If none, the route fails.
5. Toitoi distance after that cut. Let `hand = after` minus the cut, `setsNeeded = 4 − newMelds.Count`, `t = min(setsNeeded, number of tile types with count ≥ 3)`, `p = number of tile types with count == 2`.
   `toitoiShanten = 2 × setsNeeded − 2 × t − min(p, setsNeeded + 1 − t)`.
   Require `toitoiShanten <= 1`.
6. Value: `toitoiShanten == 0`, or dora count ≥ 1 (`DoraValueAfterCut` with `excludeTerminalsAndHonors: false`), or `ctx.Dealer`, or the hand holds a pair of a yakuhai tile.

Return `new PonSuggestion(true, cut, bestShanten, "toitoi pon", value)`.

Tests: (a) `33m 55p 77s 99s 2z` + existing pon, offered 3m, 1 dora → take, reason "toitoi pon"; (b) same with an existing chi meld → not via toitoi; (c) toitoi distance 2 → decline; (d) helper formula: `333 55 77` with `setsNeeded = 2` → 0; `33 55 77 x` → 1; `333 555 77` → −1.

Gate: `gate calltoitoi=on`.

## Part C — Looser speed thresholds (`CallLoose`)

Exact edits, each active only when `extras.Options.CallLoose` is true (thread a `bool loose` parameter into the two helpers):

1. `ShouldAcceptYakuhaiCall`, `postShanten == 1`, `callingYakuhai == true` → return `true` unconditionally.
2. `ShouldAcceptYakuhaiCall`, `postShanten == 2`, `callingYakuhai == true` → additionally accept when `ctx.RemainingDraws >= 30`.
3. `TryFindCleanTanyaoCut`, `targetShanten == 0` → `minDora = 0` whenever `sd.LiveWinTiles >= 4`.
4. `TryFindCleanTanyaoCut`, `targetShanten == 1` → `minDora = 0` when `sd.Option.UkeireCount >= 12 && ctx.RemainingDraws <= 46`; otherwise `minDora = 1` when `sd.Option.UkeireCount >= 8`; otherwise unchanged.

Tests: one accept/decline pair for each of the four edits (declined with the flag off, accepted with it on).

Gate: `gate callloose=on`. If rejected, you may gate the four edits separately by temporarily splitting the flag (two retunes total still applies); keep only the sub-edits that together pass.

## Part D — Keiten: call for tenpai near the end (`CallKeiten`)

Being tenpai at an exhaustive draw is worth 1,000–3,000 points and keeps the dealership.

In both `EvaluatePon` and `EvaluateChi`, as the last route before returning "no viable open yaku" (and for chi, per combination):

Conditions:

1. `extras.Options.CallKeiten`.
2. `ctx.RemainingDraws <= 10`.
3. Current shanten is 1 and the post-call best shanten is 0.
4. A post-call cut with `Option.Shanten == 0` exists whose danger is acceptable: if `extras.Threats` is non-empty, `DangerCalculator.Assess(cutTile, extras.Threats, seen, ctx.RoundWind, ctx.DoraIndicators, ctx.RemainingDraws).Score <= 12`; with no threats any cut qualifies. Choose the qualifying cut with the lowest danger score.
5. The hand does not need a yaku for this route.

Return the suggestion with reason `"keiten pon"` / `"keiten chi"`.

Because the methods start with `if (… || opponentRiichi) return …`, restructure: when `opponentRiichi` is true and neither `CallKeiten` nor `CallThreatAware` is on, return exactly as today. When either is on, continue, but every route **other than** keiten (Part D) and the riichi exception (Part E) must still be skipped while `opponentRiichi` is true. Implement this with a single `bool normalRoutesAllowed = !opponentRiichi;` guard around the existing routes.

Tests: (a) 8 draws left, 1-shanten yakuless, call gives tenpai, no threats → take; (b) same with 20 draws left → decline; (c) with a riichi threat and only dangerous cuts → decline; (d) with a riichi threat and a genbutsu cut → take.

Gate: `gate callkeiten=on`.

## Part E — Threat-aware calling (`CallThreatAware`)

Two rules.

1. **High-value tenpai into a riichi.** When `opponentRiichi` is true: allow the call only if the post-call hand is tenpai through one of the existing yaku routes, that cut's `AvgWinPoints >= (ctx.Dealer ? 11000 : 7700)`, and the cut's danger score against `extras.Threats` is 0. To implement: run the existing routes in a "probe" mode to find the suggestion they would have returned, then apply these three checks. Reason: prefix the existing reason with `"vs riichi: "`.
2. **Do not call into a hard open threat with a dangerous follow-up.** When not facing a riichi, `extras.Threats` contains a threat with `IsHardThreat`, and the chosen route's follow-up cut has danger score ≥ 40 against the threats: decline with reason `"follow-up cut too dangerous"`.

Tests: (a) mangan tenpai call with a genbutsu cut vs riichi → take; (b) same hand, cut is a live tile → decline; (c) 2,000-point tenpai with genbutsu cut vs riichi → decline; (d) flush-threat opponent, follow-up cut is in the flush suit and not in their river → decline; same hand without the threat → take.

Gate: `gate callthreataware=on`.

## Part F — Placement-aware calling (`CallPlacement`)

Requires `PlacementEval` (Step 4). Create it inside the method only when the flag is on.

1. **Lead speed.** Today `allLastLead = ctx.IsAllLast && ctx.Placement() == 1` relaxes many thresholds. With the flag on, use
   `allLastLead = (ctx.IsAllLast && ctx.Placement() == 1) || (ctx.IsLateMatch && ctx.Placement() == 1 && ctx.MarginToLeader() >= 4000)`.
2. **A win that does not help is not worth opening for.** When `pe.IsStateKnown && ctx.IsAllLast && !ctx.Dealer && ctx.Closed` and a route is about to return `Take = true` with post-call shanten 0: compute
   `gain = 0.6 × pe.WinGain(points, tsumo: false) + 0.4 × pe.WinGain(points, tsumo: true) + pe.BaselineShift` with `points = sd.AvgWinPoints + ctx.Honba × 300 + ctx.RiichiSticks × 1000`.
   If `gain < 0.5`, decline with reason `"win would not improve placement"`. (A dealer is excluded because a dealer win continues the match.) The `+ pe.BaselineShift` term is required: it prices the win against the hand going on without us (see `PlacementEval.Otherwise`, added in the Step 5 review). Without it a win is worth 0 to the leader and test (d) fails.

Tests: (a) last hand, 4th, 9,000 behind 3rd, closed hand, 1,000-point yakuhai tenpai pon → decline with that reason; (b) same as dealer → take; (c) same hand in 2nd, 12,000 behind 1st and 12,000 ahead of 3rd, so neither the win nor an opponent's ordinary win changes the place → decline (if the engine takes it, print `gain` and report it instead of loosening the test); (d) same hand in 1st → take (ends the match); (e) third hand of a quick match, 1st by 6,000, a call the flag-off engine declines for lack of dora → take.

Gate: `gate callplacement=on`.

## After all parts

1. Run the cumulative runs (`00-COMMON.md` section 6).
2. Record the call rate printed by `vsbase 2000 42` before the step and after. Report it; there is no target to hit.
3. Plugin build must pass. In `MainWindow`, no UI change is needed; the reason strings already display.

## Do not

- Do not change `EvaluateSelfKan` or `EvaluateNineTerminals`.
- Do not loosen any threshold not listed in Part C.
- Do not remove the kuikae (swap-call) filtering.
- Do not turn on a flag that the gate rejected, even if it "obviously" should help.
