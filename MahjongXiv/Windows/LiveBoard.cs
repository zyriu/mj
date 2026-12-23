using MahjongXiv.Core;
using MahjongXiv.Core.Game;
using MahjongXiv.Engine;

namespace MahjongXiv.Windows;

internal enum BoardPhase
{
    NoMatch,
    Watching,
    OurTurn,
    CallOffered,
    BetweenHands,
}

internal enum AdviceKind
{
    None,
    Discard,
    Tsumogiri,
    Tsumo,
    NineTerminals,
    Call,
    Wait,
}

internal enum CallAction
{
    Pass,
    Ron,
    Tsumo,
    Pon,
    Chi,
}

internal readonly record struct CallAdvice(
    CallAction Action,
    int OfferedTile,
    int ConsumeA,
    int ConsumeB,
    int FollowUpDiscard,
    string Reason);

/// <summary>
/// Single shared, throttled observer and full-EV decision engine for the live Doman Mahjong board.
/// Tracks discard rivers, opponent riichi pass-through genbutsu, dora, melds, and table rules so both
/// <see cref="MainWindow"/> and <see cref="SuggestionOverlay"/> display the exact same advice.
/// Strictly read-only: never sends game inputs.
/// </summary>
internal sealed class LiveBoard
{
    private const int UnreadableGraceMs = 1500;
    private const int ReadIntervalMs = 200;
    private const int StaleGapMs = 2000;

    private long lastTick;
    private long unreadableSince;

    // Cross-tick tracking for offered-call tile identity, post-riichi pass-through genbutsu, ippatsu, and hand resets.
    private readonly int[] prevRiverLens = new int[4];
    private readonly bool[] riichiActive = new bool[4];
    private readonly int[] riichiDeclareTile = [-1, -1, -1, -1];
    private readonly int[] riichiTurn = [-1, -1, -1, -1];
    private readonly bool[] riichiIppatsu = new bool[4];
    private readonly int[] prevOpenMeldCounts = new int[4];
    private readonly int?[] prevScores = new int?[4];
    private readonly List<int>[] seatDiscardHistory = [[], [], [], []];
    private readonly List<int>[] passThroughSafe = [[], [], [], []];
    private readonly List<int> recentOpponentDiscards = [];
    private bool riversSeeded;
    private int prevFirstDora = -1;
    private int lastDiscardTile = -1;
    private string traceLastUnread = string.Empty;
    private int lastActingSeat = -1;
    private bool sawBetweenHands;
    private int cachedRoundWind = -1;

    // Match progress across hands (dealership index, honba, carried riichi sticks) and per-hand evidence for it.
    private readonly MatchProgressTracker progress = new();
    private bool handHadDiscards;
    private int lastRemainingDraws = 70;
    private int riichiSeenThisHand;
    private bool handStartPending = true;
    private int labelRoundWind = -1, labelKyoku = -1;
    private bool lastDiscardIsAka;
    private bool tileCountMismatchLogged;

    // Signature cache to avoid re-running the EV solver on unchanged frames.
    private string lastSignature = string.Empty;

    public bool Present { get; private set; }
    public int State { get; private set; } = -1;
    public BoardPhase Phase { get; private set; } = BoardPhase.NoMatch;

    public bool HandRead { get; private set; }
    public bool TilesUnreadable { get; private set; }
    public HandSnapshot Snapshot { get; private set; }
    public BoardSnapshot? Board { get; private set; }
    public TableRules Rules { get; private set; }
    public EvalContext Context { get; private set; } = new();
    public IReadOnlyList<ThreatInfo> Threats { get; private set; } = Array.Empty<ThreatInfo>();

    public int Shanten { get; private set; } = 8;
    public AdviceKind Advice { get; private set; } = AdviceKind.None;

    /// <summary>Recommended discard tile index (0-33) when <see cref="Advice"/> is Discard or Tsumogiri, else -1.</summary>
    public int BestDiscard { get; private set; } = -1;

    /// <summary>True when locked in own riichi and the drawn tile (slot 13) should be tsumogiri'd.</summary>
    public bool ForceDrawnSlot { get; private set; }

    public TurnDecision TurnDecision { get; private set; }
    public KanSuggestion SelfKan { get; private set; }
    public NineTerminalsSuggestion NineTerminals { get; private set; }
    public CallAdvice Call { get; private set; }
    public WinResult? TsumoWin { get; private set; }
    public int TsumoPoints { get; private set; }

    // 13-tile wait-hand state (when watching).
    public Acceptance WaitAcceptance { get; private set; }
    public TenpaiSummary? WaitTenpai { get; private set; }
    public bool WaitFuriten { get; private set; }

    /// <summary>Whether the latest tracked opponent discard (<c>lastDiscardTile</c>) was a red five. Not consumed yet.</summary>
    public bool LastDiscardIsAka => lastDiscardIsAka;

    /// <summary>Discard tracked river/riichi deltas (called when pausing or after long polling gaps).</summary>
    public void Reset() => ResetTableState();

