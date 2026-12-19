# Implementation steps

One agent session per step, strictly in order. All work is committed directly on `main`; a step starts only when the previous step has its section in `RESULTS.md`.

| # | File | Changes decisions? | Needs from you |
|---|---|---|---|
| 1 | `STEP-01-simulator-rules.md` | no | — |
| 2 | `STEP-02-baseline-and-harness.md` | no | — |
| 3 | `STEP-03-live-reader.md` | live only | live check afterwards (`/mj round`) |
| 4 | `STEP-04-placement-model.md` | no | — |
| 5 | `STEP-05-tenpai-utility.md` | flag `PlacementEv` | — |
| 6 | `STEP-06-one-shanten-push.md` | flag `OneShantenPushEv` | — |
| 7 | `STEP-07-calling.md` | 5 flags + red-five fix | — |
| 8 | `STEP-08-waits-and-open-speed.md` | 2 flags | — |
| 9 | `STEP-09-defense.md` | 3 flags | — |
| 10 | `STEP-10-mortal-benchmark.md` | no | Mortal command + checkpoint (optional; Parts A–C run without it) |

## Prompt to give each agent

```
You are implementing one step of a plan in this repository.
Read docs/steps/00-COMMON.md completely, then docs/steps/STEP-NN-<name>.md completely, then do exactly what the step says.
Follow the "Finishing" section of 00-COMMON.md before you stop.
```

For Step 10 add the Mortal command if you have it, e.g.
`MORTAL_CMD: docker run -i --rm -v /path/to/model/dir:/mnt mortal {id}`.

## Between steps

- Read the new section in `RESULTS.md`. A step is done when tests and builds pass and every flag has a recorded verdict; a rejected flag is a valid outcome.
- Steps 5–9 take roughly 20 minutes of simulator time per flag gate, plus the cumulative runs.
- Step 3 can be checked live at any point after it lands; it does not block Steps 4–10.
