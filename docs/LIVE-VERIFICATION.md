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
