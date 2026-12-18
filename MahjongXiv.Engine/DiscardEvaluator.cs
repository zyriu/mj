namespace MahjongXiv.Engine;

/// <summary>Table context the value ranking needs beyond the tiles: winds, dealer, rules, dora, held aka, wall depth.</summary>
public sealed record EvalContext
{
    public int SeatWind { get; init; }
    public int RoundWind { get; init; }
    public bool Dealer { get; init; }
    public bool Closed { get; init; } = true;

    /// <summary>Whether open tanyao is enabled on this table.</summary>
    public bool Kuitan { get; init; } = true;

    /// <summary>Estimated draws remaining in the live wall (1..70).</summary>
    public int RemainingDraws { get; init; } = 35;

    public IReadOnlyList<int>? DoraIndicators { get; init; }

    /// <summary>Red-five copies held in concealed hand, per tile type (only the 5m/5p/5s entries can be non-zero).</summary>
    public IReadOnlyList<int>? AkaByType { get; init; }

    /// <summary>Red-five copies already locked inside called melds (never lost on discard).</summary>
    public int MeldAka { get; init; }

    /// <summary>Whether riichi can legally be declared on this turn (points and wall permitting).</summary>
    public bool CanRiichi { get; init; } = true;
}

/// <summary>Detailed scoring breakdown for a single winning tile of a tenpai hand.</summary>
public readonly record struct WaitDetail(
    int Tile,
    int Remaining,
    int RonPoints,
    int TsumoPoints,
    int DamaRonPoints,
    bool HasDamaYaku,
    bool IsYakuman,
    int TotalHan,
    int Fu);

/// <summary>Exact tenpai value analysis under both riichi (when closed) and dama.</summary>
public readonly record struct TenpaiSummary(
    long RiichiValue,
    long DamaValue,
    int LiveWinTiles,
    int DamaLiveWinTiles,
    int AvgPoints,
    int DamaAvgPoints,
    bool AnyDamaYakuman,
    IReadOnlyList<WaitDetail> Waits,
    int DamaTsumoAvgPoints = 0);

public readonly record struct ScoredDiscard(
    DiscardOption Option,
    long Value,
    int AvgWinPoints = 0,
    int LiveWinTiles = 0,
    TenpaiSummary? Tenpai = null);

/// <summary>
/// Tunable knobs of the discard and policy ranking, so the simulator can A/B a variant against the shipped policy.
/// </summary>
public sealed record EvalOptions
{
    public static readonly EvalOptions Default = new();

    public static readonly EvalOptions Legacy = new()
    {
        ShapeLookahead = false,
        TenpaiLookahead = false,
        SmartPushFold = false,
        SmartDama = false,
    };

    /// <summary>
    /// Above tenpai, weight each accepted draw by the acceptance it leads to (after the best follow-up
    /// discard) instead of counting every draw the same.
    /// </summary>
    public bool ShapeLookahead { get; init; } = true;

    /// <summary>The follow-up acceptance that counts as "average": a draw leading to this much scores like one plain ukeire tile.</summary>
    public int ShapeReference { get; init; } = 6;

    /// <summary>
    /// At 1-shanten, value each discard by Σ over accepted draws of live copies × the exact tenpai EV
    /// of the best follow-up discard.
    /// </summary>
    public bool TenpaiLookahead { get; init; } = true;

    /// <summary>Use expected win value vs deal-in loss for push/fold decisions against riichi threats.</summary>
    public bool SmartPushFold { get; init; } = true;

    /// <summary>Keep dama on high-value closed tenpai hands (yakuman, haneman+, narrow/late mangan) when EV-positive.</summary>
    public bool SmartDama { get; init; } = true;
}

/// <summary>
/// Ranks discards by shanten and expected value. At tenpai, computes exact fu/han EV across live waits
/// (blending ron and tsumo, and separately evaluating dama vs riichi for closed hands). At 1-shanten,
/// looks one draw ahead to exact tenpai EV (including red-five retention through the follow-up cut).
/// Further out, combines two-step shape acceptance with held dora, aka, and yakuhai pairs.
/// </summary>
public static class DiscardEvaluator
{
    private const int UkeireWeight = 16;
    private const int DoraWeight = 40;
    private const int YakuhaiPairWeight = 25;

