# MahjongXIV status and next steps

Written 2026-12-20, after release v0.4.0.0. This replaces the optimization plan and the per-step prompts; their full text and every gate output are in git history (`docs/OPTIMIZATION-PLAN.md`, `docs/steps/`, last present in commit `5fd66e6`).

## Goal

Reach rating 2000 (`Mahjong Master`) in FFXIV Doman Mahjong with a strictly read-only advisor.

Rating change per match is `(2.5 − place) × 20 + (opponents' average rating − your rating) / D`, with D about 40–50. Every placement step is worth the same 20 points, so the engine minimises average placement, not points. Each 0.05 of average placement is worth about 50 rating points at equilibrium. Full matches show a skill edge better than Quick ones.

## What is in v0.4.0.0

On by default (each passed its gate):

| Flag | What it does |
|---|---|
| `OneShantenPushEv` | 1-shanten push/fold against a threat by expected placement |
| `PlacementEv` | Tenpai push/fold against a threat by expected placement |
| `CallKeiten` | Calls for tenpai late in a hand |
| `WaitQuality` | Prefers waits opponents are likelier to discard |
| `DamaAwareness` | Safer cuts in the last 12 draws with a hopeless hand (borderline accept, near no-op in simulation) |

No flag: a called red five counts as dora; round, honba and stick tracking (`/mj round`).

Measured in simulation against the original engine (`6bcddb5`):

| Run | Avg place | Rating/game |
|---|---|---|
| vs 3× baseline, quick | 2.4428 ± 0.0083 | +1.14 |
| vs 3× baseline, full | 2.4122 ± 0.0144 | +1.76 |
| vs mixed lobby, quick | 2.4177 ± 0.0142 | +1.65 |
| vs mixed lobby, full | 2.4080 ± 0.0223 | +1.84 |

Nearly all of the gain is from the two push/fold flags.

Implemented but off (rejected by their gates, mostly as no-ops): `PlacementRiichi`, `CallToitoi`, `CallLoose`, `CallThreatAware`, `CallPlacement`, `OpenCallability`, `CommonSafe`, `DangerRefine`.

## Live test: what is expected

Nothing after the placement work has been verified in game. Run with `/xllog` open, filter `[MJ]`. The full checklist is `docs/LIVE-VERIFICATION.md`; the parts that matter now:

1. **Open the advisor before East 1**, while all four scores read 25,000. Opened later, the hand shows as `hand ?` and the placement decisions fall back to not knowing the round.
2. **`/mj round` once per hand**, after the new hand has started. It prints
   `dealership=2 (East 3) honba=1 carriedSticks=0 hasHand=True pendingStart=False label=… quick=True allLast=False lateMatch=True seatWind=1 (South)`.
   Compare with the table:
   - the hand in brackets = the round and hand the game shows;
   - `honba` = the honba counter; `carriedSticks` = riichi sticks left from earlier hands;
   - `seatWind` = your wind this hand; `quick` = `True` only in a Quick match.
3. **Changes between hands:**
   - dealer won, or dealer kept the seat after a draw: same hand, `honba` +1;
   - someone else won: next hand, `honba=0`, `carriedSticks=0`;
   - draw and the dealership passed: next hand, `honba` +1, `carriedSticks` + the riichi declared that hand.
4. **Late flags:** `lateMatch=True` from East 3 (Quick) or South 2 (Full); `allLast=True` on East 4 (Quick) or South 4 (Full). These switch on the placement decisions.
5. **Advisor window:** the table line shows the same label, e.g. `East 3 · honba 1`. Decisions made by the placement path end in `[U]`.
6. **Advice sanity:** note any advice that looks clearly wrong, with the hand, the scores and the reason text. Two known cases to watch: a chasing riichi on a cheap bad wait against a dealer riichi, and pushes at 1-shanten very late in a hand.

If tracking is wrong, record the `/mj round` line of that hand and of the previous one, how the previous hand ended (who won, or which kind of draw), and the `/mj state` output. Likely trouble spots: a draw where the dealership passes, an abortive draw, and anything that makes the game redraw the table mid-hand.

Still unverified from before: river ↔ panel pairing (`/mj state`), opponent melds on a ranked table (`/mj board`), own concealed kan (`/mj melds`), and whether a 4 han 30 fu hand pays 7,700 or 8,000.

Worth logging: place, rating before and rating after for about 20 ranked matches. That settles D (40 or 50) and gives a real average placement to compare with the simulation.

## First live test (2026-12-21, Ranked Quick, v0.4.0.0)

Found from screenshots and `/mj state` output; fixed in code, not yet re-tested in game:

- **Meld tiles were read three times each.** A pon came back as nine tiles and a chi as `9p 9p 9p 8p 8p 8p 7p 7p 7p`. Effects: own melds were not recognised (wrong shanten, and no discard advice after calling); opponents' chi hands were labelled "Toitoi threat"; seen-tile counts were inflated, so tiles were called safe ("no-chance") when they were not. Fix: `Meld.CollapseTripledRead`, applied to own and opponent meld slots.
- **Round tracking fell one hand behind.** After the dealership passed, the advisor showed `East 1 · honba 1` during East 2; it showed East 3 correctly on the next hand. The seat wind read at the first state of a hand can still be the previous hand's. Fix: `MatchProgressTracker.ObserveSelfWind` re-interprets the hand start when the wind changes during the hand.

