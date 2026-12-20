using MahjongXiv.Engine;

namespace MahjongXiv.Simulator;

internal sealed class SimPlayer
{
    public int[] Counts { get; } = new int[Tiles.TypeCount];
    public int[] AkaByType { get; } = new int[Tiles.TypeCount];
    public List<int> River { get; } = [];
    public List<int> PassThroughSafe { get; } = [];
    public List<Meld> Melds { get; } = [];
    public int MeldAka;
    public bool Riichi;
    public bool Ippatsu;
    public int RiichiDeclareTile = -1;
    public int RiichiTurn = -1;

    public bool IsClosed => Melds.All(static m => !m.IsOpen);
    public int OpenMeldCount => Melds.Count(static m => m.IsOpen);

    public void Add(int tileId)
    {
        Counts[TileId.Type(tileId)]++;
        if (TileId.IsAka(tileId))
            AkaByType[TileId.Type(tileId)]++;
    }

    /// <summary>Remove one copy for a discard, preferring a plain copy. Returns true if the red one left.</summary>
    public bool RemoveForDiscard(int type)
    {
        Counts[type]--;
        if (AkaByType[type] > Counts[type])
        {
            AkaByType[type]--;
            return true;
        }

        return false;
    }

    /// <summary>Move two hand copies plus the claimed discard into a pon. Aka stay scorable via <see cref="MeldAka"/>.</summary>
    public void TakePon(int type, bool calledAka)
    {
        for (int n = 0; n < 2; n++)
        {
            Counts[type]--;
            if (AkaByType[type] > Counts[type])
            {
                AkaByType[type]--;
                MeldAka++;
            }
        }

        if (calledAka)
            MeldAka++;
        Melds.Add(new Meld(MeldKind.Pon, [type, type, type]));
    }

    /// <summary>Move two hand copies plus kamicha's discard into a chi, tracking red fives.</summary>
    public void TakeChi(int calledType, bool calledAka, int a, int b)
    {
        foreach (int t in new[] { a, b })
        {
            Counts[t]--;
            if (AkaByType[t] > Counts[t])
            {
                AkaByType[t]--;
                MeldAka++;
            }
        }

        if (calledAka)
            MeldAka++;
        int[] tiles = [calledType, a, b];
        Array.Sort(tiles);
        Melds.Add(new Meld(MeldKind.Chii, tiles));
    }

    public void TakeAnkan(int type)
    {
        Counts[type] -= 4;
        MeldAka += AkaByType[type];
        AkaByType[type] = 0;
        Melds.Add(new Meld(MeldKind.Kan, [type, type, type, type], IsOpen: false));
    }

    public bool TakeKakan(int type)
    {
        for (int i = 0; i < Melds.Count; i++)
        {
            if (Melds[i].Kind == MeldKind.Pon && Melds[i].IsOpen && Melds[i].Tiles[0] == type)
            {
                Counts[type]--;
                if (AkaByType[type] > Counts[type])
                {
                    AkaByType[type]--;
                    MeldAka++;
                }
                Melds[i] = new Meld(MeldKind.Kan, [type, type, type, type], IsOpen: true);
                return true;
            }
        }

        return false;
    }
}

internal sealed record HandOutcome
{
    public int Winner { get; init; } = -1;
    public int DealIn { get; init; } = -1;
    public required int[] Deltas { get; init; }
    public bool ExhaustiveDraw { get; init; }
    public required bool DealerKeeps { get; init; }
    public required int SticksLeft { get; init; }
    public required bool[] RiichiDeclared { get; init; }
    public required bool[] OpenedHand { get; init; }
    public int WinHan { get; init; }
    public int WinPoints { get; init; }

    /// <summary>Second ron winner on a double ron, else -1.</summary>
    public int SecondWinner { get; init; } = -1;
    public int SecondWinHan { get; init; }
    public int SecondWinPoints { get; init; }

    /// <summary>Total the discarder paid (every winning hand plus honba).</summary>
    public int DealInLoss { get; init; }

    /// <summary>Hand ended by an abortive draw: no payments, dealer keeps the seat, sticks stay on the table.</summary>
    public bool AbortiveDraw { get; init; }

    /// <summary>Tenpai flags by seat at an exhaustive draw, else null.</summary>
    public bool[]? TenpaiAtDraw { get; init; }
}

