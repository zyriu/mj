# Step 10 — Mortal benchmark in the simulator (MJAI bridge)

Read `00-COMMON.md` first.

This step is a **spike**: part of it depends on external software whose exact behaviour you must read from its documentation and source, not assume. It has explicit checkpoints where you stop and report instead of guessing.

## Goal

1. Make the simulator emit a correct MJAI event stream for every seat.
2. Let an external MJAI bot play a seat through that stream.
3. If the user has supplied Mortal and a model checkpoint, measure Mortal against our engine.

No engine or plugin changes. Everything lives in `tools/MahjongXiv.Simulator/` and its tests.

## Why

Mortal is an open-source reinforcement-learning mahjong AI whose reward is linear in placement, the same objective as FFXIV rating. Before anyone builds a live integration we need two facts: that we can produce the event stream it needs, and how much stronger it actually is than our engine.

## Prerequisites supplied by the user

The user must give you, in the message that starts this step:

- `MORTAL_CMD`: a command that starts an MJAI bot for a player id, reading events on stdin and writing reactions on stdout. For Mortal via Docker this looks like `docker run -i --rm -v /path/to/model/dir:/mnt mortal <id>`.
- Confirmation that a model checkpoint is in place.

**You must not download model weights from anywhere.** If `MORTAL_CMD` was not supplied, do Parts A–C (which need no Mortal), then stop and report that Part D is waiting on the user.

## Read first (authoritative; do this before writing code)

- Mortal documentation: https://mortal.ekyu.moe/ — the "Docker Quick Start" page (`user/docker.html`) and the "mjai" chapter (Protocol Specification, Interface).
- Mortal source: https://github.com/Equim-chan/Mortal — `mortal/mortal.py` (how the bot is driven, when it prints a reaction) and `libriichi/src/mjai/` (event definitions).

Write a short `tools/MahjongXiv.Simulator/MJAI-NOTES.md` recording, with source file references: the exact event types and fields, the tile notation, the masking rules, and **precisely when the bot writes a line** (after every event, or only after events it can react to, and how it signals "no reaction"). The bridge design below depends on that last fact; if it differs from the assumption in Part C, follow the source and note the difference.

What is expected, to be confirmed against the source:

- One JSON object per line.
- Tiles: `1m`–`9m`, `1p`–`9p`, `1s`–`9s`, honors `E S W N P F C` (P = White, F = Green, C = Red), red fives `5mr 5pr 5sr`, hidden tile `?`.
- Events: `start_game`, `start_kyoku` (`bakaze`, `dora_marker`, `kyoku` 1–4, `honba`, `kyotaku`, `oya`, `scores`, `tehais`), `tsumo`, `dahai` (`tsumogiri` flag), `chi`, `pon`, `daiminkan`, `ankan`, `kakan`, `dora`, `reach`, `reach_accepted`, `hora`, `ryukyoku`, `end_kyoku`, `end_game`; reaction `none`.
- Player ids: 0 = East in the first hand, then in turn order. This matches the simulator's seat index.
- From a player's point of view, other players' starting hands and draws are `?`.

## Part A — Event recording

Add an observer to `HandSimulator` and `MatchSimulator`:

```csharp
internal interface ISimObserver
{
    void OnEvent(MjaiEvent e);     // full-information event; masking happens later
}
```

`MjaiEvent` is a small class or record hierarchy (or one record with nullable fields) covering every event type listed above, holding **physical tile ids** (0–135, so red fives and exact copies are known) and seat indices. Emit, at the right moments:

- `start_game` once per match; `start_kyoku` at each deal (after dealing, before the first draw), with scores at the start of the hand, honba, sticks on the table, dealer, round wind and hand number;
- `tsumo` for each draw, including replacement draws after a kan;
- `dahai` for each discard, with `tsumogiri` true when the discarded physical tile is the one just drawn;
- `reach` when a riichi discard is announced (before the `dahai`), `reach_accepted` after that discard passes without a ron;
- `pon` / `chi` with the taken tile, the seat it came from, and the two consumed tiles; `ankan` / `kakan` with their tiles; `dora` when a new indicator is revealed;
- `hora` for each winner (with the point changes), `ryukyoku` for exhaustive and abortive draws, then `end_kyoku`; `end_game` at match end.

To know which physical tile leaves the hand, `SimPlayer` must track physical ids, not just counts. Add a `List<int> TileIds` kept in sync with `Counts` (add on draw, remove on discard/meld). When a policy names a tile type to discard and the player holds several copies: discard the non-red copy first (as `RemoveForDiscard` does now), and prefer the just-drawn copy when it is of that type (so `tsumogiri` is true whenever it legitimately can be).

When no observer is attached, behaviour and results must be bit-for-bit unchanged: `self 300 42` output identical to before this step (apart from timing), and `vsbase 200 42` unchanged. Step 9 did not record that run, so run both commands yourself **before changing any code**, save the output, and compare against it afterwards.

## Part B — Serialisation and masking

`MjaiWriter`:

```csharp
internal static class MjaiWriter
{
    public static string ToJson(MjaiEvent e, int povSeat);   // povSeat = -1 for a full-information log
}
```

Masking for `povSeat >= 0`: in `start_kyoku`, other seats' `tehais` are thirteen `"?"`; in `tsumo` by another seat, `pai` is `"?"`. Everything else is public.

Add a mode `mjailog <seed> [full] <path>` that plays one match of `Shipped` self-play and writes the full-information log to a file.

