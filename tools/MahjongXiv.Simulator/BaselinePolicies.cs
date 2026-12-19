extern alias Baseline;

using MahjongXiv.Engine;
using B = Baseline::MahjongXiv.Engine;

namespace MahjongXiv.Simulator;

/// <summary>
/// Opponent policies backed by the frozen engine snapshot (<c>MahjongXiv.Engine.Baseline</c>, commit 6bcddb5).
/// Inputs are built by the simulator with live types and converted field by field; only fields the baseline
/// types have are copied.
/// </summary>
internal static class BaselinePolicies
{
    /// <summary>The engine as shipped at 6bcddb5: default options, standard call and kan policy.</summary>
    public static readonly SimPolicy V4Baseline = new(
        "V4Baseline",
        input => Turn(input, B.EvalOptions.Default),
        Pon,
        Chi,
        Kan);

    /// <summary>Legacy options (no lookahead, naive push/fold, always riichi); self-kan ignores open threats.</summary>
    public static readonly SimPolicy Legacy = new(
        "Legacy",
        input => Turn(input, B.EvalOptions.Legacy),
        Pon,
        Chi,
        q => ToSimKan(B.CallPolicy.EvaluateSelfKan(
            q.Counts14, ToB(q.Melds), ToB(q.Context), q.OpponentRiichi, q.OwnRiichi, q.Seen, q.DrawnTile)));

    /// <summary>
    /// Fast open-hand opponent mimicking typical live FFXIV players: calls yakuhai, 0-dora kuitan
    /// (&lt;= 2 shanten), and flushes aggressively, rarely folds tenpai, and never kans.
    /// </summary>
    public static readonly SimPolicy FastCaller = new(
        "FastCaller",
        input => Turn(input, B.EvalOptions.Default with
        {
            SmartPushFold = false,
            SmartDama = false,
            OpenHandDefense = false,
            Sakigiri = false,
            ScoreAwareness = false,
        }),
        FastCallerPon,
        FastCallerChi,
        static _ => new SimKan(false, -1, false));

    private static readonly B.EvalOptions AggroOptions = B.EvalOptions.Default with
    {
        SmartDama = false,
        ScoreAwareness = false,
        OpenHandDefense = false,
        Sakigiri = false,
    };

    /// <summary>
    /// Riichi-happy pusher: no dama, no score awareness, no open-hand defense, no sakigiri, and it ignores
    /// every threat once its best shanten after a discard is 1 or better.
    /// </summary>
    public static readonly SimPolicy AggroRiichi = new(
        "AggroRiichi",
        input =>
        {
            B.TurnInput b = ToB(input) with { Options = AggroOptions };
            if (BestShantenAfterDiscard(input.Counts14, input.Melds.Count) <= 1)
                b = b with { Threats = Array.Empty<B.ThreatInfo>() };
            return ToSimTurn(B.TurnPolicy.Decide(b));
        },
        Pon,
        Chi,
        Kan);

    private static SimTurn Turn(TurnInput input, B.EvalOptions options)
        => ToSimTurn(B.TurnPolicy.Decide(ToB(input) with { Options = options }));

    private static SimCall Pon(CallQuery q)
    {
        B.PonSuggestion s = B.CallPolicy.EvaluatePon(q.Counts13, ToB(q.Melds), q.Tile, ToB(q.Context), q.OpponentRiichi, q.Seen);
        return new SimCall(s.Take, -1, -1, s.BestDiscard);
    }

    private static SimCall Chi(CallQuery q)
    {
        B.ChiSuggestion s = B.CallPolicy.EvaluateChi(q.Counts13, ToB(q.Melds), q.Tile, ToB(q.Context), q.OpponentRiichi, q.Seen);
        return new SimCall(s.Take, s.ConsumeA, s.ConsumeB, s.BestDiscard);
    }

    private static SimKan Kan(KanQuery q)
        => ToSimKan(B.CallPolicy.EvaluateSelfKan(
            q.Counts14, ToB(q.Melds), ToB(q.Context), q.OpponentRiichi, q.OwnRiichi, q.Seen, q.DrawnTile, q.AnyHardOpenThreat));

    private static int BestShantenAfterDiscard(int[] counts14, int meldCount)
    {
        var work = (int[])counts14.Clone();
        int best = int.MaxValue;
        for (int t = 0; t < B.Tiles.TypeCount; t++)
        {
            if (work[t] == 0)
                continue;
            work[t]--;
            best = Math.Min(best, B.ShantenCalculator.Calculate(work, meldCount));
            work[t]++;
        }

        return best;
    }