/// <summary>
/// Full Doman Mahjong hand simulator: exact han/fu scoring with kiriage mangan, riichi + ippatsu + ura,
/// honba, haitei/houtei, rinshan/chankan, river furiten, post-riichi pass-through genbutsu,
/// pon, chi (with kuikae enforcement), and self-kan (ankan + kakan + kandora).
/// </summary>
internal static class HandSimulator
{
    public static HandOutcome Play(
        int dealer,
        int roundWind,
        int roundNumber,
        bool isQuickMatch,
        int honba,
        SimPolicy[] policies,
        Random rng,
        int stickPot,
        int[] currentScores)
    {
        var wall = new Wall(rng);
        var players = new SimPlayer[4];
        for (int s = 0; s < 4; s++)
            players[s] = new SimPlayer();
        for (int n = 0; n < 13; n++)
            for (int s = 0; s < 4; s++)
                players[(dealer + s) % 4].Add(wall.Draw());

        var deltas = new int[4];
        int pot = stickPot;
        var declared = new bool[4];
        int turn = dealer;
        bool anyCall = false;

        while (wall.HasDraws)
        {
            SimPlayer p = players[turn];
            int drawId = wall.Draw();
            p.Add(drawId);
            bool rinshan = false;

            // Self-turn loop: handles rinshan draws after ankan/kakan before a discard is made.
            while (true)
            {
                bool haitei = !rinshan && !wall.HasDraws;

                if (ShantenCalculator.Calculate(p.Counts, p.Melds.Count) == ShantenCalculator.Complete)
                {
                    WinResult? result = YakuCalculator.Evaluate(
                        p.Counts, p.Melds,
                        WinCtx(p, turn, dealer, roundWind, TileId.Type(drawId), tsumo: true, lastTile: haitei, rinshan: rinshan, chankan: false, wall, extraAka: 0));
                    if (result is { HasYaku: true })
                        return ScoreTsumo(turn, dealer, honba, result, deltas, pot, declared, players);
                }

                // Nine terminals: first draw of this player's hand, no call yet in the hand.
                if (!rinshan && !anyCall && p.River.Count == 0
                    && DistinctTerminalHonorTypes(p.Counts) >= 9
                    && CallPolicy.EvaluateNineTerminals(p.Counts).Redeal)
                {
                    return AbortiveOutcome(deltas, pot, declared, players);
                }

                // Self-kan opportunity (ankan / kakan).
                if (wall.CanKan && wall.Remaining >= 1)
                {
                    bool oppRiichi = AnyOtherRiichi(players, turn);
                    bool anyHardOpen = AnyHardOpenThreat(players, turn, dealer, wall);
                    int[] seen = BuildSeen(players, turn, wall);
                    EvalContext ctx = EvalCtx(p, turn, dealer, roundWind, roundNumber, isQuickMatch, honba, pot, currentScores, deltas, wall);
                    SimKan kan = policies[turn].SelfKan(new KanQuery
                    {
                        Counts14 = p.Counts,
                        Melds = p.Melds,
                        Context = ctx,
                        OpponentRiichi = oppRiichi,
                        OwnRiichi = p.Riichi,
                        Seen = seen,
                        DrawnTile = TileId.Type(drawId),
                        AnyHardOpenThreat = anyHardOpen,
                    });
                    if (kan.Take && kan.Tile is >= 0 and < Tiles.TypeCount)
                    {
                        if (kan.IsAnkan && p.Counts[kan.Tile] >= 4)
                        {
                            p.TakeAnkan(kan.Tile);
                            anyCall = true;
                            foreach (SimPlayer pl in players)
                                pl.Ippatsu = false;
                            drawId = wall.DrawReplacement();
                            p.Add(drawId);
                            if (IsFourKanAbort(players, wall))
                                return AbortiveOutcome(deltas, pot, declared, players);
                            rinshan = true;
                            continue;
                        }
                        if (!kan.IsAnkan && !p.Riichi && p.Counts[kan.Tile] >= 1)
                        {
                            // Check Chankan (robbing the kakan) before completing the kan.
                            HandOutcome? chankanOutcome = CheckRonOnTile(
                                players, turn, dealer, roundWind, honba, kan.Tile, extraAka: false,
                                isLastTile: false, chankan: true, wall, deltas, pot, declared);
                            if (chankanOutcome is not null)
                                return chankanOutcome;

                            if (p.TakeKakan(kan.Tile))
                            {
                                anyCall = true;
                                foreach (SimPlayer pl in players)
                                    pl.Ippatsu = false;
                                drawId = wall.DrawReplacement();
                                p.Add(drawId);
                                if (IsFourKanAbort(players, wall))
                                    return AbortiveOutcome(deltas, pot, declared, players);
                                rinshan = true;
                                continue;
                            }
                        }
                    }
                }

                break;
            }

            p.Ippatsu = false;

            int discardType;
            if (p.Riichi)
            {
                discardType = TileId.Type(drawId);
            }
            else
            {
                bool canRiichi = p.IsClosed && currentScores[turn] + deltas[turn] >= 1000 && wall.Remaining >= 4;
                SimTurn decision = policies[turn].Turn(BuildInput(players, turn, dealer, roundWind, roundNumber, isQuickMatch, honba, pot, currentScores, deltas, wall, canRiichi));
                if (decision.Discard < 0 || p.Counts[decision.Discard] <= 0)
                {
                    discardType = TileId.Type(drawId);
                }
                else
                {
                    discardType = decision.Discard;
                    if (decision.DeclareRiichi && canRiichi)
                    {
                        p.Riichi = true;
                        p.Ippatsu = true;
                        p.RiichiDeclareTile = discardType;
                        p.RiichiTurn = p.River.Count;
                        declared[turn] = true;
                        deltas[turn] -= 1000;
                        pot++;
                    }
                }
            }

            while (true)
            {
                bool akaLeft = p.RemoveForDiscard(discardType);
                p.River.Add(discardType);

                HandOutcome? ronOutcome = CheckRonOnTile(
                    players, turn, dealer, roundWind, honba, discardType, extraAka: akaLeft,
                    isLastTile: !wall.HasDraws, chankan: false, wall, deltas, pot, declared);
                if (ronOutcome is not null)
                    return ronOutcome;

                // Nobody ronned this discard: record it as pass-through genbutsu for every other seat already in riichi.
                for (int s = 0; s < 4; s++)
                {
                    if (s != turn && players[s].Riichi && !players[s].PassThroughSafe.Contains(discardType))
                        players[s].PassThroughSafe.Add(discardType);
                }

                if (!wall.HasDraws)
                    break;

                // Pon has priority over Chi.
                (int ponSeat, SimCall ponSug) = FindPonCaller(players, policies, turn, dealer, roundWind, roundNumber, isQuickMatch, honba, pot, currentScores, deltas, discardType, akaLeft, wall);
                if (ponSeat >= 0)
                {
                    p.River.RemoveAt(p.River.Count - 1);
                    players[ponSeat].TakePon(discardType, akaLeft);
                    anyCall = true;
                    foreach (SimPlayer pl in players)
                        pl.Ippatsu = false;

                    turn = ponSeat;
                    p = players[turn];
                    discardType = ChoosePostCallDiscard(players, policies, turn, dealer, roundWind, roundNumber, isQuickMatch, honba, pot, currentScores, deltas, wall, ponSug.BestDiscard, forbidA: discardType, forbidB: -1);
                    continue;
                }

                // Chi from kamicha (next seat in turn order).
                int chiSeat = (turn + 1) % 4;
                SimPlayer chiPlayer = players[chiSeat];
                if (!chiPlayer.Riichi && Tiles.IsNumber(discardType))
                {
                    bool anyRiichi = AnyOtherRiichi(players, chiSeat);
                    int[] seen = BuildSeen(players, chiSeat, wall);
                    SimCall chiSug = policies[chiSeat].Chi(new CallQuery
                    {
                        Counts13 = chiPlayer.Counts,
                        Melds = chiPlayer.Melds,
                        Tile = discardType,
                        TileIsAka = akaLeft,
                        Context = EvalCtx(chiPlayer, chiSeat, dealer, roundWind, roundNumber, isQuickMatch, honba, pot, currentScores, deltas, wall),
                        OpponentRiichi = anyRiichi,
                        Seen = seen,
                        Threats = BuildThreats(players, chiSeat, dealer, wall),
                        OwnRiver = chiPlayer.River,
                    });
                    if (chiSug.Take
                        && chiSug.ConsumeA is >= 0 and < Tiles.TypeCount
                        && chiSug.ConsumeB is >= 0 and < Tiles.TypeCount
                        && chiSug.ConsumeA != chiSug.ConsumeB
                        && chiPlayer.Counts[chiSug.ConsumeA] > 0
                        && chiPlayer.Counts[chiSug.ConsumeB] > 0)
                    {
                        int lo = Math.Min(chiSug.ConsumeA, chiSug.ConsumeB);
                        int hi = Math.Max(chiSug.ConsumeA, chiSug.ConsumeB);
                        int kuikaeOther = lo == discardType - 2 && hi == discardType - 1 && Tiles.Rank(discardType) >= 4
                            ? discardType - 3
                            : lo == discardType + 1 && hi == discardType + 2 && Tiles.Rank(discardType) <= 6
                                ? discardType + 3
                                : -1;

                        p.River.RemoveAt(p.River.Count - 1);
                        chiPlayer.TakeChi(discardType, akaLeft, chiSug.ConsumeA, chiSug.ConsumeB);
                        anyCall = true;
                        foreach (SimPlayer pl in players)
                            pl.Ippatsu = false;

                        turn = chiSeat;
                        p = players[turn];
                        discardType = ChoosePostCallDiscard(players, policies, turn, dealer, roundWind, roundNumber, isQuickMatch, honba, pot, currentScores, deltas, wall, chiSug.BestDiscard, forbidA: discardType, forbidB: kuikaeOther);
                        continue;
                    }
                }

                break;
            }

            turn = (turn + 1) % 4;
        }

        return ScoreExhaustiveDraw(dealer, deltas, pot, declared, players);
    }

