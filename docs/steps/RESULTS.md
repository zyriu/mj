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
