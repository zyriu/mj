# Step 04 — `PlacementModel`: from points to placement utility

Read `00-COMMON.md` first. Branch: `opt/step-04` from `opt/step-03`.

## Goal

Build the engine component that answers: "given these four scores and this many hands left, what is my expected rating outcome, and how much does it change if I win X or lose Y?" Later steps use it to replace raw-point comparisons. **This step changes no decisions.** `vsbase 200 42` must still print exactly `2.5000 ± 0.0000` when you finish.

## Design (implement exactly this; do not substitute a Gaussian or other approximation)

Rating utility per final place: `[+30, +10, −10, −30]`.

The future of the match is modelled with a fixed **one-hand outcome kernel**: a small list of "what can happen in one hand" with probabilities. For one hand left the list is enumerated exactly. For two or more hands left, a pre-generated table of sampled cumulative outcomes is used.

### 4.1 Seat frame

Inside the model, seats are numbered 0–3 in **initial seat order** (seat 0 was East in the first hand). Ties in final score rank the lower seat index higher. The dealer of a given hand is a seat index.

### 4.2 Kernel

New file `MahjongXiv.Engine/PlacementKernel.cs`:

```csharp
public sealed record PlacementKernel
{
    public double DrawProbability { get; init; } = 0.15;
    public double TenpaiAtDrawProbability { get; init; } = 0.42;   // each seat independently
    public double TsumoShare { get; init; } = 0.38;                // of wins
    public double DealerWinWeight { get; init; } = 1.15;           // non-dealers have weight 1.0
    /// Ron value for a non-dealer winner and its probability. Dealer winners score 1.5x (rounded up to 100).
    public IReadOnlyList<(int Points, double Probability)> Levels { get; init; } =
        [(1300, 0.17), (2600, 0.26), (5200, 0.24), (8000, 0.22), (12000, 0.08), (16000, 0.03)];

    public static readonly PlacementKernel Human = new();
}
```

One-hand outcomes for a given dealer seat `d` (each is a probability and four point changes):

- **Exhaustive draw**, total probability `DrawProbability`: all 16 tenpai/noten patterns, each seat tenpai independently with `TenpaiAtDrawProbability`. 0 or 4 tenpai → no change. Otherwise tenpai seats share +3,000 and noten seats share −3,000.
- **Win**, total probability `1 − DrawProbability`: winner seat `w` with probability proportional to its weight (`DealerWinWeight` if `w == d`, else 1). Level `(P, p)` from `Levels`; if `w == d`, `P = RoundUp100(P × 1.5)`.
  - Ron, probability `1 − TsumoShare`: the payer is each of the other three seats with probability 1/3. Winner `+P`, payer `−P`.
  - Tsumo, probability `TsumoShare`:
    - winner is dealer: each other seat pays `RoundUp100(P / 3)`;
    - winner is not dealer: the dealer pays `RoundUp100(P / 2)`, the other two pay `RoundUp100(P / 4)` each;
    - the winner receives the sum of the payments.

That is 16 + 4 × 6 × 4 = 112 outcomes per dealer seat. Build the four lists once per kernel instance (lazily, thread-safe via `Lazy<T>`). Probabilities of each list must sum to 1 (assert in a test with tolerance `1e-9`).

### 4.3 Model

New file `MahjongXiv.Engine/PlacementModel.cs`:

```csharp
public static class PlacementModel
{
    public static ReadOnlySpan<double> RatingWeights => [30, 10, -10, -30];

    /// Fills probs[0..3] with P(final place = 1..4) for seat `self`.
    public static void PlaceProbabilities(ReadOnlySpan<int> scores, int self, int dealerSeat, int handsToPlay,
                                          Span<double> probs, PlacementKernel? kernel = null);

    /// Expected utility for `self` = sum(probs[i] * weights[i]).
    public static double Value(ReadOnlySpan<int> scores, int self, int dealerSeat, int handsToPlay,
                               ReadOnlySpan<double> weights, PlacementKernel? kernel = null);

    /// 1-4. Counts seats with a higher score, or an equal score and a lower index.
    public static int Place(ReadOnlySpan<int> scores, int self);
}
```