    private static int ChoosePostCallDiscard(
        SimPlayer[] players,
        SimPolicy[] policies,
        int turn,
        int dealer,
        int roundWind,
        int roundNumber,
        bool isQuickMatch,
        int honba,
        int pot,
        int[] currentScores,
        int[] deltas,
        Wall wall,
        int preferred,
        int forbidA,
        int forbidB)
    {
        SimPlayer p = players[turn];
        SimTurn after = policies[turn].Turn(BuildInput(players, turn, dealer, roundWind, roundNumber, isQuickMatch, honba, pot, currentScores, deltas, wall, riichiAvailable: false));
        int candidate = after.Discard;

        bool IsLegal(int t) => t is >= 0 and < Tiles.TypeCount && p.Counts[t] > 0 && t != forbidA && t != forbidB;

        if (IsLegal(candidate))
            return candidate;
        if (IsLegal(preferred))
            return preferred;
        foreach (int t in after.Fallbacks)
            if (IsLegal(t))
                return t;

        for (int t = 0; t < Tiles.TypeCount; t++)
            if (IsLegal(t))
                return t;
        return FirstHeld(p);
    }

    private static HandOutcome? CheckRonOnTile(
        SimPlayer[] players,
        int discarder,
        int dealer,
        int roundWind,
        int honba,
        int tile,
        bool extraAka,
        bool isLastTile,
        bool chankan,
        Wall wall,
        int[] deltas,
        int pot,
        bool[] declared)
    {
        // Collect every seat that can legally ron, in turn order from the seat after the discarder.
        var winners = new List<(int Seat, WinResult Result)>(3);
        for (int k = 1; k < 4; k++)
        {
            int seat = (discarder + k) % 4;
            SimPlayer opp = players[seat];
            if (opp.Counts[tile] >= 4)
                continue;

            opp.Counts[tile]++;
            bool complete = ShantenCalculator.Calculate(opp.Counts, opp.Melds.Count) == ShantenCalculator.Complete;
            if (complete && !IsFuriten(opp, tile))
            {
                WinResult? result = YakuCalculator.Evaluate(
                    opp.Counts, opp.Melds,
                    WinCtx(opp, seat, dealer, roundWind, tile, tsumo: false, lastTile: isLastTile, rinshan: false, chankan: chankan, wall, extraAka: extraAka ? 1 : 0));
                if (result is { HasYaku: true })
                    winners.Add((seat, result));
            }

            opp.Counts[tile]--;
        }

        return winners.Count switch
        {
            0 => null,
            3 => AbortiveOutcome(deltas, pot, declared, players),
            _ => ScoreRon(winners, discarder, dealer, honba, deltas, pot, declared, players),
        };
    }