    private const int Tile5m = 4;
    private const int Tile5p = 13;
    private const int Tile5s = 22;

    public static List<ScoredDiscard> Rank(
        ReadOnlySpan<int> counts14, IReadOnlyList<Meld>? melds, int[]? seen, EvalContext ctx, EvalOptions? opts = null)
    {
        melds ??= Array.Empty<Meld>();
        opts ??= EvalOptions.Default;
        List<DiscardOption> options = UkeireCalculator.BestDiscards(counts14, melds.Count, seen);
        int bestShanten = options.Count > 0 ? options[0].Shanten : 0;

        int baseAka5m = ctx.AkaByType is { Count: > Tile5m } ? ctx.AkaByType[Tile5m] : 0;
        int baseAka5p = ctx.AkaByType is { Count: > Tile5p } ? ctx.AkaByType[Tile5p] : 0;
        int baseAka5s = ctx.AkaByType is { Count: > Tile5s } ? ctx.AkaByType[Tile5s] : 0;

        var ranked = new List<ScoredDiscard>(options.Count);
        Span<int> hand13 = stackalloc int[Tiles.TypeCount];

        // First pass: check if any tenpai cut actually has positive win EV (yakuless open tenpai pivot check).
        bool anyLiveTenpai = false;
        var tenpaiCache = new Dictionary<int, TenpaiSummary>();

        if (bestShanten == 0)
        {
            foreach (DiscardOption option in options)
            {
                if (option.Shanten != 0)
                    break;

                counts14.CopyTo(hand13);
                hand13[option.Tile]--;
                (int a5m, int a5p, int a5s) = AkaAfterDiscard(counts14, option.Tile, baseAka5m, baseAka5p, baseAka5s);
                TenpaiSummary summary = AnalyzeTenpai(hand13, melds, option.Accepts, a5m + a5p + a5s + ctx.MeldAka, ctx);
                tenpaiCache[option.Tile] = summary;
                if (summary.RiichiValue > 0)
                    anyLiveTenpai = true;
            }
        }

        // If every 0-shanten cut is dead/yakuless and it's not exhaustive-draw scramble, allow 1-shanten pivots.
        bool allowYakulessPivot = bestShanten == 0 && !anyLiveTenpai && ctx.RemainingDraws > 8;

        foreach (DiscardOption option in options)
        {
            counts14.CopyTo(hand13);
            hand13[option.Tile]--;

            (int a5m, int a5p, int a5s) = AkaAfterDiscard(counts14, option.Tile, baseAka5m, baseAka5p, baseAka5s);
            int akaRemaining = a5m + a5p + a5s + ctx.MeldAka;

            if (option.Shanten == 0)
            {
                TenpaiSummary summary = tenpaiCache.TryGetValue(option.Tile, out TenpaiSummary cached)
                    ? cached
                    : AnalyzeTenpai(hand13, melds, option.Accepts, akaRemaining, ctx);
                ranked.Add(new ScoredDiscard(option, summary.RiichiValue, summary.AvgPoints, summary.LiveWinTiles, summary));
                continue;
            }

            bool runOneShantenEv = opts.TenpaiLookahead && option.Shanten == 1 && (bestShanten == 1 || allowYakulessPivot);
            bool runShape = opts.ShapeLookahead && option.Shanten >= 1 && option.Shanten == bestShanten;

            long acceptance = runShape
                ? ShapeAcceptance(hand13, melds.Count, option, seen, opts.ShapeReference)
                : option.UkeireCount * (long)UkeireWeight;

            long value = ProgressValue(hand13, acceptance, akaRemaining, ctx);
            int avgPts = 0;

            if (runOneShantenEv)
            {
                (long evTotal, int estAvgPts) = OneShantenValue(hand13, melds, option, seen, a5m, a5p, a5s, ctx);
                value += evTotal;
                avgPts = estAvgPts;
            }

            ranked.Add(new ScoredDiscard(option, value, avgPts, option.UkeireCount));
        }

        ranked.Sort((a, b) =>
        {
            int effA = allowYakulessPivot && a.Option.Shanten == 0 && a.Value == 0 ? 2 : a.Option.Shanten;
            int effB = allowYakulessPivot && b.Option.Shanten == 0 && b.Value == 0 ? 2 : b.Option.Shanten;
            return effA != effB ? effA - effB : b.Value.CompareTo(a.Value);
        });

        return ranked;
    }

