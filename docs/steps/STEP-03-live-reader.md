# Step 03 — Live reader: hand number, honba, sticks, red-five discards

Read `00-COMMON.md` first. Branch: `opt/step-03` from `opt/step-02`.

## Goal

On a live table the engine never learns which hand of the match it is, so every score-aware decision is switched off. Fix that, plus three smaller data gaps. Nothing here can be tested against the real game from this machine, so all logic that can be pure goes into the engine project with unit tests, and the plugin only wires it up.

**The plugin must remain read-only.** You only read UI nodes and text.

## Background you need

- `MahjongXiv/Windows/LiveBoard.cs` polls the game every 200 ms. `TrackBoardDeltas(board)` detects a new hand (`handReset`) and tracks rivers and riichi. `BuildEvalContext(...)` builds the `EvalContext` passed to the engine. Today it never sets `RoundNumber` or `Honba`, and `RiichiSticks` counts only players currently in riichi.
- `EvalContext.RoundNumber` is the zero-based dealership index: 0–3 = East 1–4, 4–7 = South 1–4, −1 unknown. `IsAllLast` and `IsLateMatch` derive from it and from `IsQuickMatch`.
- Seat wind tells us the dealership: the dealer is always East. When the dealership passes, every player's seat wind moves one step backwards (East→North, South→East, West→South, North→West). When the dealer repeats, winds do not change.
- `board.Panels[i]` has `Name`, `Wind` (canonical English string or empty), `Score` (`int?`), `Riichi`. Index 0 is the local player. `EmjStrings.WindToIndex` converts the wind string to 0–3 or −1.
- Whether the game shows a text label like "East 2" is **not confirmed**. Treat the label as optional extra evidence, never as a requirement.

## Part A — `MatchProgressTracker` (engine, pure, unit-tested)

New file `MahjongXiv.Engine/MatchProgressTracker.cs`.

```csharp
public sealed class MatchProgressTracker
{
    /// Zero-based dealership index (0 = East 1), or -1 when unknown.
    public int DealershipIndex { get; private set; } = -1;
    public int Honba { get; private set; }
    /// Riichi sticks left on the table from earlier drawn hands (not counting riichi declared in the current hand).
    public int CarriedSticks { get; private set; }
    public bool HasHand { get; private set; }

    public void Reset();

    /// Call once when a new hand's first readable state is seen.
    public void OnHandStart(int selfSeatWind, IReadOnlyList<int?> scores, bool isQuickMatch,
                            int labelRoundWind = -1, int labelKyoku = -1);

    /// Call once when the current hand is known to be over, before the next OnHandStart.
    public void OnHandEnd(bool exhaustiveDraw, int riichiDeclaredThisHand);
}
```

Behaviour:

`Reset()` → `DealershipIndex = -1`, `Honba = 0`, `CarriedSticks = 0`, `HasHand = false`, forget the previous seat wind and the "last hand was a draw" memory.

`OnHandStart`:

1. If `selfSeatWind` is not 0–3, do nothing and return (cannot interpret).
2. **First hand seen since `Reset`** (`HasHand == false`):
   - If all four scores are present and all equal 25,000 → `DealershipIndex = 0`, `Honba = 0`.
   - Otherwise `DealershipIndex = -1` (we joined mid-match), `Honba = 0`.
3. **Later hands:**
   - `steps = (previousSelfWind − selfSeatWind + 4) % 4`.
   - `steps == 0` (dealer repeated): `Honba += 1`; index unchanged.
   - `steps > 0` (dealership passed): if `DealershipIndex >= 0` then `DealershipIndex += steps`; `Honba = lastHandWasDraw ? Honba + 1 : 0`.