    public void Refresh()
    {
        long now = Environment.TickCount64;
        if (now - lastTick < ReadIntervalMs)
            return;

        if (lastTick != 0 && now - lastTick > StaleGapMs)
            ResetTableState();

        lastTick = now;

        Present = AddonPresent();
        if (!Present)
        {
            ResetTableState();
            return;
        }

        State = EmjBoardReader.ReadStateCode();
        Phase = MapPhase(Present, State);
        Rules = EmjTableGuard.CurrentRules;

        if (State != traceLastState)
        {
            MjLog.Info($"TRACE state {traceLastState} -> {State} ({Phase})");
            traceLastState = State;
        }

        if (HoldRiichiAdvice(now))
            return;

        if (Phase == BoardPhase.BetweenHands)
        {
            sawBetweenHands = true;
            cachedRoundWind = -1;
        }
        else if (Phase == BoardPhase.OurTurn)
        {
            lastDiscardTile = -1; // prevent stale opponent discard from surviving into a later call offer
            lastDiscardIsAka = false;
            recentOpponentDiscards.Clear();
        }

        // On post-call discards (State 28), call popups (15), or watching, there is no freshly drawn tile in slot 135;
        // skipping slot 135 prevents lingering textures from the previous turn's draw/discard polluting the hand.
        bool skipDrawnSlot = Phase is BoardPhase.Watching or BoardPhase.CallOffered || State == 28;
        HandSnapshot snap = default;
        bool read = EmjBoardReader.TryReadHand(out snap, skipDrawnSlot);
        HandRead = read;
        Snapshot = read ? snap : default;

        bool unreadableNow = !read && snap.VisibleNodes > 0;
        if (unreadableNow)
        {
            if (unreadableSince == 0)
                unreadableSince = now;
            TilesUnreadable = now - unreadableSince >= UnreadableGraceMs;
        }
        else
        {
            unreadableSince = 0;
            TilesUnreadable = false;
        }

        Board = EmjBoardReader.TryReadBoard(readRoundWind: false);
        if (Board is not null)
        {
            TrackBoardDeltas(Board);
            TrackHandProgress(Board);

            if (Phase != BoardPhase.BetweenHands
                && !Rules.IsQuickMatch
                && cachedRoundWind < 0
                && Plugin.Cfg.RoundWindOverride == RoundWindSetting.Auto)
            {
                int foundRound = EmjBoardReader.TryReadRoundWind();
                if (foundRound >= 0)
                    cachedRoundWind = foundRound;
            }
        }

        Threats = BuildThreats(Board);

        if (!HandRead)
        {
            ClearAdvice();
            lastSignature = string.Empty;
            return;
        }

        IReadOnlyList<ActionOption> actions = Phase is BoardPhase.OurTurn or BoardPhase.CallOffered
            ? EmjBoardReader.ReadActionOptions()
            : Array.Empty<ActionOption>();

        EvalContext ctx = BuildEvalContext(Snapshot, Board, Rules);
        Context = ctx;

        string sig = BuildSignature(Phase, State, Snapshot, Board, ctx, actions, Threats, lastDiscardTile);
        if (sig == lastSignature)
            return;
        lastSignature = sig;

        RecomputeAdvice(Snapshot, Board, ctx, actions);
        TraceAdvice(actions);
    }

    private int traceLastState = int.MinValue;
    private string traceLastAdvice = string.Empty;

    /// <summary>One log line per change of advice, so a match can be reviewed from the log alone.</summary>
    private void TraceAdvice(IReadOnlyList<ActionOption> actions)
    {
        if (Phase is not (BoardPhase.OurTurn or BoardPhase.CallOffered))
            return;

        string advice = Advice switch
        {
            AdviceKind.Discard => $"discard {Tiles.Name(BestDiscard)}"
                + (TurnDecision.DeclareRiichi ? " RIICHI" : "")
                + (TurnDecision.IsDama ? " DAMA" : "")
                + (TurnDecision.IsFold ? " FOLD" : "")
                + $" | {TurnDecision.Reason}",
            AdviceKind.Call => $"call {Call.Action} on {(Call.OfferedTile >= 0 ? Tiles.Name(Call.OfferedTile) : "?")} | {Call.Reason}",
            AdviceKind.None => "none",
            _ => Advice.ToString(),
        };

        string melds = Snapshot.MeldCount > 0 ? $" melds[{string.Join(" ", Snapshot.Melds)}]" : "";
        string buttons = actions.Count > 0 ? $" buttons[{string.Join(",", actions.Select(static a => a.Label))}]" : "";
        string threats = Threats.Count > 0 ? $" threats={Threats.Count}" : "";
        string dora = Context.DoraIndicators is { } ind ? string.Join(" ", ind.Select(Tiles.Name)) : "";
        string scores = Board is { } b ? string.Join(",", b.Panels.Select(static p => p.Score?.ToString() ?? "?")) : "";
        string line = $"TRACE advice state={State} {HandLabel(progress.DealershipIndex)} honba={progress.Honba} "
            + $"left={Context.RemainingDraws} doraInd=[{dora}] scores=[{scores}] hand={Snapshot.Notation}{melds} "
            + $"shanten={Shanten}{threats}{buttons} => {advice}";
        if (line == traceLastAdvice)
            return;

        traceLastAdvice = line;
        MjLog.Info(line);
    }