    private static (int Seat, SimCall Suggestion) FindPonCaller(
        SimPlayer[] players,
        SimPolicy[] policies,
        int discarder,
        int dealer,
        int roundWind,
        int roundNumber,
        bool isQuickMatch,
        int honba,
        int pot,
        int[] currentScores,
        int[] deltas,
        int discardType,
        bool discardIsAka,
        Wall wall)
    {
        for (int k = 1; k < 4; k++)
        {
            int seat = (discarder + k) % 4;
            SimPlayer opp = players[seat];
            if (opp.Riichi || opp.Counts[discardType] < 2)
                continue;

            bool anyRiichi = AnyOtherRiichi(players, seat);
            int[] seen = BuildSeen(players, seat, wall);
            SimCall sug = policies[seat].Pon(new CallQuery
            {
                Counts13 = opp.Counts,
                Melds = opp.Melds,
                Tile = discardType,
                TileIsAka = discardIsAka,
                Context = EvalCtx(opp, seat, dealer, roundWind, roundNumber, isQuickMatch, honba, pot, currentScores, deltas, wall),
                OpponentRiichi = anyRiichi,
                Seen = seen,
                Threats = BuildThreats(players, seat, dealer, wall),
                OwnRiver = opp.River,
            });
            if (sug.Take)
                return (seat, sug);
        }

        return (-1, default);
    }