`handsToPlay` = number of hands still to be played, counting the one about to start. Rules:

1. Any score below 0, or `handsToPlay <= 0` → terminal: probability 1 on `Place(scores, self)`.
2. `handsToPlay == 1` → exact: for every outcome of the dealer's list, add its probability to `Place(scores + change, self)`. Dealer repeats are ignored here (the hand after is treated as the end).
3. `handsToPlay >= 2` → sampled: use the table for `n = min(handsToPlay, 8)` and `dealerSeat`. Each of `K = 512` entries is a cumulative four-seat change. Add `1/K` to `Place(scores + entry, self)` for each.

Sample table generation (once per kernel, lazily): for each `n` in 2..8 and each `d0` in 0..3, create `new Random(20260101 + n * 4 + d0)`; each of the 512 entries is the sum of `n` outcomes drawn from the outcome lists of dealers `d0, d0+1, … (mod 4)` in that order, each drawn by its probability (cumulative search on `rng.NextDouble()`). Store as `int[]` of length `512 × 4`.

No heap allocation per `PlaceProbabilities` call (use `stackalloc` for the four temporary scores).

### 4.4 `EvalContext` addition

In `DiscardEvaluator.cs`, add to `EvalContext`:

```csharp
/// Seat winds (0-3) of the players in AllScores, index-aligned (index 0 = self). Null when unknown.
public IReadOnlyList<int>? AllSeatWinds { get; init; }
```

Populate it:

- Simulator `HandSimulator.EvalCtx`: the same order used for `allScores` (self first, then the other seats in ascending seat index); wind of seat `s` is `(s − dealer + 4) % 4`.
- Plugin `LiveBoard.BuildEvalContext`: from `board.Panels[i].Wind` via `EmjStrings.WindToIndex`; if any of the four is −1, leave `AllSeatWinds` null.

Baseline adapters do not have this field; they simply do not copy it.

### 4.5 `PlacementEval` — the per-decision helper

New file `MahjongXiv.Engine/PlacementEval.cs`. A `sealed class` built once per decision.

```csharp
public sealed class PlacementEval
{
    public static PlacementEval Create(EvalContext ctx, PlacementKernel? kernel = null);

    /// True when all four scores and the hand number are really known (not defaults).
    public bool IsStateKnown { get; }
    public int HandsToPlay { get; }          // including the current hand
    public bool SelfIsDealer { get; }

    /// Value if the current hand ends with no point change and the dealership passes.
    public double Neutral { get; }

    /// Value after the current hand ends with these changes. deltaByWind[w] = change for the player whose seat wind is w.
    public double AfterHand(ReadOnlySpan<int> deltaByWind, bool dealerRepeats);

    public double WinGain(int points, bool tsumo, int payerWind = -1);   // >= 0 normally
    public double DealInLoss(int points, int winnerWind);                // >= 0 normally
    public double TsumoLoss(int points, int winnerWind);                 // our share when an opponent tsumos
    public double PointLoss(int points);                                 // we lose `points`, nobody gains (riichi stick, drain)
    public double KeitenSwing();                                         // value(tenpai at draw) - value(noten at draw)
}
```

`Create` mapping:

- Scores: `ctx.AllScores` if it has 4 entries, else `[ctx.OwnScore, 25000, 25000, 25000]`.
- Winds: self wind = `ctx.SeatWind` if 0–3, else 1. Others = `ctx.AllSeatWinds` if present and a permutation of 0–3 together with self; else the three remaining winds in ascending order.
- `k = ctx.RoundNumber >= 0 ? ctx.RoundNumber % 4 : 0`. Model seat of a player = `(wind + k) % 4`. Dealer seat = `k % 4`.
- `HandsToPlay = ctx.RoundNumber >= 0 ? max(1, (ctx.IsQuickMatch ? 4 : 8) − ctx.RoundNumber) : (ctx.IsQuickMatch ? 2 : 4)`.
- `IsStateKnown = ctx.AllScores is { Count: 4 } && ctx.RoundNumber >= 0`.