4. **Label override:** if `labelKyoku` is 1–4 and `labelRoundWind` is 0 or 1, set `DealershipIndex = labelRoundWind * 4 + (labelKyoku − 1)`. The label wins over the inferred value. Honba is not affected by the label.
5. **Clamp:** if `DealershipIndex >= 0`, clamp it to at most 3 for a quick match and at most 7 otherwise.
6. Store `selfSeatWind` as previous, set `HasHand = true`, clear the per-hand memory.

`OnHandEnd(exhaustiveDraw, riichiDeclaredThisHand)`:

- `lastHandWasDraw = exhaustiveDraw`.
- `CarriedSticks = exhaustiveDraw ? CarriedSticks + riichiDeclaredThisHand : 0`.
- Calling `OnHandEnd` twice without an `OnHandStart` in between must have no additional effect (guard with a flag).
- Calling `OnHandStart` twice without an `OnHandEnd` in between: the second call must not change `Honba` or `DealershipIndex` except through the label override (guard with the same flag).

### Tests (`tests/MahjongXiv.Engine.Tests/MatchProgressTrackerTests.cs`)

Write one test per bullet:

- Fresh match (all 25,000, self wind South): index 0, honba 0.
- Joined mid-match (scores differ): index −1; after later hands it stays −1 but honba still tracks.
- Dealer wins and repeats: same wind next hand → index unchanged, honba 1; repeats again → honba 2.
- Dealership passes after a win: wind South→East → index +1, honba 0.
- Dealership passes after an exhaustive draw: honba carries +1.
- Sticks: two riichi in a hand that ends in a draw → `CarriedSticks == 2`; next hand ends with a win → 0.
- Full quick match script: 4 dealerships with one repeat; final index is 3 and never exceeds 3.
- Full match: index reaches 7 and clamps there.
- Label override: inferred index 1, label says South 2 → index 5.
- Double `OnHandStart` and double `OnHandEnd` are idempotent.
- `selfSeatWind = -1` is ignored.

## Part B — Round label parser (engine, pure, unit-tested)

New `MahjongXiv.Engine/RoundLabel.cs`:

```csharp
public static class RoundLabel
{
    /// Parses "East 1", "South 3", "East-2", "East: 4", "East Round". Returns false for bare winds ("East").
    /// kyoku is 1-4 when a digit 1-4 follows the wind word, else -1.
    public static bool TryParse(string? text, out int roundWind, out int kyoku);
}
```

Move the logic of `EmjStrings.TryParseRoundWind` here and extend it to return the digit. Keep `EmjStrings.TryParseRoundWind` as a thin wrapper that calls it, so existing callers compile. Tests: each format above, lowercase input, `"East"` → false, `"East 7"` → true with kyoku −1, `"Eastern"` → false, null/empty → false.

## Part C — Wire into the plugin

In `EmjBoardReader`:

1. Add `TryReadRoundInfo(out int roundWind, out int kyoku)`, mirroring `TryReadRoundWind`/`FindRoundWindNode` but returning both values from the first text node `RoundLabel.TryParse` accepts.
2. Red fives in rivers: `ReadRiver` currently keeps only the tile index. Make it also record whether the first image in each slot is a red-five icon (`CollectTilesWithAka` already counts them). Add to `BoardSnapshot`: `public required IReadOnlyList<IReadOnlyList<bool>> RiverAka { get; init; }`, index-aligned with `Rivers`.

In `LiveBoard`:

1. Add fields: `private readonly MatchProgressTracker progress = new();`, `private bool handHadDiscards;`, `private int lastRemainingDraws = 70;`, `private int riichiSeenThisHand;`, `private bool handStartPending = true;`, `private int labelRoundWind = -1, labelKyoku = -1;`, `private bool lastDiscardIsAka;`.
2. Every tick with a non-null board: `lastRemainingDraws = board.EstimatedRemainingDraws` and `riichiSeenThisHand = max(riichiSeenThisHand, number of panels with Riichi)` — but only update these when the river total is ≥ 1, and set `handHadDiscards = true` then.
3. In `TrackBoardDeltas`, inside `if (handReset)`: if `handHadDiscards`, call `progress.OnHandEnd(exhaustiveDraw: lastRemainingDraws <= 1, riichiSeenThisHand)`; then reset `handHadDiscards = false`, `riichiSeenThisHand = 0`, `lastRemainingDraws = 70`, `handStartPending = true`, `labelRoundWind = labelKyoku = -1`, `lastDiscardIsAka = false`.
4. After `TrackBoardDeltas`, when `handStartPending`, the phase is not `BetweenHands`, and the local seat wind is readable (0–3): try `EmjBoardReader.TryReadRoundInfo` (for **all** table types, quick included), then call `progress.OnHandStart(selfWind, the four panel scores, Rules.IsQuickMatch, labelRoundWind, labelKyoku)` and set `handStartPending = false`.
5. `ResetTableState()` (called when the table UI disappears or after a long gap): call `progress.Reset()` and restore the fields above to their initial values.
6. Where `lastDiscardTile` is assigned from a river tile at index `k` of seat `seat`, also set `lastDiscardIsAka = board.RiverAka[seat][k]` (guard the indices). Where `lastDiscardTile` is set to −1, set `lastDiscardIsAka = false`. Expose `public bool LastDiscardIsAka => lastDiscardIsAka;`. Nothing consumes it yet; Step 7 will.
7. In `BuildEvalContext`: set `RoundNumber = progress.DealershipIndex`, `Honba = progress.Honba`, `RiichiSticks = riichiCount + progress.CarriedSticks`. Keep the existing round-wind logic, but when `progress.DealershipIndex >= 0` and the round-wind override is `Auto`, use `RoundWind = progress.DealershipIndex / 4`.
8. Include `ctx.RoundNumber` and `ctx.Honba` in `BuildSignature` so advice recomputes when they change.
9. One-time diagnostic: when `Phase == OurTurn` and `snap.TilesRead != 14 - 3 * snap.MeldCount`, log once per hand via `MjLog.Info` the expected count, the read count, and `snap.SlotTiles`.

Debug command: in `Plugin.OnCommand` add `case "round":` that logs (through `MjLog.Info`) `DealershipIndex`, `Honba`, `CarriedSticks`, the label values, `IsQuickMatch`, `ctx.IsAllLast`, `ctx.IsLateMatch`, and the local seat wind. Expose what you need from `LiveBoard` through a small read-only method such as `DescribeProgress()`. Add `round` to the help message.

Advisor window: find where `MainWindow` draws the board summary (guarded by `Cfg.ShowBoardSummary`) and add the hand label there: `East 3`, plus ` · all-last` when `IsAllLast`, plus ` · honba N` when N > 0; show `hand ?` when the index is −1.

## Part D — Documentation

Append to `docs/LIVE-VERIFICATION.md`:

- **5. Hand tracking:** start the plugin before East 1; run `/mj round` on East 1 and after each hand; expected values; what to report if the index is wrong or −1.
- **6. Round label:** if `/mj round` prints label −1/−1 on every hand, run `/mj board` and report any text node that names the round.
- **7. Own concealed kan:** `/mj melds` right after declaring one; report the tile count shown.
- **8. Red-five discards:** when an opponent discards a red five that you could call, note whether the advice mentions it (after Step 7).

## Acceptance

- New unit tests pass; total test count went up; 0 failures.
- Plugin builds with 0 warnings and 0 errors.
- `vsbase 200 42` still prints exactly `2.5000 ± 0.0000` (you changed no decision logic).
- In `RESULTS.md`, state clearly: "Plugin changes are compiled but not verified against the live game."

## Do not

- Do not change `Meld.TryClassify` or how concealed kans are read. No capture exists yet.
- Do not reorder `RiverNodeIds`, `PlayerPanelNodeIds`, or `OpponentMeldAreaNodeIds`.
- Do not add configuration options.
- Do not pass the red-five flag into `CallPolicy` yet.