    private void RecomputeAdvice(
        in HandSnapshot snap, BoardSnapshot? board, EvalContext ctx, IReadOnlyList<ActionOption> actions)
    {
        ClearAdvice();

        int[]? seen = board?.BuildSeen(snap.Counts, snap.Melds);
        Shanten = ShantenCalculator.Calculate(snap.Counts, snap.MeldCount);

        if (Phase == BoardPhase.CallOffered)
        {
            if (ComputeCallAdvice(snap, board, ctx, actions, seen) is { } call)
            {
                Advice = AdviceKind.Call;
                Call = call;
            }
            return;
        }

        if (Phase == BoardPhase.OurTurn)
        {
            int expectedConcealed = 14 - 3 * snap.MeldCount;
            if (snap.TilesRead != expectedConcealed)
            {
                if (!tileCountMismatchLogged)
                {
                    tileCountMismatchLogged = true;
                    MjLog.Info($"Own turn tile count mismatch: expected {expectedConcealed}, read {snap.TilesRead}, "
                        + $"melds {snap.MeldCount}, slots [{string.Join(",", snap.SlotTiles)}]");
                }
                return;
            }

            bool afterCall = State == 28;
            bool hasTsumoOption = HasOption(actions, "Tsumo");
            bool hasNineOption = HasOption(actions, "Nine");
            bool hasRiichiOption = HasOption(actions, "Riichi");
            bool hasKanOption = HasOption(actions, "Kan");

            // 1. Complete hand on self-draw: verify actual yaku (or explicit game Tsumo button) so yakuless open hands don't false-trigger.
            if (!afterCall && Shanten == ShantenCalculator.Complete)
            {
                int winTile = snap.SlotTiles[13] >= 0 ? snap.SlotTiles[13] : FirstTile(snap.Counts);
                WinResult? win = YakuCalculator.Evaluate(snap.Counts, snap.Melds, new WinContext
                {
                    WinTile = winTile,
                    Tsumo = true,
                    Riichi = board?.OwnRiichi == true,
                    SeatWind = ctx.SeatWind,
                    RoundWind = ctx.RoundWind,
                    Kuitan = ctx.Kuitan,
                    AkaCount = snap.AkaCount,
                    DoraIndicators = ctx.DoraIndicators,
                });

                if (hasTsumoOption || win is { HasYaku: true })
                {
                    Advice = AdviceKind.Tsumo;
                    TsumoWin = win;
                    TsumoPoints = win is { HasYaku: true } ? DomanScoring.Points(win, ctx.Dealer, tsumo: true) : 0;
                    return;
                }
            }

            // 2. Nine terminals & honors redeal prompt.
            if (!afterCall && hasNineOption)
            {
                Advice = AdviceKind.NineTerminals;
                NineTerminals = CallPolicy.EvaluateNineTerminals(snap.Counts);
                return;
            }

            bool ownRiichi = board?.OwnRiichi == true;
            bool oppRiichi = AnyRiichiThreat();
            bool anyHardOpen = AnyHardOpenThreat();

            if (!afterCall && hasKanOption)
                SelfKan = CallPolicy.EvaluateSelfKan(snap.Counts, snap.Melds, ctx, oppRiichi, ownRiichi, seen, drawnTile: snap.SlotTiles[13], anyHardOpenThreat: anyHardOpen);

            // 3. Locked in own riichi: tsumogiri the drawn tile.
            if (ownRiichi)
            {
                Advice = AdviceKind.Tsumogiri;
                BestDiscard = snap.SlotTiles[13];
                ForceDrawnSlot = BestDiscard >= 0;
                return;
            }

            // 4. Full EV + defense + furiten + riichi/dama turn decision.
            int? ownScore = board is not null && board.Panels.Count > MjConstants.SelfIndex
                ? board.Panels[MjConstants.SelfIndex].Score
                : null;
            bool hasRiichiPoints = ownScore is null || ownScore.Value >= 1000;

            TurnDecision = TurnPolicy.Decide(new TurnInput
            {
                Counts14 = snap.Counts,
                Melds = snap.Melds,
                Seen = seen,
                Context = ctx,
                Threats = Threats,
                OwnRiver = board is not null ? seatDiscardHistory[MjConstants.SelfIndex] : Array.Empty<int>(),
                AllOpponentRivers = board is not null
                    ? [seatDiscardHistory[1], seatDiscardHistory[2], seatDiscardHistory[3]]
                    : Array.Empty<IReadOnlyList<int>>(),
                RiichiAvailable = !afterCall && (hasRiichiOption || (ctx.Closed && hasRiichiPoints && ctx.RemainingDraws >= 4)),
            });

            if (TurnDecision.Discard >= 0)
            {
                Advice = AdviceKind.Discard;
                BestDiscard = TurnDecision.Discard;
            }

            if (Advice == AdviceKind.Discard && TurnDecision.DeclareRiichi && board is not null)
            {
                riichiHoldRiverCount = board.Rivers[MjConstants.SelfIndex].Count;
                riichiHoldSince = Environment.TickCount64;
            }
            else
            {
                riichiHoldRiverCount = -1;
            }

            return;
        }

        // Watching / waiting with a 13-tile hand (13 - 3 * melds).
        if (snap.TilesRead == 13 - 3 * snap.MeldCount)
        {
            Advice = AdviceKind.Wait;
            WaitAcceptance = UkeireCalculator.Accept(snap.Counts, snap.MeldCount, seen);
            if (WaitAcceptance.Shanten == 0)
            {
                WaitTenpai = DiscardEvaluator.AnalyzeTenpai(
                    snap.Counts, snap.Melds, WaitAcceptance.Tiles, snap.AkaCount, ctx, assumeRiichi: board?.OwnRiichi == true);
                WaitFuriten = board is not null && TurnPolicy.IsHand13Furiten(snap.Counts, snap.MeldCount, seatDiscardHistory[MjConstants.SelfIndex]);
            }
        }
    }

    private CallAdvice? ComputeCallAdvice(
        in HandSnapshot snap,
        BoardSnapshot? board,
        EvalContext ctx,
        IReadOnlyList<ActionOption> actions,
        int[]? seen)
    {
        if (HasOption(actions, "Ron"))
            return new CallAdvice(CallAction.Ron, lastDiscardTile, -1, -1, -1, "winning call offered");
        if (HasOption(actions, "Tsumo"))
            return new CallAdvice(CallAction.Tsumo, lastDiscardTile, -1, -1, -1, "winning call offered");

        bool ponOffered = HasOption(actions, "Pon");
        bool chiOffered = HasOption(actions, "Chi");

        if (!ponOffered && !chiOffered)
        {
            if (CanRonLastDiscard(snap, board, ctx))
                return new CallAdvice(CallAction.Ron, lastDiscardTile, -1, -1, -1, "winning hand on last discard");
            return null;
        }

        if (snap.TilesRead != 13 - 3 * snap.MeldCount)
            return new CallAdvice(CallAction.Pass, -1, -1, -1, -1, "pass (hand unreadable)");

        int offeredTile = ResolveOfferedTile(snap.Counts, ponOffered, chiOffered);
        if (offeredTile >= 0)
            return EvaluateCallOn(snap, ctx, offeredTile, ponOffered, chiOffered, seen);

        // The discard could not be read. Judge every tile the offered buttons could be about: when no
        // candidate is worth calling the pass is certain, otherwise name the tiles the call applies to.
        string diag = $"TRACE unread discard: last={lastDiscardTile} recent=[{string.Join(" ", recentOpponentDiscards.Select(Tiles.Name))}]"
            + $" rivers:{EmjBoardReader.DescribeRiverReads()}";
        if (diag != traceLastUnread)
        {
            traceLastUnread = diag;
            MjLog.Info(diag);
        }

        CallAdvice? firstTake = null;
        var takeTiles = new List<string>();
        for (int tile = 0; tile < Tiles.TypeCount; tile++)
        {
            if (!IsLegalCall(snap.Counts, tile, ponOffered, chiOffered) || (seen is not null && seen[tile] >= 4))
                continue;

            CallAdvice candidate = EvaluateCallOn(snap, ctx, tile, ponOffered, chiOffered, seen);
            if (candidate.Action == CallAction.Pass)
                continue;

            firstTake ??= candidate;
            takeTiles.Add(Tiles.Name(tile));
        }

        if (firstTake is not { } take)
            return new CallAdvice(CallAction.Pass, -1, -1, -1, -1, "pass (discard unreadable, no possible tile is worth calling)");

        return take with { Reason = $"discard unreadable - only if it is {string.Join("/", takeTiles)}: {take.Reason}" };
    }

