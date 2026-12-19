# Step 01 — Simulator rule fidelity

Read `00-COMMON.md` first. Branch: `opt/step-01` from `opt/plan`.

## Goal

Make the match simulator follow FFXIV's rules where they affect final placement, and make its money flow provably correct. **Do not change anything in `MahjongXiv.Engine/` or `MahjongXiv/`.** Only `tools/MahjongXiv.Simulator/` and a new test project.

## Why

Every later step is judged by this simulator. Today it pays only the first of two simultaneous rons, never ends the last hand early, and stops matches at an arbitrary hand count.

## Files you will touch

- `tools/MahjongXiv.Simulator/HandSimulator.cs`
- `tools/MahjongXiv.Simulator/MatchSimulator.cs`
- `tools/MahjongXiv.Simulator/Program.cs` (output only)
- `tools/MahjongXiv.Simulator/MahjongXiv.Simulator.csproj` (add `InternalsVisibleTo`)
- new `tools/MahjongXiv.Simulator/Settlement.cs`
- new `tests/MahjongXiv.Simulator.Tests/` (xUnit project, same package versions as `tests/MahjongXiv.Engine.Tests`)
- `MahjongXiv.slnx` (add the new test project under `/tests/`)

## Required changes

### A. Extract payment logic into `Settlement.cs`

Create `internal static class Settlement` with pure functions that take plain values and return a new `int[4]` of point changes (never mutate inputs). Move the arithmetic out of `ScoreTsumo`, `ScoreRon`, and `ScoreExhaustiveDraw` into it; those methods then call `Settlement`.

```csharp
// honba = current honba counter, pot = number of 1,000-point sticks on the table.
static int[] Tsumo(int winner, int dealer, int honba, int pot, TsumoSplit split);
static int[] Ron(IReadOnlyList<(int Seat, int Points)> winners, int discarder, int honba, int pot);
static int[] ExhaustiveDraw(bool[] tenpai);
```

Rules:

- **Tsumo:** each other seat pays its share (`split.DealerPay` if that seat is the dealer and the winner is not, else `split.NonDealerPay`) plus `honba × 100`. Winner receives the sum plus `pot × 1000`.
- **Ron, one or two winners:** `winners` is ordered by turn order starting from the seat after the discarder. The discarder pays each winner that winner's `Points`. Honba (`honba × 300`) and the pot (`pot × 1000`) go **only to the first winner** in that order; the discarder pays the honba once.
- **Exhaustive draw:** 0 or 4 tenpai → no payments. Otherwise tenpai seats split 3,000 and noten seats split −3,000 (`3000 / count`, as the current code does).

The existing riichi-stick deduction (`deltas[turn] -= 1000` when riichi is declared) stays where it is; `Settlement` results are added on top of the running `deltas`.

### B. Double ron and triple ron

In `CheckRonOnTile`, collect **all** seats that can legally ron the tile (complete hand, not furiten, has yaku), in turn order from the discarder.

- 1 or 2 winners → score with `Settlement.Ron`.
- 3 winners → abortive draw (see D): no payments.

`HandOutcome` changes:

- Keep `Winner`, `WinHan`, `WinPoints` for the first winner.
- Add `SecondWinner` (default `-1`), `SecondWinHan`, `SecondWinPoints`.
- `DealInLoss` is the total the discarder paid (both hands plus honba).
- `DealerKeeps` is true if **either** winner is the dealer.
- Add `bool AbortiveDraw`.

`MatchSimulator` statistics: count a win for each winner (`stats.Wins[seat]++`), add both hands to `WinPointsTotal` / `WinHanTotal`, count one `Rons` and one deal-in. Add a field `WinCount` (number of winning hands, so double ron adds 2) and use it as the divisor for "avg win" in `Program.cs`.

Chankan (robbing a kan) goes through the same function and must also support two winners.

### C. Match ending

In `MatchSimulator.Play`:

1. Remove the `maxHands` limits of 16 and 28. Replace with a safety cap of 64 hands; if it is ever hit, throw `InvalidOperationException` (it indicates a bug).
2. **All-last early ending.** "All-last" is the final dealership (`dealerships == maxDealerships`). After an all-last hand where the dealer keeps the seat (dealer won, or dealer was tenpai at an exhaustive draw): if the dealer is in 1st place after the hand (highest score; ties go to the lower seat index), the match ends. Otherwise play continues with the same dealer.
3. **Leftover riichi sticks** at match end go to the 1st-place seat (`scores[first] += pot × 1000`).
4. Bust rule stays: the match ends as soon as any score is below 0. A score of exactly 0 continues.
5. Tie-break stays: equal scores rank by lower seat index (seat 0 is the first dealer).

### D. Abortive draws

An abortive draw ends the hand with no payments, the dealer keeps the seat, honba increases by 1, and sticks stay on the table. Return a `HandOutcome` with `AbortiveDraw = true`, `ExhaustiveDraw = false`, `DealerKeeps = true`, `SticksLeft = pot`, `Winner = -1`. In `MatchSimulator` it counts in a new `stats.Abortive` counter (not in `Draws`) and always increments honba.

Implement these three:

1. **Triple ron** (from B).
2. **Four kans by more than one player:** when a kan is completed and `wall.KanCount == 4` and the four kans are not all in one player's melds, the hand ends as an abortive draw immediately after that kan's replacement draw is taken (before the discard).
3. **Nine terminals:** on a player's first draw of the hand, if no call has happened yet in the hand and the 14 tiles contain 9 or more *different* terminal/honor types, ask `CallPolicy.EvaluateNineTerminals(p.Counts)`; if `Redeal` is true, abortive draw.

Do **not** implement: four identical winds on the first turn, nagashi mangan, open kan from a discard, temporary furiten. List them under "Not modelled" in `RESULTS.md`.

### E. Output

In `Program.cs` self-play output, add the abortive draw count and percentage on the outcomes line. Do not change anything else about modes or arguments in this step.

## Tests (new project `tests/MahjongXiv.Simulator.Tests`)

Add `<InternalsVisibleTo Include="MahjongXiv.Simulator.Tests" />` to the simulator csproj. The test project references the simulator project.

Required tests:

1. `Settlement.Tsumo`, non-dealer winner, 3 han 30 fu (`DomanScoring.TsumoPayments(3, 30, dealer: false)` → 1000/2000), honba 2, pot 1: dealer pays 2,200, the two others 1,200 each, winner receives 5,600. Sum of the array is `+1000` (the pot).
2. `Settlement.Tsumo`, dealer winner: three equal payments.
3. `Settlement.Ron`, single winner, honba 1, pot 2: discarder `−(points + 300)`, winner `+(points + 300 + 2000)`.
4. `Settlement.Ron`, two winners: discarder pays both hands plus one honba; first winner gets honba and pot; second gets only the hand.
5. `Settlement.ExhaustiveDraw` for 0, 1, 2, 3, 4 tenpai seats.
6. **Conservation:** play 200 quick matches and 100 full matches of self-play (`Policies.Shipped` in all seats, seeds derived from a fixed number). After every match the four final scores sum to exactly 100,000.
7. **Termination:** in those same matches, no match exceeds 64 hands, and every match has between 4 and 64 hands (quick) or 8 and 64 (full) unless it ended by a bust (some score below 0).
8. **Early ending:** unit-test the all-last decision as a pure helper. Extract `internal static bool EndsAfterAllLastRepeat(int[] scores, int dealer)` in `MatchSimulator` and test: dealer strictly first → true; dealer tied for first with a lower-index seat → false; dealer tied for first with a higher-index seat → true; dealer second → false.

## Acceptance

- All unit tests pass (engine tests still 115, plus the new ones).
- Simulator and plugin build with 0 warnings.
- Run and paste into `RESULTS.md`:
  - Self-play, quick: arguments `300 42` (self-play has no mode keyword in this step).
  - Self-play, full: arguments `full 300 42`.
  - `lobby 300 42` and `full lobby 150 42`.
- These are the new reference numbers. Expect them to differ slightly from the pre-step baseline; that is fine. Record hands/s from the `300 42` run as the speed reference.

## Do not

- Do not touch engine or plugin code.
- Do not add policies, modes, or statistics beyond what is listed.
- Do not "fix" decision logic you think is wrong; note it in `RESULTS.md` instead.