Tests (`tests/MahjongXiv.Simulator.Tests`):

1. Tile notation: each of the 34 types, the three red fives, and `?`.
2. A recorded match replays consistently: write a small **replayer** in the test project that reads the full-information event list and tracks each player's hand (13 tiles at `start_kyoku`; `tsumo` adds; `dahai` removes; calls move tiles). Assert that every `dahai` tile was in that player's hand, every call's consumed tiles were in the caller's hand, hands have the right size at each step, and each `start_kyoku`'s scores equal the previous hand's scores plus the `hora`/`ryukyoku` changes and riichi sticks.
3. Masked output never contains another player's concealed tile: for a POV log, replaying only what is visible never requires a hidden tile.
4. `tsumogiri` is true exactly when the discarded id equals the last drawn id.
5. Event order for a riichi: `reach` → `dahai` → `reach_accepted` (or `hora` if the discard is ronned).

If the user has Mortal's Docker image, also validate one generated POV log by feeding it to the bot offline exactly as the Docker Quick Start shows (`… mortal 0 < log.json`): it must run to the end without an error. Record the result. This is the cheapest end-to-end proof that the stream is well-formed.

## Part C — Bot bridge

`ExternalBotPolicy`: a `SimPolicy`-compatible wrapper around a child process speaking MJAI.

Design (adjust to what `MJAI-NOTES.md` established):

- One child process per bot seat per match, started with `MORTAL_CMD` and the seat id. Feed it every masked event for its POV as it happens.
- After each event on which that seat **may act**, read one line of reaction:
  - its own `tsumo` → expect `dahai`, `reach` (then send the `reach` event and read the following `dahai`), `ankan`, `kakan`, or `hora`;
  - another seat's `dahai` (or `kakan`) that this seat can legally ron, pon, chi, or kan → expect `none`, `hora`, `pon`, `chi`, `daiminkan`.
- The simulator's own legality checks decide when a reaction is expected. If the documented bot behaviour is "prints only when it can react", your legality conditions must match the bot's exactly; a mismatch shows up as a hang. Therefore every read has a **10-second timeout**; on timeout, kill the process, fail that match with a clear message naming the last event sent, and count it under `bridge errors`.
- Translate the reaction into the simulator's `SimTurn` / `SimCall` / `SimKan` results. If the reaction is illegal in the simulator's state (tile not in hand, impossible call), count a `bridge error`, fall back to discarding the drawn tile or passing, and continue.
- The simulator has no open kan from a discard; if the bot answers `daiminkan`, treat it as a pass and count it under `unsupported reactions`.

Because `SimPolicy` callbacks receive snapshots rather than events, implement the bridge as an `ISimObserver` that also exposes the policy callbacks: the observer forwards events to the process, and the callbacks return the reaction already read for the current decision point. Keep this plumbing inside `ExternalBotPolicy`; do not change how other policies work.

Test without Mortal: write `tools/MahjongXiv.Simulator/fakebot.py` (standard library only) that speaks the same protocol and always discards the tile it just drew and passes on everything. Run `bot` mode (below) against it and assert in a test, or in a scripted check, that a full match completes with 0 bridge errors and that the bot seat never calls and never declares riichi.

**Checkpoint:** if `MORTAL_CMD` was not supplied, stop here. Commit, fill in `RESULTS.md`, and report that Parts A–C are complete and Part D needs the user's Mortal setup.

## Part D — Measurement (needs `MORTAL_CMD`)

New mode: `bot [n] [seed] full cmd="<MORTAL_CMD with {id} placeholder>" [par=N]`

- Full matches only (Mortal is trained on full games).
- Seat-rotated like `vsbase`: the bot plays each of the four seats on the same wall.
- Two runs:
  1. bot vs 3× `Shipped` (the current engine);
  2. bot vs 3× `V4Baseline`.
- `par` = number of matches run concurrently (each needs its own processes). Start with 2; increase only if the machine stays responsive.
- Print the standard block (avg place ± SE, place distribution, win/deal-in/riichi/call) for the bot seat, plus `bridge errors`, `unsupported reactions`, and average decision time.

Run `bot 100 42 full …` for both opponent sets. If one run would take more than about three hours at `par=2`, reduce `n` to 50 and say so.

Report in `RESULTS.md`:

- Both output blocks, verbatim.
- Bridge error and unsupported-reaction counts. **If bridge errors exceed 1% of bot decisions, the measurement is not valid**: say so, describe the most common failure, and do not present the placement number as a result.
- Rule differences that affect the comparison (the simulator has no West round, no open kan from a discard, kiriage mangan on; Mortal assumes Tenhou rules).
- One paragraph: how far the current engine is from Mortal in average placement, with the standard error, and nothing beyond what the numbers support.

## Acceptance

- Unit tests pass; simulator and plugin build with 0 warnings.
- With no observer attached, `self 300 42` and `vsbase 200 42` outputs are unchanged.
- `mjailog` produces a file; the replayer test passes on 20 matches (10 quick, 10 full).
- Fake-bot match completes with 0 bridge errors.
- Part D done and reported, **or** explicitly reported as waiting on the user.

## Do not

- Do not download, request, or embed model weights.
- Do not vendor Mortal's source into this repository.
- Do not touch the plugin or the engine.
- Do not tune the engine against Mortal in this step.
- Do not report a strength number from a run with bridge errors above 1%.