    private CallAdvice EvaluateCallOn(
        in HandSnapshot snap, EvalContext ctx, int offeredTile, bool ponOffered, bool chiOffered, int[]? seen)
    {
        bool oppRiichi = AnyRiichiThreat();
        var extras = new CallExtras { OfferedIsAka = lastDiscardIsAka, Threats = Threats };

        PonSuggestion pon = ponOffered
            ? CallPolicy.EvaluatePon(snap.Counts, snap.Melds, offeredTile, ctx, oppRiichi, seen, extras)
            : default;
        ChiSuggestion chi = chiOffered
            ? CallPolicy.EvaluateChi(snap.Counts, snap.Melds, offeredTile, ctx, oppRiichi, seen, extras)
            : default;

        bool preferPon = pon.Take && (!chi.Take
            || pon.ResultingShanten < chi.ResultingShanten
            || (pon.ResultingShanten == chi.ResultingShanten && pon.Value >= chi.Value));
        if (preferPon)
            return new CallAdvice(CallAction.Pon, offeredTile, -1, -1, pon.BestDiscard, pon.Reason);

        if (chi.Take)
            return new CallAdvice(CallAction.Chi, offeredTile, chi.ConsumeA, chi.ConsumeB, chi.BestDiscard, chi.Reason);

        string passReason = ponOffered && !string.IsNullOrEmpty(pon.Reason)
            ? $"pass ({pon.Reason})"
            : chiOffered && !string.IsNullOrEmpty(chi.Reason)
                ? $"pass ({chi.Reason})"
                : "pass";

        return new CallAdvice(CallAction.Pass, offeredTile, -1, -1, -1, passReason);
    }

    private int ResolveOfferedTile(int[] counts13, bool ponOffered, bool chiOffered)
    {
        if (lastDiscardTile >= 0 && IsLegalCall(counts13, lastDiscardTile, ponOffered, chiOffered))
            return lastDiscardTile;

        if (recentOpponentDiscards.Count == 0)
            return -1;

        // When multiple opponent rivers grew in one tick without readable seat winds (or out of turn order
        // after a cross-table call), pick the unique candidate tile legally callable for the offered buttons.
        int match = -1;
        foreach (int candidate in recentOpponentDiscards)
        {
            if (!IsLegalCall(counts13, candidate, ponOffered, chiOffered))
                continue;

            if (match >= 0 && match != candidate)
                return -1; // genuinely ambiguous
            match = candidate;
        }

        return match;
    }

    private bool CanRonLastDiscard(in HandSnapshot snap, BoardSnapshot? board, EvalContext ctx)
    {
        if (lastDiscardTile is < 0 or >= Tiles.TypeCount)
            return false;
        if (snap.TilesRead != 13 - 3 * snap.MeldCount || snap.Counts[lastDiscardTile] >= 4)
            return false;
        if (TurnPolicy.IsHand13Furiten(snap.Counts, snap.MeldCount, seatDiscardHistory[MjConstants.SelfIndex]))
            return false;

        Span<int> counts14 = stackalloc int[Tiles.TypeCount];
        snap.Counts.AsSpan().CopyTo(counts14);
        counts14[lastDiscardTile]++;

        WinResult? win = YakuCalculator.Evaluate(counts14, snap.Melds, new WinContext
        {
            WinTile = lastDiscardTile,
            Tsumo = false,
            Riichi = board?.OwnRiichi == true,
            SeatWind = ctx.SeatWind,
            RoundWind = ctx.RoundWind,
            Kuitan = ctx.Kuitan,
            AkaCount = snap.AkaCount,
            DoraIndicators = ctx.DoraIndicators,
        });
        return win is { HasYaku: true };
    }

    private static bool IsLegalCall(int[] counts13, int tile, bool ponOffered, bool chiOffered)
        => (ponOffered || chiOffered)
            && (!ponOffered || CanPon(counts13, tile))
            && (!chiOffered || CanChi(counts13, tile));

    private static bool CanPon(int[] counts13, int tile)
        => tile is >= 0 and < Tiles.TypeCount && counts13[tile] >= 2;

    private static bool CanChi(int[] counts13, int tile)
    {
        if (!Tiles.IsNumber(tile))
            return false;
        int rank = Tiles.Rank(tile);
        return (rank >= 3 && counts13[tile - 2] > 0 && counts13[tile - 1] > 0)
            || (rank is >= 2 and <= 8 && counts13[tile - 1] > 0 && counts13[tile + 1] > 0)
            || (rank <= 7 && counts13[tile + 1] > 0 && counts13[tile + 2] > 0);
    }