To confirm after the fix: `/mj state` with melds on the table lists three tiles per pon or chi; the advisor gives a discard after your own pon/chi; the hand label matches the game's `EAST n` on every hand. `/mj round` has still not been run live, so it is unknown whether the game's own round label is being read (`label=-1/-1` means it is not).

## Second live test (2026-12-21, v0.4.1.0)

One Ranked Quick match, won with 47,800 (three riichi, three ron). `/mj round` on East 1 printed `dealership=0 (East 1) honba=0 carriedSticks=0 hasHand=True`; the rest of the line (`label=…`) was cut off in the screenshot, so it is still unknown whether the game's round label is read. Own and opponent melds were not exercised.

- **Riichi discard highlight disappeared after pressing Riichi.** The brackets show while the Riichi / Pass popup is up, then vanish while the game waits for the riichi discard (a state code that is not 6, 28 or 30). Fix: `LiveBoard.HoldRiichiAdvice` keeps the advised discard on screen until our river grows, and logs `Holding riichi discard advice in state N` so the code becomes known. Not yet re-tested in game.

## Next steps

1. Fix whatever the live test turns up in round tracking. This comes first: the two flags that carry the gain depend on it.
2. Decide the open items below, using real hands where possible.
3. If more strength is wanted, the weak point is the measurement, not the ideas: the simulated opponents are copies of the engine, so calling and defense changes all measure as no-ops. Mortal (an open-source RL mahjong AI) was planned as an outside benchmark and skipped as not worth the effort; that is where to look if this is picked up again.

## Open items

- **Chasing riichi:** with `PlacementEv` on, the engine declares a chasing riichi on a yakuless kanchan against a dealer riichi. `TurnPolicyTests.ChasingRiichi_SafeCutOnWeakBadWait_StaysDamaInsteadOfSuicideLock` pins the old behaviour with the flag off.
- **Late 1-shanten pushes:** `SelectOneShantenPushByUtility` charges the cost of sitting out on the fold side only, so near-safe tiles are pushed down to 8 draws left. Charging `(1 − pWin) × drain` on the push side needs its own gate.
- **`DamaAwareness`:** accepted at the exact boundary of the lenient rule (2 of 5,000 matches differed, both slightly worse). On only because human opponents sit on silent tenpai more than simulated ones.
- **`CallPlacement` test (c)** is skipped: a safe 2nd in the last hand takes a 1,000-point pon the spec expected it to decline. The flag is off.
- **Call rate** is 19.4% against roughly 35% for human players.
- **Placement model** is overconfident for the leader (observed 4–9 points below predicted in the 0.5–0.9 range), and the simulator has more draws and tsumo than human play.
- **Simulator rules not modelled:** four identical winds on the first turn, nagashi mangan, open kan from a discard, temporary furiten.

## Measuring a change

Rules that were followed and should stay:

- Every behaviour change goes behind an `EvalOptions` flag, default off, off in `Legacy`.
- Never edit `tools/MahjongXiv.Engine.Baseline/` (the frozen original engine).
- A flag turns on only if its gate says ACCEPT. At most two retunes.
- When a flag turns on, add `<Flag> = false` to `LivePolicies.BaselineEquivalentOptions`.

```bash
export DOTNET_ROLL_FORWARD=Major
dotnet test tests/MahjongXiv.Engine.Tests
dotnet test tests/MahjongXiv.Simulator.Tests
dotnet build tools/MahjongXiv.Simulator -c Release
S=tools/MahjongXiv.Simulator/bin/Release/net10.0/MahjongXiv.Simulator.dll

dotnet $S ab 200 42                 # new flag off: must print 2.5000 ± 0.0000
dotnet $S gate <flag>=on            # about 20 min; stops early on a certain REJECT
dotnet $S gate <flag>=on prior      # lenient "no regression" rule, for prior-based flags only
dotnet $S vsbase 2000 42            # current engine against the original
dotnet $S lobby 1000 42             # against the mixed lobby; add "full" for hanchan
dotnet $S self 300 42               # speed, about 100 hands/s
```

Gate rule: `zq` (2,000 quick, seed 42), `zf` (1,000 full, seed 42), `zc` (2,000 quick, seed 7). ACCEPT needs `(zq + zf)/√2 ≥ 2`, `min(zq, zf) > −1` and `zc > 0`. The effects are about 0.005 of average place, so smaller runs cannot see them.

## Releasing

By hand: bump `<Version>` in `Directory.Build.props` and both versions, the changelog and `LastUpdate` in `repo.json`; `dotnet build MahjongXiv/MahjongXiv.csproj -c Release`; commit as `Release vX`, tag, push `main` and the tag; `gh release create vX MahjongXiv/bin/Release/MahjongXIV/latest.zip`.