    private static bool AnyHardOpenThreat(SimPlayer[] players, int self, int dealer, Wall wall)
    {
        for (int s = 0; s < 4; s++)
        {
            if (s == self || players[s].Riichi || players[s].OpenMeldCount == 0)
                continue;
            if (BuildOpenThreat(players[s], s, dealer, wall).IsHardThreat)
                return true;
        }
        return false;
    }

    private static ThreatInfo BuildOpenThreat(SimPlayer opp, int seat, int dealer, Wall wall)
    {
        var meldTiles = new List<int>();
        bool allTriplets = opp.OpenMeldCount > 0;
        int visibleDora = opp.MeldAka;
        foreach (Meld m in opp.Melds)
        {
            if (!m.IsOpen)
                continue;
            if (m.Kind == MeldKind.Chii)
                allTriplets = false;
            foreach (int t in m.Tiles)
            {
                meldTiles.Add(t);
                foreach (int ind in wall.DoraIndicators)
                    if (YakuCalculator.DoraFromIndicator(ind) == t)
                        visibleDora++;
            }
        }

        return new ThreatInfo
        {
            River = opp.River,
            IsRiichi = false,
            IsDealer = seat == dealer,
            SeatWind = (seat - dealer + 4) % 4,
            OpenMeldCount = opp.OpenMeldCount,
            MeldTiles = meldTiles,
            VisibleDoraInMelds = visibleDora,
            AllMeldsTriplets = allTriplets,
        };
    }

    private static bool AnyOtherRiichi(SimPlayer[] players, int self)
    {
        for (int s = 0; s < 4; s++)
            if (s != self && players[s].Riichi)
                return true;
        return false;
    }

    private static int FirstHeld(SimPlayer p)
    {
        for (int t = 0; t < Tiles.TypeCount; t++)
            if (p.Counts[t] > 0)
                return t;
        return 0;
    }

    private static EvalContext EvalCtx(
        SimPlayer p,
        int seat,
        int dealer,
        int roundWind,
        int roundNumber,
        bool isQuickMatch,
        int honba,
        int pot,
        int[] currentScores,
        int[] deltas,
        Wall wall)
    {
        var allScores = new int[4];
        var allWinds = new int[4];
        allScores[0] = currentScores[seat] + deltas[seat];
        allWinds[0] = (seat - dealer + 4) % 4;
        int idx = 1;
        for (int s = 0; s < 4; s++)
        {
            if (s == seat)
                continue;
            allScores[idx] = currentScores[s] + deltas[s];
            allWinds[idx++] = (s - dealer + 4) % 4;
        }

        return new EvalContext
        {
            SeatWind = (seat - dealer + 4) % 4,
            RoundWind = roundWind,
            Dealer = seat == dealer,
            Closed = p.IsClosed,
            Kuitan = true,
            RemainingDraws = Math.Max(1, wall.Remaining),
            DoraIndicators = wall.DoraIndicators,
            AkaByType = p.AkaByType,
            MeldAka = p.MeldAka,
            OwnScore = allScores[0],
            AllScores = allScores,
            AllSeatWinds = allWinds,
            RoundNumber = roundNumber,
            IsQuickMatch = isQuickMatch,
            Honba = honba,
            RiichiSticks = pot,
        };
    }

