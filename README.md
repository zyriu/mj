# MahjongXIV Advisor

A strictly **read-only** [Dalamud](https://github.com/goatcorp/Dalamud) EV & defense advisor for FFXIV's Doman Mahjong. It reads the full live table (hand, melds, all four discard rivers, dora indicators, opponent melds, seat/round winds, and riichi flags) and recommends the highest-EV play without ever sending game inputs.

### What it computes

- **Full-board live tile counting:** Tracks every visible copy across your hand, melds, all four rivers, dora indicators, and opponent melds so ukeire and wait odds reflect what is actually left in the wall.
- **Exact Riichi/Doman han & fu EV:** Scores tenpai waits with exact fu (20/25/30/40+ fu) and kiriage mangan, blending ron and tsumo payouts; runs 1-shanten tenpai EV lookahead (including red-five retention) and 2-step shape lookahead further out.
- **Riichi defense & push/fold:** Evaluates genbutsu, post-riichi pass-through genbutsu, suji/half-suji, kabe (no-chance / one-chance walls), dead-honor copy counts, and dealer-weighted multi-threat deal-in risk. Balances expected tenpai win value against deal-in loss instead of blindly pushing every tenpai or folding every 1-shanten.
- **Smart Riichi vs Dama:** Recommends keeping dama on yakuman, haneman+, narrow/late mangan+, and narrow furiten waits; recommends riichi when it adds EV or supplies the required yaku.
- **Call & turn advice:** Recommends Ron, Tsumo (verified for valid yaku), Pon, Chi (naming the exact hand tiles to combine and follow-up discard), self-Kan (Ankan/Kakan), Nine Terminals redeal vs Kokushi keep, and post-call discards (state `28`).
- **Rule awareness:** Automatically detects Kuitan ON/OFF and Quick vs Full tables from `ContentFinderCondition`, with manual Kuitan and Round Wind overrides in Settings.
- **Board overlay:** Highlights the recommended discard tile (preferring a plain 5 over a red 5) with an optional `RIICHI` / `DAMA` / `FOLD` badge. Strictly read-only (`ImGui.GetForegroundDrawList()` only).

## Usage

Open the advisor window with `/mj` (or `/mahjongxiv`). It works at every Doman Mahjong table (casual and ranked) and never sends inputs or hooks game functions.

| Command | Effect |
|---|---|
| `/mj` | Toggle the advisor window |
| `/mj on\|off\|toggle` | Enable or pause live suggestions and the overlay |
| `/mj highlight [on\|off]` | Toggle the board tile highlight |
| `/mj state` | Log the full parsed board (rivers, panels, winds, dora, seen count) to `/xllog` |
| `/mj dump \| tree \| board \| melds \| values \| options` | Read-only UI inspection helpers (output in `/xllog`) |

### Known limitations

- Use the default tile design and an English client. With alternate tile designs the hand can't be read, and on non-English clients the seat/round wind and riichi badges may need the Settings overrides or localized entries in `EmjStrings.cs`.
- Confirm opponent river↔panel pairing once at a table with `/mj state` (see [docs/LIVE-VERIFICATION.md](docs/LIVE-VERIFICATION.md)).

## Building from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download). Building the Dalamud plugin also requires a Dalamud dev environment (XIVLauncher or `DALAMUD_HOME`); the engine, tests, and simulator build standalone.

```bash
dotnet build MahjongXiv.slnx -c Release
dotnet test MahjongXiv.slnx
```

### Simulator

```bash
dotnet run --project tools/MahjongXiv.Simulator -c Release -- 2000 7
dotnet run --project tools/MahjongXiv.Simulator -c Release -- ab 2000 7 pushfold=off
dotnet run --project tools/MahjongXiv.Simulator -c Release -- ab 2000 7 dama=off
dotnet run --project tools/MahjongXiv.Simulator -c Release -- ab 2000 7 legacy=on
```

Supported `ab` candidate overrides: `legacy`, `shape`, `shaperef`, `tenpai`, `pushfold`, `dama`.

## Credits and license

Modified from [MahjongXIV](https://github.com/kuchris/MahjongXIV) (fork of [FFXIV-AutoMahjongSolver](https://github.com/XeldarAlz/FFXIV-AutoMahjongSolver) by Xeldar Alz), stripped of all automation/actuation and extended into a read-only EV & defense advisor.

Licensed under the [GNU AGPL v3.0 or later](LICENSE.md). See [NOTICE](NOTICE).