    /// <summary>Track river growth to identify the latest opponent discard and post-riichi pass-through genbutsu.</summary>
    private void TrackBoardDeltas(BoardSnapshot board)
    {
        // Detect new-hand reset without false-triggering when a pon/chi removes 1 tile from one river.
        bool handReset = false;
        int currTotal = 0;
        for (int i = 0; i < prevRiverLens.Length && i < board.Rivers.Count; i++)
            currTotal += board.Rivers[i].Count;

        if (riversSeeded)
        {
            int shrunkRivers = 0;
            int prevTotal = 0;
            for (int i = 0; i < prevRiverLens.Length && i < board.Rivers.Count; i++)
            {
                prevTotal += prevRiverLens[i];
                if (board.Rivers[i].Count < prevRiverLens[i])
                    shrunkRivers++;
            }

            bool firstDoraChanged = prevFirstDora >= 0
                && board.DoraIndicators.Count > 0
                && board.DoraIndicators[0] != prevFirstDora;

            bool scoreSettled = false;
            for (int i = 0; i < prevScores.Length && i < board.Panels.Count; i++)
            {
                int? prev = prevScores[i];
                int? curr = board.Panels[i].Score;
                if (prev.HasValue && curr.HasValue && curr.Value != prev.Value)
                {
                    int diff = curr.Value - prev.Value;
                    bool riichiDeposit = diff == -1000 && board.Panels[i].Riichi && !riichiActive[i];
                    if (!riichiDeposit)
                    {
                        scoreSettled = true;
                        break;
                    }
                }
            }

            bool clearedAfterResult = sawBetweenHands && Phase != BoardPhase.BetweenHands && currTotal <= 4;
            handReset = clearedAfterResult
                || firstDoraChanged
                || (scoreSettled && currTotal <= 4)
                || shrunkRivers >= 2
                || prevTotal - currTotal >= 3
                || (prevTotal >= 2 && currTotal == 0);
        }

        if (handReset)
        {
            Array.Clear(prevRiverLens);
            Array.Clear(riichiActive);
            Array.Fill(riichiDeclareTile, -1);
            Array.Fill(riichiTurn, -1);
            Array.Clear(riichiIppatsu);
            Array.Clear(prevOpenMeldCounts);
            foreach (List<int> list in seatDiscardHistory)
                list.Clear();
            foreach (List<int> list in passThroughSafe)
                list.Clear();
            recentOpponentDiscards.Clear();
            riversSeeded = currTotal <= 4;
            sawBetweenHands = false;
            lastDiscardTile = -1;
            lastActingSeat = -1;
            cachedRoundWind = -1;

            if (handHadDiscards)
            {
                MjLog.Info($"TRACE hand end: draw={lastRemainingDraws <= 1} lastRemaining={lastRemainingDraws} riichi={riichiSeenThisHand}");
                progress.OnHandEnd(exhaustiveDraw: lastRemainingDraws <= 1, riichiSeenThisHand);
            }
            handHadDiscards = false;
            riichiSeenThisHand = 0;
            lastRemainingDraws = 70;
            handStartPending = true;
            labelRoundWind = labelKyoku = -1;
            lastDiscardIsAka = false;
            tileCountMismatchLogged = false;
        }

        // Detect any new opponent open meld (cancels ippatsu across all seats).
        bool anyCallThisTick = false;
        if (riversSeeded && board.OpponentMeldsBySeat is { Count: >= 4 })
        {
            for (int i = 1; i < 4; i++)
            {
                int currMelds = board.OpponentMeldsBySeat[i].OpenMeldCount;
                if (currMelds > prevOpenMeldCounts[i])
                {
                    anyCallThisTick = true;
                    MjLog.Info($"TRACE opponent meld: seat {i} now {currMelds} open, tiles "
                        + $"[{string.Join(" ", board.OpponentMeldsBySeat[i].Tiles.Select(Tiles.Name))}]");
                }
                prevOpenMeldCounts[i] = currMelds;
            }
        }
        if (anyCallThisTick)
            Array.Clear(riichiIppatsu);

        // Collect all seats whose rivers grew since the previous tick.
        Span<int> growingSeats = stackalloc int[4];
        int growingCount = 0;
        for (int i = 0; i < prevRiverLens.Length && i < board.Rivers.Count; i++)
        {
            if (riversSeeded && board.Rivers[i].Count > prevRiverLens[i])
                growingSeats[growingCount++] = i;
        }

        if (growingCount > 0)
        {
            recentOpponentDiscards.Clear();
            bool ordered = OrderGrowingSeats(growingSeats[..growingCount], board);

            bool selfGrew = false;
            int oppGrowingCount = 0;
            bool lastRecentAka = false;
            for (int g = 0; g < growingCount; g++)
            {
                int seat = growingSeats[g];
                if (seat == MjConstants.SelfIndex)
                    selfGrew = true;
                else
                    oppGrowingCount++;

                IReadOnlyList<int> river = board.Rivers[seat];
                for (int k = prevRiverLens[seat]; k < river.Count; k++)
                {
                    int tile = river[k];
                    bool isAka = RiverSlotIsAka(board, seat, k);
                    seatDiscardHistory[seat].Add(tile);
                    if (seat != MjConstants.SelfIndex)
                    {
                        recentOpponentDiscards.Add(tile);
                        lastRecentAka = isAka;
                    }

                    if (ordered)
                    {
                        lastDiscardTile = seat != MjConstants.SelfIndex ? tile : -1;
                        lastDiscardIsAka = seat != MjConstants.SelfIndex && isAka;
                        lastActingSeat = seat;
                    }

                    // Any subsequent discard by a seat already in riichi ends their ippatsu window.
                    if (riichiActive[seat] && riichiIppatsu[seat] && seatDiscardHistory[seat].Count - 1 > riichiTurn[seat])
                        riichiIppatsu[seat] = false;

                    // Any tile discarded while another seat is already in riichi becomes pass-through genbutsu for that riichi.
                    for (int r = 0; r < riichiActive.Length; r++)
                    {
                        if (r != seat && riichiActive[r] && !passThroughSafe[r].Contains(tile))
                            passThroughSafe[r].Add(tile);
                    }
                }
            }

            if (!ordered)
            {
                // Multiple rivers grew without readable seat winds: avoid picking the wrong seat's discard.
                lastDiscardTile = selfGrew && Phase != BoardPhase.CallOffered
                    ? -1
                    : oppGrowingCount == 1 && recentOpponentDiscards.Count > 0
                        ? recentOpponentDiscards[^1]
                        : -1;
                lastDiscardIsAka = lastDiscardTile >= 0 && lastRecentAka;
                lastActingSeat = -1;
            }
        }

        if (!riversSeeded)
        {
            for (int i = 0; i < seatDiscardHistory.Length && i < board.Rivers.Count; i++)
            {
                seatDiscardHistory[i].Clear();
                seatDiscardHistory[i].AddRange(board.Rivers[i]);
            }
        }

        for (int i = 0; i < prevRiverLens.Length && i < board.Rivers.Count; i++)
            prevRiverLens[i] = board.Rivers[i].Count;

        // Update riichi state AFTER processing this tick's river growth so the riichi declaration discard itself
        // is already in that seat's river, and subsequent seats' discards start entering passThroughSafe.
        for (int i = 0; i < riichiActive.Length && i < board.Panels.Count; i++)
        {
            bool nowRiichi = board.Panels[i].Riichi;
            if (nowRiichi && !riichiActive[i])
            {
                riichiActive[i] = true;
                passThroughSafe[i].Clear();
                riichiDeclareTile[i] = seatDiscardHistory[i].Count > 0 ? seatDiscardHistory[i][^1] : -1;
                riichiTurn[i] = Math.Max(0, seatDiscardHistory[i].Count - 1);
                riichiIppatsu[i] = true;
            }
            else if (!nowRiichi && riichiActive[i])
            {
                riichiActive[i] = false;
                riichiDeclareTile[i] = -1;
                riichiTurn[i] = -1;
                riichiIppatsu[i] = false;
                passThroughSafe[i].Clear();
            }

            prevScores[i] = board.Panels[i].Score;
        }

        if (board.DoraIndicators.Count > 0)
            prevFirstDora = board.DoraIndicators[0];

        riversSeeded = true;
    }