    /// <summary>
    /// Full tenpai analysis for a 13-tile hand: exact ron/tsumo EV per live winning tile under
    /// riichi (when <paramref name="assumeRiichi"/> is true and hand is closed) and dama.
    /// </summary>
    public static TenpaiSummary AnalyzeTenpai(
        ReadOnlySpan<int> hand13,
        IReadOnlyList<Meld> melds,
        IReadOnlyList<AcceptTile> accepts,
        int akaRemaining,
        EvalContext ctx,
        bool? assumeRiichi = null)
    {
        bool useRiichi = assumeRiichi ?? (ctx.Closed && ctx.CanRiichi);
        Span<int> hand14 = stackalloc int[Tiles.TypeCount];
        var waits = new List<WaitDetail>(accepts.Count);

        long riichiValue = 0;
        long damaValue = 0;
        long damaTsumoValue = 0;
        int liveWinTiles = 0;
        int damaLiveWinTiles = 0;
        int damaTsumoLiveTiles = 0;
        bool anyDamaYakuman = false;

        foreach (AcceptTile accept in accepts)
        {
            hand13.CopyTo(hand14);
            hand14[accept.Tile]++;

            var baseCtx = new WinContext
            {
                WinTile = accept.Tile,
                Tsumo = false,
                Riichi = useRiichi && ctx.Closed,
                SeatWind = ctx.SeatWind,
                RoundWind = ctx.RoundWind,
                Kuitan = ctx.Kuitan,
                AkaCount = akaRemaining,
                DoraIndicators = ctx.DoraIndicators,
            };

            WinResult? ronResult = YakuCalculator.Evaluate(hand14, melds, baseCtx);
            WinResult? tsumoResult = YakuCalculator.Evaluate(hand14, melds, baseCtx with { Tsumo = true });

            int ronPts = ronResult is { HasYaku: true } ? DomanScoring.Points(ronResult, ctx.Dealer, tsumo: false) : 0;
            int tsumoPts = tsumoResult is { HasYaku: true } ? DomanScoring.Points(tsumoResult, ctx.Dealer, tsumo: true) : 0;

            int blendedPts;
            if (ronPts > 0 && tsumoPts > 0)
                blendedPts = (ronPts * 65 + tsumoPts * 35) / 100;
            else if (ronPts > 0)
                blendedPts = ronPts;
            else if (tsumoPts > 0)
                // Tsumo-only (e.g., closed without riichi, or open hand needing a tsumo-only yaku): ~35% win share.
                blendedPts = tsumoPts * 35 / 100;
            else
                blendedPts = 0;

            int damaRonPts = ronPts;
            int damaTsumoPts = tsumoPts;
            bool hasDamaYaku = ronPts > 0;
            bool isYakuman = ronResult?.IsYakuman == true || tsumoResult?.IsYakuman == true;

            if (ctx.Closed && baseCtx.Riichi)
            {
                WinResult? damaRon = YakuCalculator.Evaluate(hand14, melds, baseCtx with { Riichi = false, Tsumo = false });
                WinResult? damaTsumo = YakuCalculator.Evaluate(hand14, melds, baseCtx with { Riichi = false, Tsumo = true });
                damaRonPts = damaRon is { HasYaku: true } ? DomanScoring.Points(damaRon, ctx.Dealer, tsumo: false) : 0;
                damaTsumoPts = damaTsumo is { HasYaku: true } ? DomanScoring.Points(damaTsumo, ctx.Dealer, tsumo: true) : 0;
                hasDamaYaku = damaRon is { HasYaku: true };
                if (damaRon?.IsYakuman == true)
                    anyDamaYakuman = true;
            }
            else if (ctx.Closed && ronResult?.IsYakuman == true)
            {
                anyDamaYakuman = true;
            }

            WinResult? display = ronResult is { HasYaku: true } ? ronResult : tsumoResult;
            waits.Add(new WaitDetail(
                accept.Tile,
                accept.Remaining,
                ronPts,
                tsumoPts,
                damaRonPts,
                hasDamaYaku,
                isYakuman,
                display?.TotalHan ?? 0,
                display?.Fu ?? DomanScoring.DefaultFu));

            if (blendedPts > 0)
            {
                riichiValue += accept.Remaining * (long)blendedPts;
                liveWinTiles += accept.Remaining;
            }

            if (hasDamaYaku && damaRonPts > 0)
            {
                damaValue += accept.Remaining * (long)damaRonPts;
                damaLiveWinTiles += accept.Remaining;
            }

            if (damaTsumoPts > 0)
            {
                damaTsumoValue += accept.Remaining * (long)damaTsumoPts;
                damaTsumoLiveTiles += accept.Remaining;
            }
        }

        int avgPoints = liveWinTiles > 0 ? (int)(riichiValue / liveWinTiles) : 0;
        int damaAvgPoints = damaLiveWinTiles > 0 ? (int)(damaValue / damaLiveWinTiles) : 0;
        int damaTsumoAvgPoints = damaTsumoLiveTiles > 0 ? (int)(damaTsumoValue / damaTsumoLiveTiles) : 0;

        return new TenpaiSummary(
            riichiValue,
            damaValue,
            liveWinTiles,
            damaLiveWinTiles,
            avgPoints,
            damaAvgPoints,
            anyDamaYakuman,
            waits,
            damaTsumoAvgPoints);
    }