`AfterHand(delta, dealerRepeats)`:

1. `scores' = scores + delta` (mapped from wind to model seat).
2. Any score below 0 → terminal value.
3. Not `dealerRepeats` → `Value(scores', self, (dealerSeat + 1) % 4, HandsToPlay − 1)`.
4. `dealerRepeats` and `HandsToPlay == 1` and the dealer is in 1st in `scores'` → terminal value (the match ends when a leading dealer keeps the seat in the last hand).
5. Otherwise (`dealerRepeats`) → `Value(scores', self, dealerSeat, HandsToPlay)`.

`Neutral = AfterHand(zeros, dealerRepeats: false)`, computed once and cached.

Helpers (all use rating weights):

- `WinGain(points, tsumo, payerWind)`:
  - ron with `payerWind` 0–3 (not self): self `+points`, payer `−points`.
  - ron with `payerWind == -1`: average of the three opponents as payer.
  - tsumo: split exactly as in 4.2 (by whether self is dealer); self gets the sum.
  - result = `AfterHand(delta, dealerRepeats: SelfIsDealer) − Neutral`.
- `DealInLoss(points, winnerWind)`: self `−points`, winner `+points`; `winnerWind == -1` → average over the three opponents. Result = `Neutral − AfterHand(delta, dealerRepeats: winnerWind == 0)`.
- `TsumoLoss(points, winnerWind)`: winner (an opponent) tsumos; all three others pay as in 4.2; result = `Neutral − AfterHand(...)`. `winnerWind == -1` → average over opponents.
- `PointLoss(points)`: self `−points` only; result = `Neutral − AfterHand(delta, false)`.
- `KeitenSwing()`: average over the three opponents `o` of
  `AfterHand(self +1500, o +1500, the other two −1500 each; dealerRepeats: SelfIsDealer || o is dealer)` minus
  `AfterHand(self −1000, o +3000, the other two −1000 each; dealerRepeats: o is dealer)`.

## Unit tests (`tests/MahjongXiv.Engine.Tests/PlacementModelTests.cs`)

Kernel and model:

1. Outcome probabilities sum to 1 for each dealer seat; every outcome's four changes sum to 0.
2. `Place`: `[30000, 30000, 20000, 20000]` → seat 0 is 1st, seat 1 is 2nd, seat 2 is 3rd, seat 3 is 4th.
3. Terminal: `handsToPlay = 0` gives probability exactly 1 on the current place.
4. Bust: a negative score gives the terminal answer even with `handsToPlay = 5`.
5. Probabilities always sum to 1 (`1e-9`) for `handsToPlay` 1, 2, 5, 8.
6. Determinism: two identical calls return identical values.
7. Equal scores, `handsToPlay = 4`: every seat's four probabilities are each between 0.15 and 0.35.
8. A 40,000-point lead with `handsToPlay = 1`: P(1st) > 0.97.
9. Monotonic: for `handsToPlay` 1 and 4, adding 4,000 points to self (taking them from the leader) never lowers `Value`.

`PlacementEval` (build `EvalContext` with `AllScores`, `AllSeatWinds`, `RoundNumber`, `IsQuickMatch = true`, `SeatWind`):