    private static bool RiverSlotIsAka(BoardSnapshot board, int seat, int k)
        => seat >= 0 && seat < board.RiverAka.Count
            && k >= 0 && k < board.RiverAka[seat].Count
            && board.RiverAka[seat][k];

    /// <summary>
    /// Collect per-hand evidence (wall depth, riichi count) while discards are on the table, and interpret the
    /// first readable state of a new hand for <see cref="progress"/>. Runs after <see cref="TrackBoardDeltas"/>,
    /// which closes the previous hand on reset.
    /// </summary>
    private void TrackHandProgress(BoardSnapshot board)
    {
        if (board.TotalRiverTiles >= 1)
        {
            lastRemainingDraws = board.EstimatedRemainingDraws;
            int riichiNow = 0;
            foreach (PlayerPanel panel in board.Panels)
                if (panel.Riichi)
                    riichiNow++;
            riichiSeenThisHand = Math.Max(riichiSeenThisHand, riichiNow);
            handHadDiscards = true;
        }

        if (Phase == BoardPhase.BetweenHands || board.Panels.Count <= MjConstants.SelfIndex)
            return;

        int selfWind = EmjStrings.WindToIndex(board.Panels[MjConstants.SelfIndex].Wind);
        if (selfWind is < 0 or > 3)
            return;

        if (!handStartPending)
        {
            // The wind read at the hand's first state can be stale; re-interpret the start if it changes.
            if (progress.ObserveSelfWind(selfWind))
                MjLog.Info($"Hand start re-read with seat wind {EmjStrings.WindName(selfWind)}: {DescribeProgress()}");
            return;
        }

        if (EmjBoardReader.TryReadRoundInfo(out int labelWind, out int kyoku))
        {
            labelRoundWind = labelWind;
            labelKyoku = kyoku;
        }

        var scores = new int?[4];
        for (int i = 0; i < scores.Length && i < board.Panels.Count; i++)
            scores[i] = board.Panels[i].Score;

        progress.OnHandStart(selfWind, scores, Rules.IsQuickMatch, labelRoundWind, labelKyoku);
        handStartPending = false;
        MjLog.Info($"TRACE hand start: {DescribeProgress()} scores=[{string.Join(",", scores.Select(static x => x?.ToString() ?? "?"))}]");
    }

    /// <summary>One-line description of the tracked match progress, for the <c>/mj round</c> debug command.</summary>
    public string DescribeProgress()
    {
        var probe = new EvalContext { RoundNumber = progress.DealershipIndex, IsQuickMatch = Rules.IsQuickMatch };
        int selfWind = Board is { Panels.Count: > MjConstants.SelfIndex } b
            ? EmjStrings.WindToIndex(b.Panels[MjConstants.SelfIndex].Wind)
            : -1;
        return $"dealership={progress.DealershipIndex} ({HandLabel(progress.DealershipIndex)}) honba={progress.Honba} "
            + $"carriedSticks={progress.CarriedSticks} hasHand={progress.HasHand} pendingStart={handStartPending} "
            + $"label={labelRoundWind}/{labelKyoku} quick={Rules.IsQuickMatch} allLast={probe.IsAllLast} "
            + $"lateMatch={probe.IsLateMatch} seatWind={selfWind} ({EmjStrings.WindName(selfWind)})";
    }

    /// <summary>"East 3" for a dealership index, or "hand ?" when it is unknown.</summary>
    public static string HandLabel(int dealershipIndex)
        => dealershipIndex >= 0 ? $"{EmjStrings.WindName(dealershipIndex / 4)} {dealershipIndex % 4 + 1}" : "hand ?";

    /// <summary>
    /// Order seats whose rivers grew in the same poll tick into chronological turn order
    /// (East → South → West → North) starting after <see cref="lastActingSeat"/>.
    /// Returns false when multiple seats grew and seat winds are unavailable.
    /// </summary>
    private bool OrderGrowingSeats(Span<int> seats, BoardSnapshot board)
    {
        if (seats.Length <= 1)
            return true;

        Span<int> keys = stackalloc int[seats.Length];
        int anchorWind = lastActingSeat >= 0 && lastActingSeat < board.Panels.Count
            ? EmjStrings.WindToIndex(board.Panels[lastActingSeat].Wind)
            : -1;

        if (anchorWind < 0)
        {
            // No prior acting seat yet: start from East (wind 0), placing North (3) as the virtual predecessor.
            anchorWind = 3;
        }

        for (int i = 0; i < seats.Length; i++)
        {
            int seat = seats[i];
            int wind = seat < board.Panels.Count ? EmjStrings.WindToIndex(board.Panels[seat].Wind) : -1;
            if (wind < 0)
                return false;

            int dist = (wind - anchorWind + 4) % 4;
            keys[i] = dist == 0 ? 4 : dist;
        }

        // Insertion sort (at most 4 elements) by forward turn distance.
        for (int i = 1; i < seats.Length; i++)
        {
            int s = seats[i];
            int k = keys[i];
            int j = i - 1;
            while (j >= 0 && keys[j] > k)
            {
                seats[j + 1] = seats[j];
                keys[j + 1] = keys[j];
                j--;
            }
            seats[j + 1] = s;
            keys[j + 1] = k;
        }

        return true;
    }