    private static int[] BuildSeen(SimPlayer[] players, int seat, Wall wall)
    {
        SimPlayer p = players[seat];
        var seen = new int[Tiles.TypeCount];
        Array.Copy(p.Counts, seen, Tiles.TypeCount);
        foreach (SimPlayer other in players)
        {
            foreach (int t in other.River)
                seen[t]++;
            foreach (Meld meld in other.Melds)
                foreach (int t in meld.Tiles)
                    seen[t]++;
        }

        foreach (int ind in wall.DoraIndicators)
            seen[ind] = Math.Min(4, seen[ind] + 1);
        for (int t = 0; t < Tiles.TypeCount; t++)
            seen[t] = Math.Min(seen[t], 4);
        return seen;
    }

    private static TurnInput BuildInput(
        SimPlayer[] players,
        int turn,
        int dealer,
        int roundWind,
        int roundNumber,
        bool isQuickMatch,
        int honba,
        int pot,
        int[] currentScores,
        int[] deltas,
        Wall wall,
        bool riichiAvailable)
    {
        SimPlayer p = players[turn];
        int[] seen = BuildSeen(players, turn, wall);

        return new TurnInput
        {
            Counts14 = p.Counts,
            Melds = p.Melds,
            Seen = seen,
            Context = EvalCtx(p, turn, dealer, roundWind, roundNumber, isQuickMatch, honba, pot, currentScores, deltas, wall),
            Threats = BuildThreats(players, turn, dealer, wall),
            OwnRiver = p.River,
            AllOpponentRivers = OpponentRivers(players, turn),
            RiichiAvailable = riichiAvailable,
        };
    }

    /// <summary>The rivers of the three players other than <paramref name="self"/>.</summary>
    private static IReadOnlyList<int>[] OpponentRivers(SimPlayer[] players, int self)
    {
        var rivers = new IReadOnlyList<int>[players.Length - 1];
        int k = 0;
        for (int s = 0; s < players.Length; s++)
        {
            if (s != self)
                rivers[k++] = players[s].River;
        }

        return rivers;
    }

    /// <summary>Threats as seen from <paramref name="self"/>: every other seat in riichi, or with at least one open meld.</summary>
    private static List<ThreatInfo> BuildThreats(SimPlayer[] players, int self, int dealer, Wall wall)
    {
        var threats = new List<ThreatInfo>();
        for (int s = 0; s < 4; s++)
        {
            if (s == self)
                continue;

            if (players[s].Riichi)
            {
                threats.Add(new ThreatInfo
                {
                    River = players[s].River,
                    PassThroughSafe = players[s].PassThroughSafe,
                    IsRiichi = true,
                    IsDealer = s == dealer,
                    SeatWind = (s - dealer + 4) % 4,
                    RiichiDeclareTile = players[s].RiichiDeclareTile,
                    RiichiTurn = players[s].RiichiTurn,
                    IsIppatsuTurn = players[s].Ippatsu,
                });
            }
            else if (players[s].OpenMeldCount > 0)
            {
                threats.Add(BuildOpenThreat(players[s], s, dealer, wall));
            }
        }

        return threats;
    }

    private static WinContext WinCtx(
        SimPlayer p,
        int seat,
        int dealer,
        int roundWind,
        int winTile,
        bool tsumo,
        bool lastTile,
        bool rinshan,
        bool chankan,
        Wall wall,
        int extraAka)
        => new()
        {
            WinTile = winTile,
            Tsumo = tsumo,
            Riichi = p.Riichi,
            Ippatsu = p.Ippatsu,
            Haitei = tsumo && lastTile,
            Houtei = !tsumo && lastTile,
            Rinshan = rinshan,
            Chankan = chankan,
            SeatWind = (seat - dealer + 4) % 4,
            RoundWind = roundWind,
            Kuitan = true,
            AkaCount = p.AkaByType.Sum() + p.MeldAka + extraAka,
            DoraIndicators = wall.DoraIndicators,
            UraIndicators = wall.UraIndicators,
        };

    private static bool IsFuriten(SimPlayer p, int justAdded)
    {
        p.Counts[justAdded]--;
        try
        {
            return TurnPolicy.IsHand13Furiten(p.Counts, p.Melds.Count, p.River);
        }
        finally
        {
            p.Counts[justAdded]++;
        }
    }