10. Last hand (`RoundNumber = 3`), self non-dealer in 2nd, 5,000 behind 1st, well clear of 3rd: `WinGain(8000, tsumo: false, payerWind: <1st's wind>)` equals exactly `20.0`; `WinGain(1000, false, <3rd's wind>)` equals exactly `0.0`.
11. Last hand, self non-dealer in 4th: `DealInLoss(8000, <non-dealer winner>)` equals exactly `0.0`.
12. Last hand, self **dealer** in 4th, 3,000 behind 3rd: `WinGain(2000, false, -1)` is greater than 0 (the match continues after a dealer win).
13. Last hand, self dealer in 1st: `WinGain(1500, false, -1)` is ≥ 0 and equals the terminal difference (match ends).
14. First hand, equal scores: `WinGain(8000, …) > WinGain(2000, …) > 0`, `DealInLoss(8000, …) > DealInLoss(2000, …) > 0`, `PointLoss(1000) > 0`, `KeitenSwing() > 0`.
15. Unknown state (`RoundNumber = -1`, no `AllScores`): `IsStateKnown` is false and all helpers return finite numbers.
16. Wind mapping: with `RoundNumber = 2`, the player whose wind is 0 is treated as dealer (verify through `SelfIsDealer` and through `DealInLoss` to a dealer vs non-dealer differing in the last hand).

## Simulator additions

Two new modes in `Program.cs` (both self-play of `V4Baseline` in all four seats; add `full` for full matches):

**`calibrate [n] [seed]`** — prints what the simulator's hands look like, for comparison with `PlacementKernel.Human`:

```
calibrate (quick-east): 2000 matches, 11340 hands
  draw 31.9%   tsumo share of wins 48.7%   dealer share of wins 27.1%   tenpai at draw 44.0%
  non-dealer ron-equivalent levels: <=1999 12.1%  2000-3899 24.0%  3900-6399 22.5%  6400-9999 27.0%  10000-13999 10.1%  14000+ 4.3%
```

For level statistics convert each win to its non-dealer ron equivalent: dealer wins divide by 1.5; tsumo wins use the total received.

**`placement-check [n] [seed]`** — measures how well the model predicts final placement:

- At the start of every hand, for each seat, compute `PlaceProbabilities` using a kernel built from the `calibrate` numbers of the same format (add it as `SimKernels.V4Quick` / `SimKernels.V4Full` in the simulator project, constants pasted from your `calibrate 2000 42` and `calibrate full 1000 42` runs; map the six level buckets to the six `Levels` point values).
- Model seat frame: simulator seat index is already initial order; `dealerSeat` = current dealer; `handsToPlay` = dealerships remaining including the current one.
- After the match, score each prediction against the seat's actual final place.
- Print, for P(1st) and for P(4th): a 10-bin reliability table (bin range, count, mean predicted, observed frequency) and the expected calibration error `ECE = Σ (count_bin / total) × |mean predicted − observed|`. Also print the mean log-loss over the four-way prediction and, for reference, `ln 4 = 1.386`.

## Acceptance

- All tests pass; simulator and plugin build with 0 warnings.
- `vsbase 200 42` prints exactly `2.5000 ± 0.0000`.
- `placement-check 2000 42` and `placement-check full 1000 42`: ECE for P(1st) and for P(4th) each ≤ 0.04, and log-loss < 1.386. Paste both outputs.
  - If ECE is above 0.04, first check the seat/dealer mapping and the kernel constants. You may adjust `SimKernels` values to match `calibrate` more closely. **Do not change `PlacementKernel.Human` and do not change the model design to pass this check.** If it still fails, report the numbers.
- Paste the `calibrate` outputs next to the `Human` constants in `RESULTS.md`.
- Micro-benchmark (a simple `Stopwatch` loop in a test or the simulator): `PlaceProbabilities` with `handsToPlay = 4` averages under 10 µs per call. Report the figure.

## Do not

- Do not call `PlacementModel` or `PlacementEval` from `TurnPolicy`, `CallPolicy`, or `DiscardEvaluator` yet.
- Do not add a lobby-rating or current-rating input anywhere.
- Do not use different utility weights for different places beyond `[30, 10, −10, −30]`.