    private List<ThreatInfo> BuildThreats(BoardSnapshot? board)
    {
        var list = new List<ThreatInfo>();
        if (board is null)
            return list;

        for (int i = 0; i < board.Panels.Count && i < board.Rivers.Count; i++)
        {
            if (i == MjConstants.SelfIndex)
                continue;

            int seatWind = EmjStrings.WindToIndex(board.Panels[i].Wind);

            if (board.Panels[i].Riichi)
            {
                list.Add(new ThreatInfo
                {
                    River = seatDiscardHistory[i].ToArray(),
                    PassThroughSafe = passThroughSafe[i].ToArray(),
                    IsRiichi = true,
                    IsDealer = seatWind == 0,
                    SeatWind = seatWind,
                    RiichiDeclareTile = riichiDeclareTile[i],
                    RiichiTurn = riichiTurn[i],
                    IsIppatsuTurn = riichiIppatsu[i],
                });
            }
            else if (i < board.OpponentMeldsBySeat.Count && board.OpponentMeldsBySeat[i].OpenMeldCount > 0)
            {
                OpponentSeatMelds om = board.OpponentMeldsBySeat[i];
                int visibleDora = om.AkaCount;
                foreach (int t in om.Tiles)
                    foreach (int ind in board.DoraIndicators)
                        if (YakuCalculator.DoraFromIndicator(ind) == t)
                            visibleDora++;

                list.Add(new ThreatInfo
                {
                    River = seatDiscardHistory[i].ToArray(),
                    IsRiichi = false,
                    IsDealer = seatWind == 0,
                    SeatWind = seatWind,
                    OpenMeldCount = om.OpenMeldCount,
                    MeldTiles = om.Tiles,
                    VisibleDoraInMelds = visibleDora,
                    AllMeldsTriplets = om.AllTriplets,
                });
            }
        }

        return list;
    }

    private bool AnyRiichiThreat()
    {
        for (int i = 0; i < Threats.Count; i++)
            if (Threats[i].IsRiichi)
                return true;
        return false;
    }

    private bool AnyHardOpenThreat()
    {
        for (int i = 0; i < Threats.Count; i++)
            if (!Threats[i].IsRiichi && Threats[i].IsHardThreat)
                return true;
        return false;
    }

    private EvalContext BuildEvalContext(in HandSnapshot snap, BoardSnapshot? board, TableRules rules)
    {
        Configuration cfg = Plugin.Cfg;

        int seatWind = board is not null && board.Panels.Count > MjConstants.SelfIndex
            ? EmjStrings.WindToIndex(board.Panels[MjConstants.SelfIndex].Wind)
            : -1;

        int roundWind = cfg.RoundWindOverride switch
        {
            RoundWindSetting.East => 0,
            RoundWindSetting.South => 1,
            _ when progress.DealershipIndex >= 0 => progress.DealershipIndex / 4,
            _ => cachedRoundWind >= 0
                ? cachedRoundWind
                : board is { RoundWind: >= 0 }
                    ? board.RoundWind
                    : rules.IsQuickMatch ? 0 : -1,
        };

        bool kuitan = cfg.KuitanOverride switch
        {
            KuitanSetting.ForceOn => true,
            KuitanSetting.ForceOff => false,
            _ => rules.KuitanEnabled,
        };

        bool closed = true;
        foreach (Meld m in snap.Melds)
        {
            if (m.IsOpen)
            {
                closed = false;
                break;
            }
        }

        int remainingDraws = board is not null
            ? Math.Max(0, board.EstimatedRemainingDraws - (Phase == BoardPhase.OurTurn ? 1 : 0))
            : 35;

        int ownScore = 25000;
        int[]? allScores = null;
        int[]? allSeatWinds = null;
        int riichiCount = 0;
        if (board is not null && board.Panels.Count == 4)
        {
            bool allHaveScores = true;
            bool allHaveWinds = true;
            var scores = new int[4];
            var winds = new int[4];
            for (int i = 0; i < 4; i++)
            {
                if (board.Panels[i].Riichi)
                    riichiCount++;
                if (board.Panels[i].Score is { } sc)
                    scores[i] = sc;
                else
                    allHaveScores = false;
                winds[i] = EmjStrings.WindToIndex(board.Panels[i].Wind);
                if (winds[i] < 0)
                    allHaveWinds = false;
            }

            if (board.Panels[MjConstants.SelfIndex].Score is { } selfSc)
                ownScore = selfSc;
            if (allHaveScores)
                allScores = scores;
            if (allHaveWinds)
                allSeatWinds = winds;
        }

        return new EvalContext
        {
            SeatWind = seatWind,
            RoundWind = roundWind,
            Dealer = seatWind == 0,
            Closed = closed,
            Kuitan = kuitan,
            RemainingDraws = remainingDraws,
            DoraIndicators = board?.DoraIndicators,
            AkaByType = snap.AkaByType,
            MeldAka = snap.MeldAka,
            OwnScore = ownScore,
            AllScores = allScores,
            AllSeatWinds = allSeatWinds,
            IsQuickMatch = rules.IsQuickMatch,
            RoundNumber = progress.DealershipIndex,
            Honba = progress.Honba,
            RiichiSticks = riichiCount + progress.CarriedSticks,
        };
    }

    private static string BuildSignature(
        BoardPhase phase,
        int state,
        in HandSnapshot snap,
        BoardSnapshot? board,
        EvalContext ctx,
        IReadOnlyList<ActionOption> actions,
        IReadOnlyList<ThreatInfo> threats,
        int offeredTile)
    {
        var sb = new System.Text.StringBuilder(192);
        int a5m = snap.AkaByType is { Length: > EmjTiles.RedFiveMan } ? snap.AkaByType[EmjTiles.RedFiveMan] : 0;
        int a5p = snap.AkaByType is { Length: > EmjTiles.RedFivePin } ? snap.AkaByType[EmjTiles.RedFivePin] : 0;
        int a5s = snap.AkaByType is { Length: > EmjTiles.RedFiveSou } ? snap.AkaByType[EmjTiles.RedFiveSou] : 0;

        sb.Append((int)phase).Append(':').Append(state).Append('|')
          .Append(snap.Notation).Append('#').Append(a5m).Append(',').Append(a5p).Append(',').Append(a5s)
          .Append('+').Append(snap.MeldAka).Append('#').Append(snap.MeldCount).Append(ctx.Closed ? 'C' : 'O')
          .Append('#').Append(snap.SlotTiles[13]).Append('|')
          .Append(ctx.SeatWind).Append(',').Append(ctx.RoundWind).Append(',').Append(ctx.Kuitan ? 1 : 0)
          .Append(',').Append(ctx.RemainingDraws)
          .Append(',').Append(ctx.RoundNumber).Append(',').Append(ctx.Honba).Append('|');

        if (board is not null)
        {
            int? ownScore = board.Panels.Count > MjConstants.SelfIndex ? board.Panels[MjConstants.SelfIndex].Score : null;
            bool canAffordRiichi = ownScore is null || ownScore.Value >= 1000;
            sb.Append(board.OwnRiichi ? 'R' : '_').Append(canAffordRiichi ? '1' : '0').Append(':');
            for (int i = 0; i < board.Rivers.Count; i++)
                sb.Append(board.Rivers[i].Count).Append(',');
            sb.Append('|');
            foreach (int d in board.DoraIndicators)
                sb.Append(d).Append(',');
            sb.Append('|').Append(board.OpponentMeldTiles.Count).Append('|');
        }

        sb.Append(threats.Count).Append(':');
        foreach (ThreatInfo t in threats)
            sb.Append(t.IsRiichi ? 'R' : 'O').Append(t.OpenMeldCount)
              .Append(t.River.Count).Append('+').Append(t.PassThroughSafe.Count)
              .Append('w').Append(t.SeatWind).Append(t.IsDealer ? 'D' : 'N')
              .Append(t.IsIppatsuTurn ? 'I' : '_').Append(',');
        sb.Append('|').Append(offeredTile).Append('|');

        foreach (ActionOption o in actions)
            sb.Append(o.Label).Append(',');

        return sb.ToString();
    }

