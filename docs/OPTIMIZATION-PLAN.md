# MahjongXIV Optimization Plan — Target: FFXIV rating 2000 (`Mahjong Master`)

Revision 2 (2026-12-19). Replaces the first draft, which optimised the wrong objective.
Baseline commit: `6bcddb5`. Step-by-step agent prompts live in `docs/steps/`.

---

## 1. What we are optimising

### 1.1 Rating is not rank points

FFXIV tracks two separate numbers:

| Number | Table | Matters for |
|---|---|---|
| **Rank points** (kyu/dan) | Novice `+30 / +15 / 0 / −10…`, Advanced `+60 / +15 / 0 / −30…` | Unlocking the Advanced queue only |
| **Rating** (starts 1500) | base `+30 / +10 / −10 / −30` plus a lobby term | `Mahjong Master` (rating > 2000) |

Rating change per match, from two independent community sources (one is a fit to 1,059 logged matches):

```
change = (2.5 − place) × 20 + (opponents' average rating − your rating) / D      D = 50 (fit) or 40 (wiki)
```

At 2000 against a 1550 lobby that is roughly `+21 / +1 / −19 / −39` (D = 50).

### 1.2 Consequences that drive every decision

1. **Every placement step is worth the same 20 points.** The objective is *minimum average placement*. There is no extra penalty for 4th and no reason to "lock 2nd". Utility per place is `[+30, +10, −10, −30]`.
2. **The lobby term is identical for all four places**, so it never affects an in-game decision. It only sets how hard the climb is.
3. **Equilibrium rating** ≈ `lobby average + 1000 × (2.5 − average placement)` (D = 50). Each 0.05 of average placement is worth about 50 rating points.

| Average placement | Equilibrium vs 1550 lobby | Median matches to cross 2000 (published simulation) |
|---|---|---|
| 2.50 | 1550 | not reached |
| 2.40 | 1650 | ~6,500 |
| 2.30 | 1750 | ~820 |
| 2.20 | 1850 | ~250 |
| 2.05 | 2000 | — |

Against a 1750 lobby, 2.30 crosses in about 120 matches.

4. **2000 is crossed on an upswing, not held.** Mean first. At equal mean, variance is not something to pay to avoid.

### 1.3 Practical levers outside the engine

- **Play Full matches, not Quick.** More hands per rating event lets a skill edge show; the simulator benchmark treats Full as primary.
- **Opponent strength counts one-for-one.** If the Advanced queue fills on your data centre, use it.
- **Log your own rating change after every ranked match** (place, rating before, rating after). Twenty matches settle D = 40 vs 50.

---

## 2. Verified baseline (`6bcddb5`)

Re-run on 2026-12-19, all reproduce:

- Unit tests 115 / 115, plugin Release build 0 warnings / 0 errors.
- `lobby 300 42` (Quick): score `+95 ± 217`, avg place `2.486 ± 0.023`, 1st 23.9% / 4th 22.2%, win 17.1%, deal-in 8.3%, riichi 20.5%, call 18.2%.
- `300 42` self-play (Quick): exhaustive draws 32.6%, avg win 6,021.

Reference points for human play (Tenhou Houou averages): win ~20.9%, deal-in ~12.9%, call ~34.6%, riichi ~16.9%. The engine is too passive: it calls half as often and draws twice as often.

Confirmed code facts the steps rely on:

- Live tables never set `RoundNumber` or `Honba`, so all score-awareness is inactive live (`TurnPolicy.ComputeRiskAversion` returns 1.0).
- Against a hard threat, every 1-shanten under 7,600 (10,500 dealer) folds unless a cut has danger score exactly 0 (`TurnPolicy.cs:159-203`).
- Simulator opponents (`FastCaller`, `Legacy`) call the live engine, so engine changes also change the opponents.
- The simulator pays only the first ron, has no all-last early ending, and caps matches at 16 / 28 hands.
- A concealed kan shown as 2 face-up + 2 face-down tiles is already handled by the reader. A "4 face-up" rendering is unconfirmed.

---

## 3. Measurement rules

1. **Primary metric: average placement** (lower is better). Rating per game is reported as `20 × (2.5 − avg place)`.
2. **Frozen baseline.** The engine at `6bcddb5` is snapshotted as a separate assembly. All opponent archetypes are built on it, never on the live engine.
3. **One flag per behaviour.** Each new behaviour ships behind an `EvalOptions` switch, default off, and is A/B tested alone: candidate (flag on) in one seat against three copies of the current default engine, seat-rotated on identical walls.
4. **Acceptance for turning a flag on by default** (`gate` mode):
   - Quick, 2,000 matches, seed 42 → `zq`; Full, 1,000 matches, seed 42 → `zf`; Quick, 2,000 matches, seed 7 → `zc`.
   - `z = (2.5 − avg place) / SE`.
   - **ACCEPT** when `(zq + zf) / √2 ≥ 2`, `min(zq, zf) > −1`, and `zc > 0`. Otherwise the flag stays off and the result is logged.