    // ---- Result converters -------------------------------------------------------------------------

    private static SimTurn ToSimTurn(B.TurnDecision d)
    {
        int[] fallbacks = d.Alternatives is { } alts ? alts.Select(static o => o.Scored.Option.Tile).ToArray() : [];
        return new SimTurn(d.Discard, d.DeclareRiichi, fallbacks);
    }

    private static SimKan ToSimKan(B.KanSuggestion s) => new(s.Take, s.Tile, s.IsAnkan);

    // ---- Input converters (live -> baseline), field by field ---------------------------------------

    /// <summary>Convert a live <see cref="TurnInput"/>. <c>Options</c> is left at the baseline default; callers set it.</summary>
    internal static B.TurnInput ToB(TurnInput input) => new()
    {
        Counts14 = input.Counts14,
        Melds = ToB(input.Melds),
        Seen = input.Seen,
        Context = ToB(input.Context),
        Threats = input.Threats is { } threats ? threats.Select(ToB).ToArray() : null,
        ThreatRivers = input.ThreatRivers,
        OwnRiver = input.OwnRiver,
        RiichiAvailable = input.RiichiAvailable,
    };

    internal static B.EvalContext ToB(EvalContext c) => new()
    {
        SeatWind = c.SeatWind,
        RoundWind = c.RoundWind,
        Dealer = c.Dealer,
        Closed = c.Closed,
        Kuitan = c.Kuitan,
        RemainingDraws = c.RemainingDraws,
        DoraIndicators = c.DoraIndicators,
        AkaByType = c.AkaByType,
        MeldAka = c.MeldAka,
        CanRiichi = c.CanRiichi,
        OwnScore = c.OwnScore,
        AllScores = c.AllScores,
        RoundNumber = c.RoundNumber,
        IsQuickMatch = c.IsQuickMatch,
        Honba = c.Honba,
        RiichiSticks = c.RiichiSticks,
    };

    internal static B.ThreatInfo ToB(ThreatInfo t) => new()
    {
        River = t.River,
        PassThroughSafe = t.PassThroughSafe,
        IsRiichi = t.IsRiichi,
        IsDealer = t.IsDealer,
        SeatWind = t.SeatWind,
        OpenMeldCount = t.OpenMeldCount,
        MeldTiles = t.MeldTiles,
        RiichiDeclareTile = t.RiichiDeclareTile,
        RiichiTurn = t.RiichiTurn,
        IsIppatsuTurn = t.IsIppatsuTurn,
        VisibleDoraInMelds = t.VisibleDoraInMelds,
        AllMeldsTriplets = t.AllMeldsTriplets,
    };

    internal static B.Meld ToB(Meld m) => new(ToB(m.Kind), m.Tiles, m.IsOpen);

    internal static B.MeldKind ToB(MeldKind k) => k switch
    {
        MeldKind.Chii => B.MeldKind.Chii,
        MeldKind.Pon => B.MeldKind.Pon,
        MeldKind.Kan => B.MeldKind.Kan,
        _ => throw new ArgumentOutOfRangeException(nameof(k), k, null),
    };

    internal static B.Meld[] ToB(IReadOnlyList<Meld> melds)
    {
        var result = new B.Meld[melds.Count];
        for (int i = 0; i < melds.Count; i++)
            result[i] = ToB(melds[i]);
        return result;
    }

    // ---- FastCaller calls (port of the pre-Step-2 Policies.FastCallerPon/Chi, on the baseline engine) ----