    /// <summary>Fast tenpai EV helper used inside the 1-shanten lookahead inner loop (no WaitDetail allocations).</summary>
    private static (long Value, int AvgPoints) FastTenpaiValue(
        ReadOnlySpan<int> hand13, IReadOnlyList<Meld> melds, IReadOnlyList<AcceptTile> accepts, int akaRemaining, EvalContext ctx)
    {
        Span<int> hand14 = stackalloc int[Tiles.TypeCount];
        long value = 0;
        int liveTiles = 0;

        foreach (AcceptTile accept in accepts)
        {
            hand13.CopyTo(hand14);
            hand14[accept.Tile]++;

            var winCtx = new WinContext
            {
                WinTile = accept.Tile,
                Tsumo = false,
                Riichi = ctx.Closed && ctx.CanRiichi,
                SeatWind = ctx.SeatWind,
                RoundWind = ctx.RoundWind,
                Kuitan = ctx.Kuitan,
                AkaCount = akaRemaining,
                DoraIndicators = ctx.DoraIndicators,
            };

            WinResult? result = YakuCalculator.Evaluate(hand14, melds, winCtx);
            int pts;
            if (result is { HasYaku: true })
            {
                pts = DomanScoring.Points(result, ctx.Dealer, tsumo: false);
            }
            else if (ctx.Closed && !winCtx.Riichi)
            {
                WinResult? tsumo = YakuCalculator.Evaluate(hand14, melds, winCtx with { Tsumo = true });
                if (tsumo is not { HasYaku: true })
                    continue;
                pts = DomanScoring.Points(tsumo, ctx.Dealer, tsumo: true) * 35 / 100;
            }
            else
            {
                continue;
            }

            value += accept.Remaining * (long)pts;
            liveTiles += accept.Remaining;
        }

        return (value, liveTiles > 0 ? (int)(value / liveTiles) : 0);
    }

    /// <summary>
    /// Two-step acceptance on the <see cref="UkeireWeight"/> scale: Σ over accepted draws of live copies ×
    /// the acceptance left after the best follow-up discard, normalized by <paramref name="reference"/>.
    /// </summary>
    private static long ShapeAcceptance(ReadOnlySpan<int> hand13, int meldCount, in DiscardOption option, int[]? seen, int reference)
    {
        Span<int> hand14 = stackalloc int[Tiles.TypeCount];
        long total = 0;

        foreach (AcceptTile accept in option.Accepts)
        {
            hand13.CopyTo(hand14);
            hand14[accept.Tile]++;
            int next = UkeireCalculator.BestFollowUpCount(hand14, meldCount, option.Shanten - 1, seen, accept.Tile);
            total += accept.Remaining * (long)next;
        }

        return total * UkeireWeight / Math.Max(1, reference);
    }

