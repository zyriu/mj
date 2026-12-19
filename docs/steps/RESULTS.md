# Step results log

Each step appends one section using the template in `00-COMMON.md` section 8. Do not edit earlier sections.

## Baseline — commit 6bcddb5 (2026-12-19, before any step)

```
Candidate vs Mixed Lobby (2x FastCaller + Legacy) (quick-east): 300 matches x 4 seats, seed 42, 6732 hands, 52.6s
  score vs table:       +95 ± 217 per match
  avg place:          2.486 ± 0.023  (1st 23.9% / 4th 22.2%)
  win 17.1%  deal-in 8.3% (avg 5012)  riichi 20.5%  call 18.2%

self-play (quick-east): 300 matches, 1714 hands, seed 42, 19.0s (90.0 hands/s)
  outcomes: 1155 wins (564 tsumo / 591 ron), 559 exhaustive draws (32.6%)
  avg win: 6021 points, 3.21 han
```

Unit tests: 115 passed, 0 failed. Plugin build: 0 warnings, 0 errors.
These numbers predate the simulator rule fixes in Step 1 and are not comparable with later runs.

## Step 01 — Simulator rule fidelity   (commits 6d9d107..the commit adding this section, 2026-12-19)

### What changed
- tools/MahjongXiv.Simulator/Settlement.cs: new pure payment functions (Tsumo, one/two-winner Ron, ExhaustiveDraw).
- tools/MahjongXiv.Simulator/HandSimulator.cs: scoring goes through Settlement; all legal rons collected (double ron paid, triple ron abortive, chankan included); abortive draws for four kans (multiple players) and nine terminals; HandOutcome gains SecondWinner/SecondWinHan/SecondWinPoints/AbortiveDraw.
- tools/MahjongXiv.Simulator/MatchSimulator.cs: 16/28-hand caps replaced by a 64-hand safety cap that throws; all-last early ending (EndsAfterAllLastRepeat); leftover sticks go to 1st; stats Abortive and WinCount.
- tools/MahjongXiv.Simulator/Program.cs: outcomes line shows abortive draws; avg win divides by WinCount.
- tools/MahjongXiv.Simulator/MahjongXiv.Simulator.csproj: InternalsVisibleTo MahjongXiv.Simulator.Tests.
- tests/MahjongXiv.Simulator.Tests/: new xUnit project (settlement, conservation, termination, all-last tests); added to MahjongXiv.slnx.

### Flags
| Flag | zq | zf | zc | Verdict | Default now |
|---|---|---|---|---|---|
| (none, simulator only) | | | | | |

### Cumulative (paste the simulator output lines)
`vsbase` and the `self` keyword do not exist until Step 2; these are the runs this step requires. They are the new reference numbers.

```
### 300 42
self-play (quick-east): 300 matches, 1690 hands, seed 42, 17.5s (96.3 hands/s)
  outcomes: 1121 wins (545 tsumo / 576 ron), 542 exhaustive draws (32.1%), 27 abortive draws (1.6%)
  avg win: 6053 points, 3.23 han

  seat  win%   deal%  avgDI  riichi%  call%  1st%   4th%   avgPlace  avgScore
     0  16.4%   8.8%   5067    21.1%  18.1%  23.3%  26.0%      2.50     24977
     1  16.6%   8.6%   4460    20.7%  18.8%  24.7%  22.0%      2.47     25710
     2  16.3%   7.5%   4879    21.6%  17.9%  24.0%  24.7%      2.54     25043
     3  17.2%   9.2%   5819    20.8%  19.2%  28.0%  27.3%      2.50     24269

### full 300 42
self-play (hanchan): 300 matches, 3266 hands, seed 42, 29.4s (110.9 hands/s)
  outcomes: 2240 wins (1083 tsumo / 1157 ron), 983 exhaustive draws (30.1%), 43 abortive draws (1.3%)
  avg win: 6046 points, 3.22 han

  seat  win%   deal%  avgDI  riichi%  call%  1st%   4th%   avgPlace  avgScore
     0  17.2%   9.5%   5242    21.2%  19.1%  24.7%  23.3%      2.46     25267
     1  17.1%   9.4%   4511    20.5%  19.2%  23.7%  22.3%      2.52     25303
     2  16.9%   8.1%   4953    20.9%  18.9%  23.0%  27.0%      2.55     24775
     3  17.5%   8.5%   5454    20.4%  19.8%  28.7%  27.3%      2.47     24654

### lobby 300 42
Candidate vs Mixed Lobby (2x FastCaller + Legacy) (quick-east): 300 matches x 4 seats, seed 42, 6622 hands, 47.8s
  score vs table:       +90 ± 219 per match
  avg place:          2.497 ± 0.023  (1st 23.4% / 4th 22.2%)
  adv rating/game:    +11.2 ± 0.7  (lobby avg = +11.25)
  win 16.8%  deal-in 8.3% (avg 5116)  riichi 20.3%  call 18.0%

### full lobby 150 42
Candidate vs Mixed Lobby (2x FastCaller + Legacy) (hanchan): 150 matches x 4 seats, seed 42, 6358 hands, 44.8s
  score vs table:      +370 ± 463 per match
  avg place:          2.488 ± 0.040  (1st 24.0% / 4th 23.2%)
  adv rating/game:    +11.4 ± 1.2  (lobby avg = +11.25)
  win 17.1%  deal-in 8.1% (avg 4784)  riichi 20.2%  call 18.3%
```

self 300 42 speed: 96.3 hands/s (the `300 42` run above; this is the speed reference)

### Tests
Engine tests: 115 passed, 0 failed. Simulator tests: 16 passed, 0 failed. Simulator, simulator tests and plugin build: 0 warnings, 0 errors.

### Not modelled
- Four identical winds on the first turn (suufon renda).
- Nagashi mangan.
- Open kan from a discard (daiminkan).
- Temporary (same-turn) furiten and riichi furiten after a passed winning tile; only river furiten is modelled.

### Deviations and open questions
- Four-kan abort is checked right after the 4th kan's replacement draw, as the step says. So a rinshan win on that replacement tile is never scored; real rules would let it win. This is rare.
- Nine terminals is checked after the tsumo check on the player's first draw. A complete hand on the first draw is scored as a win first.
- Already true before this step, not changed: when the riichi declaration tile is ronned, the declarer's stick has already been deducted and goes to the winner via the pot. Under standard rules the riichi is not established and the stick is returned.
- The 64-hand safety cap counts every hand, including dealer repeats before all-last. A real match that long would throw; none did in the test or reference runs.
- The termination test seeds use `new Random(20261219 + i*7919 (+1 for full))`, not Program's MatchRng (a top-level local function the tests cannot reach).