5. **At most two retunes per flag.** Constants are not tuned on the gate seeds until they pass.
6. **Prior-based changes** (ones that depend on human habits the bots only partly share) are accepted on "no regression": `(zq + zf) / √2 > −1` and `zc > −1`. Each step says which flags fall in this class.
7. **Cumulative tracking.** After each step: candidate vs 3× frozen baseline, and candidate vs the fixed weak lobby, logged in `docs/steps/RESULTS.md`.
8. Tests and the plugin build must pass after every step. The plugin stays strictly read-only.

What the simulator cannot tell us: absolute strength against humans. The only external yardsticks are your logged live results and the Mortal comparison in Step 10.

---

## 4. Steps

Each step is one agent session, run in order. Prompts: `docs/steps/STEP-NN-*.md`; shared rules: `docs/steps/00-COMMON.md`.

| # | Step | Behaviour change | Gate |
|---|---|---|---|
| 1 | Simulator rule fidelity | none (simulator only) | tests + conservation check |
| 2 | Frozen baseline, adapters, harness, `gate` mode | none | fidelity check: live vs baseline = exactly 2.500 |
| 3 | Live reader: hand tracking, honba, sticks, red-five discards | live only | tests + build; needs your live check |
| 4 | `PlacementModel` (placement probabilities, utility deltas) | none | tests + calibration report + fidelity check |
| 5 | Tenpai push/fold and riichi/dama on placement utility | flag `PlacementEv` | A/B |
| 6 | 1-shanten push/fold on placement utility | flag `OneShantenPushEv` | A/B |
| 7 | Calling: red five, toitoi, looser thresholds, keiten, threat-aware, placement-aware | 5 flags | A/B each |
| 8 | Wait quality and open-hand acceptance weighting | 2 flags | A/B (wait quality is prior-based) |
| 9 | Defense: common safe tiles, late dama awareness, danger refinements | 3 flags | A/B (dama awareness is prior-based) |
| 10 | Mortal benchmark in the simulator (MJAI bridge) | none | strength report |
| 11 | Mortal as the live backend | — | written after Step 10 and the live captures |

Dropped from the first draft, with reasons:

- **`Climb2000` profile, "lock 2nd", `≥ 1.8×` defensive multiplier test** — based on the rank-point table.
- **Lobby offset and "Current Rating" in the model** — constant across placements.
- **Gaussian placement model, `σ = 6200`** — ignores zero-sum scores, poor with one hand left, never calibrated. Replaced by a discrete hand-outcome kernel.
- **5-block ryanmen/penchan bonuses** — under-specified, and the existing two-step lookahead already rewards good shape. Revisit using Mortal disagreement data.
- **"Guard against River + PassThroughSafe double counting"** — the code already returns on the first match.
- **One-chance on 3/7 "when 2 or 8 is walled"** — wrong tiles; corrected in Step 9.

### Step 11 (not yet specified)

Mortal's reward is linear in placement (`pts = [6, 4, 2, 0]`), which matches the real FFXIV objective. It is the largest available strength gain, but it depends on things not yet known:

- Official weights are not released; a checkpoint has to be supplied by you.
- Inference is PyTorch + libriichi (AGPL-3.0, compatible with this repo's licence).
- It needs a complete ordered event log per hand (draws, tsumogiri flags, who called from whom). The live reader currently produces snapshots.
- Rules differ slightly from Tenhou (no West round; kiriage mangan unconfirmed).

Step 10 proves the MJAI event stream in the simulator, where every event is known, and measures how far the heuristic engine is from Mortal. Step 11 is written from that result.

---

## 5. Live checks only you can do

Run with `/xllog` open, filter `[MJ]`. Details in `docs/LIVE-VERIFICATION.md`.

1. **River ↔ panel pairing:** `/mj state` mid-hand; confirm each opponent's name and wind sit next to that player's discards.
2. **Opponent melds on a ranked table:** `/mj board` while an opponent has a pon/chi/kan showing.
3. **Round label:** `/mj round` (added in Step 3) on East 1 and on a later hand; report what it prints.
4. **Own concealed kan:** `/mj melds` after declaring one; report how many tiles decode.
5. **Rating log:** place, rating before, rating after, for 20 ranked matches.
6. **Kiriage mangan:** win or see a 4 han 30 fu hand and note whether it pays 7,700 or 8,000 (dealer 11,600 or 12,000).

---

## 6. Sources

- Rating formula and equilibrium table: https://npmahjong.com/blog/ffxiv-doman-mahjong-guide
- Rating base values, rank tables, timers: https://ffxiv.consolegameswiki.com/wiki/Doman_Mahjong
- Rules (double ron, abortive draws, all-last ending): https://reki.wtf/blog/2021/06-10-a-look-at-doman-mahjong-in-final-fantasy-xiv-online
- Houou averages: https://pathofhouou.blogspot.com/2021/02/analysis-houou-stat-correlations.html
- Mortal reward config: https://raw.githubusercontent.com/Equim-chan/Mortal/main/mortal/config.example.toml
- Mortal docs (build, MJAI protocol): https://mortal.ekyu.moe/