    /// <summary>Σ over accepted draws: live copies × best tenpai EV one follow-up discard reaches (tracking red fives).</summary>
    private static (long TotalEv, int WeightedAvgPoints) OneShantenValue(
        ReadOnlySpan<int> hand13,
        IReadOnlyList<Meld> melds,
        in DiscardOption option,
        int[]? seen,
        int aka5m,
        int aka5p,
        int aka5s,
        EvalContext ctx)
    {
        Span<int> hand = stackalloc int[Tiles.TypeCount];
        int[]? seenAfter = seen is null ? null : (int[])seen.Clone();
        long total = 0;
        long weightedPts = 0;
        int totalAcceptCopies = 0;

        foreach (AcceptTile accept in option.Accepts)
        {
            hand13.CopyTo(hand);
            hand[accept.Tile]++;
            if (seenAfter is not null)
                seenAfter[accept.Tile]++;

            long best = 0;
            int bestAvg = 0;

            for (int d = 0; d < Tiles.TypeCount; d++)
            {
                if (hand[d] == 0)
                    continue;

                (int f5m, int f5p, int f5s) = AkaAfterDiscard(hand, d, aka5m, aka5p, aka5s);
                hand[d]--;
                if (ShantenCalculator.Calculate(hand, melds.Count) == 0)
                {
                    Acceptance waits = UkeireCalculator.Accept(hand, melds.Count, seenAfter);
                    (long ev, int avg) = FastTenpaiValue(hand, melds, waits.Tiles, f5m + f5p + f5s + ctx.MeldAka, ctx);
                    if (ev > best)
                    {
                        best = ev;
                        bestAvg = avg;
                    }
                }
                hand[d]++;
            }

            if (seenAfter is not null)
                seenAfter[accept.Tile]--;

            total += accept.Remaining * best;
            if (bestAvg > 0)
            {
                weightedPts += accept.Remaining * (long)bestAvg;
                totalAcceptCopies += accept.Remaining;
            }
        }

        int avgTenpaiPts = totalAcceptCopies > 0 ? (int)(weightedPts / totalAcceptCopies) : 0;
        return (total, avgTenpaiPts);
    }

    /// <summary>Acceptance plus what the kept tiles are worth: dora, aka, and yakuhai pairs.</summary>
    private static long ProgressValue(ReadOnlySpan<int> hand13, long acceptance, int akaRemaining, EvalContext ctx)
    {
        long held = akaRemaining;

        if (ctx.DoraIndicators is { } indicators)
            foreach (int indicator in indicators)
                held += hand13[YakuCalculator.DoraFromIndicator(indicator)];

        long pairs = 0;
        for (int t = 31; t <= 33; t++)
            if (hand13[t] >= 2)
                pairs++;
        if (ctx.SeatWind is >= 0 and <= 3 && hand13[27 + ctx.SeatWind] >= 2)
            pairs++;
        if (ctx.RoundWind is >= 0 and <= 3 && hand13[27 + ctx.RoundWind] >= 2)
            pairs++;

        return acceptance + held * DoraWeight + pairs * YakuhaiPairWeight;
    }

    /// <summary>
    /// Red fives surviving a discard. Plain copies are cut before red fives, so a red five only
    /// leaves when every remaining copy of that five is red.
    /// </summary>
    private static (int Aka5m, int Aka5p, int Aka5s) AkaAfterDiscard(
        ReadOnlySpan<int> counts, int discard, int aka5m, int aka5p, int aka5s)
    {
        switch (discard)
        {
            case Tile5m when aka5m > 0 && counts[Tile5m] - aka5m < 1:
                return (aka5m - 1, aka5p, aka5s);
            case Tile5p when aka5p > 0 && counts[Tile5p] - aka5p < 1:
                return (aka5m, aka5p - 1, aka5s);
            case Tile5s when aka5s > 0 && counts[Tile5s] - aka5s < 1:
                return (aka5m, aka5p, aka5s - 1);
            default:
                return (aka5m, aka5p, aka5s);
        }
    }
}