    /// <summary>Own river length when the current riichi discard advice was computed, or -1 when none is held.</summary>
    private int riichiHoldRiverCount = -1;
    private long riichiHoldSince;
    private int riichiHoldLoggedState = -1;
    private const long RiichiHoldMaxMs = 30_000;

    /// <summary>
    /// After the Riichi button is pressed the game waits for the riichi discard in a state that is not one of
    /// the known own-turn codes, which used to drop the highlight exactly when the tile has to be picked.
    /// While our river has not grown since a riichi discard was advised, keep that advice on screen unchanged.
    /// </summary>
    private bool HoldRiichiAdvice(long now)
    {
        if (riichiHoldRiverCount < 0)
            return false;

        BoardSnapshot? board = EmjBoardReader.TryReadBoard(readRoundWind: false);
        bool pending = Advice == AdviceKind.Discard
            && BestDiscard >= 0
            && now - riichiHoldSince <= RiichiHoldMaxMs
            && board is not null
            && board.Rivers[MjConstants.SelfIndex].Count == riichiHoldRiverCount
            // The declaring tile may not show in the river; the hold also ends once the hand is back to waiting size.
            && EmjBoardReader.TryReadHand(out HandSnapshot held) && held.TilesRead % 3 == 2;

        if (Phase == BoardPhase.OurTurn)
        {
            // Seen live: once Riichi is pressed the own Riichi badge is up while the state is still "own turn",
            // which would replace the riichi discard by "discard the drawn tile". Keep the advice until the
            // declaring tile is in the river. Before the button is pressed nothing is held.
            if (!pending || board?.OwnRiichi != true)
                return false;
        }
        else if (!pending || Phase is not (BoardPhase.Watching or BoardPhase.CallOffered))
        {
            riichiHoldRiverCount = -1;
            return false;
        }

        if (riichiHoldLoggedState != State)
        {
            riichiHoldLoggedState = State;
            MjLog.Info($"Holding riichi discard advice in state {State}.");
        }

        Phase = BoardPhase.OurTurn;
        return true;
    }

    private void ClearAdvice()
    {
        Advice = AdviceKind.None;
        BestDiscard = -1;
        ForceDrawnSlot = false;
        TurnDecision = default;
        SelfKan = default;
        NineTerminals = default;
        Call = default;
        TsumoWin = null;
        TsumoPoints = 0;
        WaitAcceptance = default;
        WaitTenpai = null;
        WaitFuriten = false;
    }

    private void ResetTableState()
    {
        State = -1;
        Phase = BoardPhase.NoMatch;
        HandRead = false;
        TilesUnreadable = false;
        unreadableSince = 0;
        Snapshot = default;
        Board = null;
        Threats = Array.Empty<ThreatInfo>();
        Array.Clear(prevRiverLens);
        Array.Clear(riichiActive);
        Array.Fill(riichiDeclareTile, -1);
        Array.Fill(riichiTurn, -1);
        Array.Clear(riichiIppatsu);
        Array.Clear(prevOpenMeldCounts);
        Array.Clear(prevScores);
        foreach (List<int> list in seatDiscardHistory)
            list.Clear();
        foreach (List<int> list in passThroughSafe)
            list.Clear();
        recentOpponentDiscards.Clear();
        riversSeeded = false;
        prevFirstDora = -1;
        sawBetweenHands = false;
        lastDiscardTile = -1;
        lastActingSeat = -1;
        cachedRoundWind = -1;
        progress.Reset();
        riichiHoldRiverCount = -1;
        handHadDiscards = false;
        lastRemainingDraws = 70;
        riichiSeenThisHand = 0;
        handStartPending = true;
        labelRoundWind = labelKyoku = -1;
        lastDiscardIsAka = false;
        tileCountMismatchLogged = false;
        lastSignature = string.Empty;
        ClearAdvice();
    }

    private static bool HasOption(IReadOnlyList<ActionOption> actions, string substring)
    {
        foreach (ActionOption o in actions)
            if (o.Label.Contains(substring, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static int FirstTile(int[] counts)
    {
        for (int t = 0; t < counts.Length; t++)
            if (counts[t] > 0)
                return t;
        return 0;
    }

    private static BoardPhase MapPhase(bool present, int state)
    {
        if (!present)
            return BoardPhase.NoMatch;

        // 6 = after-draw, 28 = post-call discard, 30 = discard turn; 15 = call decision; 2/29/32 = result / new hand.
        return state switch
        {
            6 or 28 or 30 => BoardPhase.OurTurn,
            15 => BoardPhase.CallOffered,
            2 or 29 or 32 => BoardPhase.BetweenHands,
            _ => BoardPhase.Watching,
        };
    }

    private static bool AddonPresent()
    {
        unsafe
        {
            return EmjBoardReader.TryGetAddon(out _);
        }
    }
}