    private static bool[] OpenedFlags(SimPlayer[] players)
        => [players[0].OpenMeldCount > 0, players[1].OpenMeldCount > 0, players[2].OpenMeldCount > 0, players[3].OpenMeldCount > 0];

    private static HandOutcome ScoreTsumo(
        int winner, int dealer, int honba, WinResult result, int[] deltas, int pot, bool[] declared, SimPlayer[] players)
    {
        TsumoSplit split = DomanScoring.TsumoPayments(result.TotalHan, result.Fu, winner == dealer, result.IsYakuman);
        AddInto(deltas, Settlement.Tsumo(winner, dealer, honba, pot, split));
        return new HandOutcome
        {
            Winner = winner,
            Deltas = deltas,
            DealerKeeps = winner == dealer,
            SticksLeft = 0,
            RiichiDeclared = declared,
            OpenedHand = OpenedFlags(players),
            WinHan = result.TotalHan,
            WinPoints = split.Total + honba * 300,
        };
    }

    private static HandOutcome ScoreRon(
        List<(int Seat, WinResult Result)> winners, int discarder, int dealer, int honba, int[] deltas, int pot, bool[] declared, SimPlayer[] players)
    {
        var paid = new (int Seat, int Points)[winners.Count];
        for (int i = 0; i < winners.Count; i++)
            paid[i] = (winners[i].Seat, DomanScoring.Points(winners[i].Result, winners[i].Seat == dealer, tsumo: false));

        int[] settlement = Settlement.Ron(paid, discarder, honba, pot);
        AddInto(deltas, settlement);

        bool two = winners.Count == 2;
        return new HandOutcome
        {
            Winner = paid[0].Seat,
            DealIn = discarder,
            Deltas = deltas,
            DealerKeeps = paid[0].Seat == dealer || (two && paid[1].Seat == dealer),
            SticksLeft = 0,
            RiichiDeclared = declared,
            OpenedHand = OpenedFlags(players),
            WinHan = winners[0].Result.TotalHan,
            WinPoints = paid[0].Points + honba * 300,
            SecondWinner = two ? paid[1].Seat : -1,
            SecondWinHan = two ? winners[1].Result.TotalHan : 0,
            SecondWinPoints = two ? paid[1].Points : 0,
            DealInLoss = -settlement[discarder],
        };
    }

    private static HandOutcome ScoreExhaustiveDraw(int dealer, int[] deltas, int pot, bool[] declared, SimPlayer[] players)
    {
        var tenpai = new bool[4];
        for (int s = 0; s < 4; s++)
            tenpai[s] = ShantenCalculator.Calculate(players[s].Counts, players[s].Melds.Count) <= 0;

        AddInto(deltas, Settlement.ExhaustiveDraw(tenpai));
        return new HandOutcome
        {
            Deltas = deltas,
            ExhaustiveDraw = true,
            TenpaiAtDraw = tenpai,
            DealerKeeps = tenpai[dealer],
            SticksLeft = pot,
            RiichiDeclared = declared,
            OpenedHand = OpenedFlags(players),
        };
    }

    /// <summary>Abortive draw: no payments, dealer keeps the seat, riichi sticks stay on the table.</summary>
    private static HandOutcome AbortiveOutcome(int[] deltas, int pot, bool[] declared, SimPlayer[] players)
        => new()
        {
            Deltas = deltas,
            AbortiveDraw = true,
            ExhaustiveDraw = false,
            DealerKeeps = true,
            SticksLeft = pot,
            RiichiDeclared = declared,
            OpenedHand = OpenedFlags(players),
        };

    /// <summary>Four kans declared in the hand, not all by the same player.</summary>
    private static bool IsFourKanAbort(SimPlayer[] players, Wall wall)
    {
        if (wall.KanCount != 4)
            return false;
        foreach (SimPlayer pl in players)
            if (pl.Melds.Count(static m => m.Kind == MeldKind.Kan) == 4)
                return false;
        return true;
    }

    private static int DistinctTerminalHonorTypes(int[] counts)
    {
        int n = 0;
        foreach (int t in Tiles.TerminalsAndHonors)
            if (counts[t] > 0)
                n++;
        return n;
    }

    private static void AddInto(int[] deltas, int[] change)
    {
        for (int s = 0; s < 4; s++)
            deltas[s] += change[s];
    }
}
