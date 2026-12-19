# Live Verification Checklist (Read-Only)

This plugin is strictly read-only — it never fires callbacks or hooks game functions. Use these `/mj` diagnostic commands (output goes to `/xllog`, filter `[MJ]`) to verify that the live client's `Emj` / `EmjL` UI matches the node IDs and strings expected by `EmjBoardReader`.

## 1. Hand, melds, and state codes
- [ ] Sit at a Doman Mahjong table and run `/mj values`. Confirm `AtkValues count=... state=...` prints:
  - `6` / `30`: your normal turn
  - `28`: your post-call discard turn (after calling Pon/Chi)
  - `15`: call offered (Ron/Pon/Chi)
  - `2` / `29` / `32`: between hands / result screen
- [ ] On your turn, run `/mj dump`. Confirm all 14 hand slots (`134`, `1340001..1340012`, `135`) decode cleanly to your actual tiles, including red fives (`076075..076077`).
- [ ] With an open meld on the board, run `/mj melds`. Confirm it decodes under `MeldGroupNodeIds` (`112`, `1120001..1120003`).

## 2. Opponent river ↔ panel pairing (critical for Riichi defense)
- [ ] Mid-hand, after all seats have discarded a few tiles, run `/mj state`.
- [ ] Verify that each seat `[0]..[3]` pairs the **correct player's name/wind/riichi badge** with **that same player's discard river**.
  - `[0]` is confirmed as self (`panel 38` ↔ `river 116/118`).
  - If seats `[1]..[3]` are permuted relative to `PlayerPanelNodeIds = [38, 40, 42, 44]` and `RiverNodeIds = [(116,118), (119,121), (122,124), (125,127)]`, reorder `RiverNodeIds` in `MahjongXiv/Core/MjConstants.cs` so the array indices match the panels.

## 3. Round wind & table rules
- [ ] In `/mj state`, check `cfc=...`, `kuitan=...`, and `round=...`:
  - Quick tables (`766/767/768/769`) automatically resolve to East round.
  - On a Full match (especially South round), confirm `round=South` is detected automatically. If `round=unknown`, run `/mj board` to inspect the round indicator text node and add its pattern to `EmjStrings.TryParseRoundWind` (or set **Round wind** manually in Settings).

## 4. Call labels
- [ ] When a call or self-action popup is visible (state `15`, `6`, or `30`), run `/mj options` to confirm button labels (`Ron`, `Tsumo`, `Pon`, `Chi`, `Riichi`, `Kan`, `Nine`, `Pass`) are read cleanly from `AtkValues[7+]`.

## 5. Hand tracking
- [ ] Open the advisor **before East 1** starts (all four scores must still read 25,000 on the first hand the plugin sees; joining later leaves the hand index unknown).
- [ ] On East 1, run `/mj round`. Expected: `dealership=0 (East 1) honba=0 carriedSticks=0 hasHand=True pendingStart=False`, `seatWind` equal to your panel wind.
- [ ] After every hand, once the next hand has started, run `/mj round` again. Expected:
  - Dealer won or the dealer repeated: same `dealership`, `honba` +1.
  - Dealership passed after a win: `dealership` +1, `honba=0`, `carriedSticks=0`.
  - Dealership passed after an exhaustive draw: `dealership` +1, `honba` +1, `carriedSticks` + the number of riichi declared that hand.
  - `allLast=True` on East 4 (Quick) or South 4 (Full); `lateMatch=True` from East 3 (Quick) or South 2 (Full).
- [ ] The advisor window's table line (with "Show table context & threats" on) shows the same hand label, e.g. `East 3 · honba 1`.
- [ ] If the index is wrong, report: the `/mj round` line of this hand and of the previous hand, how the previous hand ended (win by whom, draw, abortive draw), and the four seat winds from `/mj state`. If it is `-1` (`hand ?`) although you opened the plugin before East 1, report the `/mj round` and `/mj state` output of the first hand.

## 6. Round label
- [ ] If `/mj round` prints `label=-1/-1` on every hand, run `/mj board` mid-hand and report any text node that names the round or hand number (for example `East 2`, `South Round`, or a localized equivalent), with its node id.

## 7. Own concealed kan
- [ ] Right after declaring a concealed kan (ankan), run `/mj melds` and report the tile count shown for that meld group and the decoded tiles. Also note whether the log printed `Own turn tile count mismatch` on that turn, with its line.

## 8. Red-five discards
- [ ] When an opponent discards a red five that you could call (pon/chi), note whether the advice mentions it. The tracker records it from this step on; the advice uses it only after Step 7.