    private static SimCall FastCallerPon(CallQuery q)
    {
        int[] counts13 = q.Counts13;
        B.Meld[] melds = ToB(q.Melds);
        int tile = q.Tile;
        B.EvalContext ctx = ToB(q.Context);
        bool oppRiichi = q.OpponentRiichi;
        int[] seen = q.Seen;

        B.PonSuggestion normal = B.CallPolicy.EvaluatePon(counts13, melds, tile, ctx, oppRiichi, seen);
        SimCall normalCall = new(normal.Take, -1, -1, normal.BestDiscard);
        if (normal.Take)
            return normalCall;
        if (oppRiichi || counts13[tile] < 2 || !ctx.Kuitan || !B.Tiles.IsNumber(tile) || B.Tiles.IsTerminal(tile))
            return normalCall;

        // Aggressive 0-dora kuitan pon at <= 2 shanten.
        foreach (B.Meld m in melds)
            foreach (int mt in m.Tiles)
                if (B.Tiles.IsTerminalOrHonor(mt))
                    return normalCall;

        int current = B.ShantenCalculator.Calculate(counts13, melds.Length);
        if (current > 2)
            return normalCall;

        var after = (int[])counts13.Clone();
        after[tile] -= 2;
        var newMelds = new List<B.Meld>(melds) { new(B.MeldKind.Pon, [tile, tile, tile]) };
        List<B.ScoredDiscard> ranked = B.DiscardEvaluator.Rank(after, newMelds, seen, ctx with { Closed = false });
        foreach (B.ScoredDiscard sd in ranked)
        {
            if (sd.Option.Shanten >= current || sd.Option.Tile == tile)
                continue;
            if (sd.Option.Shanten == 0 && sd.Value <= 0)
                continue;
            after[sd.Option.Tile]--;
            int offPlan = 0;
            for (int t = 0; t < B.Tiles.TypeCount; t++)
                if (B.Tiles.IsTerminalOrHonor(t))
                    offPlan += after[t];
            after[sd.Option.Tile]++;
            if (offPlan <= sd.Option.Shanten)
                return new SimCall(true, -1, -1, sd.Option.Tile);
        }

        return normalCall;
    }

    private static SimCall FastCallerChi(CallQuery q)
    {
        int[] counts13 = q.Counts13;
        B.Meld[] melds = ToB(q.Melds);
        int tile = q.Tile;
        B.EvalContext ctx = ToB(q.Context);
        bool oppRiichi = q.OpponentRiichi;
        int[] seen = q.Seen;

        B.ChiSuggestion normal = B.CallPolicy.EvaluateChi(counts13, melds, tile, ctx, oppRiichi, seen);
        SimCall normalCall = new(normal.Take, normal.ConsumeA, normal.ConsumeB, normal.BestDiscard);
        if (normal.Take)
            return normalCall;
        if (oppRiichi || !ctx.Kuitan || !B.Tiles.IsNumber(tile) || B.Tiles.IsTerminal(tile))
            return normalCall;

        foreach (B.Meld m in melds)
            foreach (int mt in m.Tiles)
                if (B.Tiles.IsTerminalOrHonor(mt))
                    return normalCall;

        int current = B.ShantenCalculator.Calculate(counts13, melds.Length);
        if (current > 2)
            return normalCall;

        int rank = B.Tiles.Rank(tile);
        var combos = new List<(int A, int B)>(3);
        if (rank >= 4 && counts13[tile - 2] > 0 && counts13[tile - 1] > 0)
            combos.Add((tile - 2, tile - 1));
        if (rank is >= 3 and <= 7 && counts13[tile - 1] > 0 && counts13[tile + 1] > 0)
            combos.Add((tile - 1, tile + 1));
        if (rank <= 6 && counts13[tile + 1] > 0 && counts13[tile + 2] > 0)
            combos.Add((tile + 1, tile + 2));

        foreach ((int a, int b) in combos)
        {
            var after = (int[])counts13.Clone();
            after[a]--;
            after[b]--;
            int[] meldTiles = [tile, a, b];
            Array.Sort(meldTiles);
            var newMelds = new List<B.Meld>(melds) { new(B.MeldKind.Chii, meldTiles) };
            List<B.ScoredDiscard> ranked = B.DiscardEvaluator.Rank(after, newMelds, seen, ctx with { Closed = false });
            int kuikaeOther = a == tile - 2 ? tile - 3 : a == tile + 1 ? tile + 3 : -1;
            foreach (B.ScoredDiscard sd in ranked)
            {
                if (sd.Option.Shanten >= current || sd.Option.Tile == tile || sd.Option.Tile == kuikaeOther)
                    continue;
                if (sd.Option.Shanten == 0 && sd.Value <= 0)
                    continue;
                after[sd.Option.Tile]--;
                int offPlan = 0;
                for (int t = 0; t < B.Tiles.TypeCount; t++)
                    if (B.Tiles.IsTerminalOrHonor(t))
                        offPlan += after[t];
                after[sd.Option.Tile]++;
                if (offPlan <= sd.Option.Shanten)
                    return new SimCall(true, a, b, sd.Option.Tile);
            }
        }

        return normalCall;
    }
}
