namespace MahjongXiv.Engine;

/// <summary>Table context the value ranking needs beyond the tiles: winds, dealer, rules, dora, held aka, wall depth, and match scores.</summary>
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

    /// <summary>Local player's current point stack.</summary>
    public int OwnScore { get; init; } = 25000;

    /// <summary>All four players' current scores (index 0 = self, or any order containing OwnScore), if available.</summary>
    public IReadOnlyList<int>? AllScores { get; init; }

    /// <summary>Seat winds (0-3) of the players in AllScores, index-aligned (index 0 = self). Null when unknown.</summary>
    public IReadOnlyList<int>? AllSeatWinds { get; init; }

    /// <summary>Zero-based dealership index in the match (0..3 = East 1..4, 4..7 = South 1..4), or -1 if unknown.</summary>
    public int RoundNumber { get; init; } = -1;

    /// <summary>True for East-only quick matches (4 dealerships); false for full hanchan (8 dealerships).</summary>
    public bool IsQuickMatch { get; init; }

    /// <summary>Current honba counter (+300 pts per win).</summary>
    public int Honba { get; init; }

    /// <summary>Unclaimed 1,000-point riichi sticks currently on the table.</summary>
    public int RiichiSticks { get; init; }

    /// <summary>True during the final dealership of the match (East 4 on quick, South 4 on hanchan).</summary>
    public bool IsAllLast => RoundNumber >= 0 && (IsQuickMatch ? RoundNumber >= 3 : RoundNumber >= 7);

    /// <summary>True in the second half of the match where placement preservation starts dominating raw points.</summary>
    public bool IsLateMatch => RoundNumber >= 0 && (IsQuickMatch ? RoundNumber >= 2 : RoundNumber >= 5);

    /// <summary>Current placement (1 = first .. 4 = last), or 0 when scores are unavailable.</summary>
    public int Placement()
    {
        if (AllScores is not { Count: 4 })
            return 0;

        int better = 0;
        for (int i = 1; i < 4; i++)
            if (AllScores[i] > OwnScore)
                better++;
        return better + 1;
    }

    /// <summary>Point margin over the highest opponent (positive when in 1st place; negative when trailing 1st).</summary>
    public int MarginToLeader()
    {
        if (AllScores is not { Count: 4 })
            return 0;

        int maxOpp = int.MinValue;
        for (int i = 1; i < 4; i++)
            if (AllScores[i] > maxOpp)
                maxOpp = AllScores[i];
        return OwnScore - maxOpp;
    }

    /// <summary>Points needed to overtake the next seat above us (0 if already 1st or unknown).</summary>
    public int GapToNextRankAbove()
    {
        if (AllScores is not { Count: 4 })
            return 0;

        int minAbove = int.MaxValue;
        for (int i = 1; i < 4; i++)
            if (AllScores[i] > OwnScore && AllScores[i] < minAbove)
                minAbove = AllScores[i];
        return minAbove == int.MaxValue ? 0 : minAbove - OwnScore;
    }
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
        OpenHandDefense = false,
        ShantenBack = false,
        Sakigiri = false,
        ScoreAwareness = false,
        PlacementEv = false,
        PlacementRiichi = false,
        OneShantenPushEv = false,
        CallToitoi = false,
        CallLoose = false,
        CallKeiten = false,
        CallThreatAware = false,
        CallPlacement = false,
        WaitQuality = false,
        OpenCallability = false,
        CommonSafe = false,
        DangerRefine = false,
        DamaAwareness = false,
        ChiitoiRegularTiebreak = false,
    };

    /// <summary>
    /// Above tenpai, weight each accepted draw by the acceptance it leads to (after the best follow-up
    /// discard) instead of counting every draw the same.
    /// </summary>
    public bool ShapeLookahead { get; init; } = true;

    /// <summary>Follow-up acceptance reference at 1-shanten -> tenpai (higher shanten scales automatically).</summary>
    public int ShapeReference { get; init; } = 6;

    /// <summary>
    /// At 1-shanten, value each discard by Σ over accepted draws of live copies × expected tenpai EV
    /// of the best follow-up discard.
    /// </summary>
    public bool TenpaiLookahead { get; init; } = true;

    /// <summary>Use expected win value vs deal-in loss for push/fold decisions against threats.</summary>
    public bool SmartPushFold { get; init; } = true;

    /// <summary>Keep dama on high-value or narrow/late/lead-protecting closed tenpai hands when EV-positive.</summary>
    public bool SmartDama { get; init; } = true;

    /// <summary>Respect non-riichi open-hand (furo) threats in push/fold and discard danger scoring.</summary>
    public bool OpenHandDefense { get; init; } = true;

    /// <summary>Allow staying 1-shanten over a dead/furiten/1-tile tenpai, and escape slow chiitoi traps.</summary>
    public bool ShantenBack { get; init; } = true;

    /// <summary>Lightly prefer keeping safe tiles and cutting isolated dangerous middle tiles when far from tenpai late.</summary>
    public bool Sakigiri { get; init; } = true;

    /// <summary>Adjust push/fold, riichi/dama, and calling based on match score, placement, and All-Last state.</summary>
    public bool ScoreAwareness { get; init; } = true;

    /// <summary>Evaluate tenpai push/fold (and dama vs chasing riichi) under a hard threat by expected placement utility instead of raw points. On by default since the re-gate after Step 6.</summary>
    public bool PlacementEv { get; init; } = true;

    /// <summary>Decide uncontested late-match riichi vs dama by expected placement utility. Rejected by its gate; kept off.</summary>
    public bool PlacementRiichi { get; init; }

    /// <summary>At 1-shanten against a hard threat, push or fold by expected placement utility instead of a fixed point cutoff.</summary>
    public bool OneShantenPushEv { get; init; } = true;

    /// <summary>Allow a pon toward toitoi when no other open-yaku route applies (no chi melds, toitoi distance at most 1, some value).</summary>
    public bool CallToitoi { get; init; }

    /// <summary>Looser speed thresholds for yakuhai calls and kuitan dora requirements.</summary>
    public bool CallLoose { get; init; }

    /// <summary>Call for tenpai near the exhaustive draw (keiten), even without a yaku and against a riichi when a safe cut exists. On by default since its Step 7 gate.</summary>
    public bool CallKeiten { get; init; } = true;

    /// <summary>Allow high-value tenpai calls with a genbutsu cut into a riichi, and decline calls whose follow-up cut is dangerous against a hard open threat.</summary>
    public bool CallThreatAware { get; init; }

    /// <summary>Placement-aware calling: speed up a late-match lead and skip all-last calls whose win would not improve placement.</summary>
    public bool CallPlacement { get; init; }

    /// <summary>
    /// At tenpai (not furiten), weight each winning tile's ron share by how readily opponents discard it
    /// (<see cref="DiscardEvaluator.WaitRonFactor"/>) before computing the win probability. Prior-based;
    /// on by default since its Step 8 gate.
    /// </summary>
    public bool WaitQuality { get; init; } = true;

    /// <summary>
    /// In an open hand above tenpai, count accepted tiles we could also pon (×2.0) or chi (×1.3) as arriving faster.
    /// Rejected by its Step 8 gate (and both retunes); kept off.
    /// </summary>
    public bool OpenCallability { get; init; }

    /// <summary>
    /// When folding, among equally safe tiles prefer the one that is also safe (in their river, or all copies
    /// visible) against more of the other opponents, including those who have not declared anything.
    /// Rejected by its Step 9 gate (and one retune); kept off.
    /// </summary>
    public bool CommonSafe { get; init; }

    /// <summary>
    /// Riichi danger-model refinements: one-chance for inner ranks 3–7 (×0.80) and extra loss (×1.25) for a
    /// double wind discarded into the riichi player whose seat wind equals the round wind.
    /// Rejected by its Step 9 gate (and one retune); kept off.
    /// </summary>
    /// <summary>
    /// Seven-pairs-only hands at 2+ shanten: break ties by the regular hand each cut keeps. Gate (weight 1 per
    /// regular tile): zq +2.85, zf +1.62, zc +1.74 ACCEPT. The first weight (4 per tile) was rejected at zq -2.45.
    /// </summary>
    public bool ChiitoiRegularTiebreak { get; init; } = true;

    /// <summary>Open-hand threats: raise the estimated loss when the melds already show two or more han. Awaiting its gate.</summary>
    public bool OpenThreatYaku { get; init; }

    /// <summary>Soft open threats: a 2+ shanten hand takes the safer same-shanten cut from a lower expected loss. Awaiting its gate.</summary>
    public bool SoftThreatWeave { get; init; }

    public bool DangerRefine { get; init; }

    /// <summary>
    /// Late in an undeclared hand (≤ 12 draws; spec 20, narrowed by its gate retune) with a hopeless hand
    /// (best shanten ≥ 2), cut by generic danger against all opponents instead of by value, so middle tiles and
    /// dora are not fed to silent tenpai. Prior-based; on by default since its Step 9 gate.
    /// </summary>
    public bool DamaAwareness { get; init; } = true;
}

/// <summary>
/// Ranks discards by shanten and expected value. At tenpai, computes exact fu/han EV across live waits
/// (including expected ura-dora/ippatsu for closed riichi and concave win-rate scaling). At 1-shanten,
/// looks one draw ahead to exact tenpai EV (tracking red fives and avoiding furiten). Further out,
/// combines shanten-normalized two-step shape acceptance with held dora, aka, yakuhai pairs, flush/tanyao
/// potential, and late-game safe-tile retention (sakigiri).
/// </summary>
public static class DiscardEvaluator
{
    private const int UkeireWeight = 12;
    private const int DoraWeight = 40;
    private const int YakuhaiPairWeight = 28;

    private const int Tile5m = 4;
    private const int Tile5p = 13;
    private const int Tile5s = 22;

    /// <summary>Live tiles that lower the regular (four sets and a pair) shanten of a closed 13-tile hand.</summary>
    private static int RegularUkeire(Span<int> hand13, int regularShanten, int[]? seen)
    {
        int total = 0;
        for (int t = 0; t < Tiles.TypeCount; t++)
        {
            int live = 4 - (seen is not null ? seen[t] : hand13[t]);
            if (live <= 0)
                continue;

            hand13[t]++;
            if (ShantenCalculator.Regular(hand13, 0) < regularShanten)
                total += live;
            hand13[t]--;
        }

        return total;
    }

    public static List<ScoredDiscard> Rank(
        ReadOnlySpan<int> counts14,
        IReadOnlyList<Meld>? melds,
        int[]? seen,
        EvalContext ctx,
        EvalOptions? opts = null,
        IReadOnlyList<int>? ownRiver = null)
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

        // First pass: evaluate all 0-shanten cuts so we know if every tenpai is dead/yakuless or weak.
        bool anyLiveTenpai = false;
        long bestTenpaiEv = 0;
        int bestTenpaiLive = 0;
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
                bool furiten = ownRiver is not null && TurnPolicy.IsHand13Furiten(hand13, melds.Count, ownRiver, extraRiverTile: option.Tile);
                TenpaiSummary summary = AnalyzeTenpai(hand13, melds, option.Accepts, a5m + a5p + a5s + ctx.MeldAka, ctx, isFuriten: furiten, ownRiver: ownRiver, opts: opts);
                tenpaiCache[option.Tile] = summary;

                if (summary.RiichiValue > 0)
                {
                    anyLiveTenpai = true;
                    if (summary.RiichiValue > bestTenpaiEv)
                    {
                        bestTenpaiEv = summary.RiichiValue;
                        bestTenpaiLive = summary.LiveWinTiles;
                    }
                }
            }
        }

        // Allow pivoting back to 1-shanten only when every 0-shanten cut is dead/yakuless, or early/mid-game
        // when the ONLY tenpai has <= 1 live winning tile (virtually dead wait).
        bool allowYakulessPivot = bestShanten == 0 && !anyLiveTenpai && ctx.RemainingDraws > 8;
        bool weakTenpaiPivot = opts.ShantenBack
            && bestShanten == 0
            && anyLiveTenpai
            && ctx.RemainingDraws >= 28
            && bestTenpaiLive <= 1;

        // Detect chiitoi 1-shanten trap early: if every 1-shanten cut is ONLY 1-shanten via SevenPairs
        // while a very wide regular 2-shanten (>= 26 live tiles) exists, compare 2-shanten options.
        bool chiitoiTrap = false;
        if (opts.ShantenBack && bestShanten == 1 && melds.Count == 0 && ctx.RemainingDraws >= 32)
        {
            bool anyRegularOne = false;
            int maxTwoUkeire = 0;
            foreach (DiscardOption opt in options)
            {
                if (opt.Shanten == 1)
                {
                    counts14.CopyTo(hand13);
                    hand13[opt.Tile]--;
                    if (ShantenCalculator.Regular(hand13, 0) <= 1)
                        anyRegularOne = true;
                }
                else if (opt.Shanten == 2 && opt.UkeireCount > maxTwoUkeire)
                {
                    maxTwoUkeire = opt.UkeireCount;
                }
            }

            chiitoiTrap = !anyRegularOne && maxTwoUkeire >= 26;
        }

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
                    : AnalyzeTenpai(hand13, melds, option.Accepts, akaRemaining, ctx, ownRiver: ownRiver, opts: opts);
                ranked.Add(new ScoredDiscard(option, summary.RiichiValue, summary.AvgPoints, summary.LiveWinTiles, summary));
                continue;
            }

            bool runOneShantenEv = opts.TenpaiLookahead
                && option.Shanten == 1
                && (bestShanten == 1 || allowYakulessPivot || weakTenpaiPivot);
            bool runShape = opts.ShapeLookahead
                && option.Shanten >= 1
                && (option.Shanten == bestShanten || (chiitoiTrap && option.Shanten == 2));

            int shapeRef = ShantenShapeReference(option.Shanten, opts.ShapeReference);
            long acceptance = runShape
                ? ShapeAcceptance(hand13, melds.Count, option, seen, shapeRef, ctx, opts)
                : opts.OpenCallability && !ctx.Closed
                    ? (long)Math.Round(CallableUkeire(hand13, option, ctx, opts) * UkeireWeight)
                    : option.UkeireCount * (long)UkeireWeight;

            // A hand whose lowest shanten exists only as seven pairs treats every loose tile alike. Credit what
            // the cut leaves of the regular hand one step behind, so it sheds an isolated tile before a run shape.
            if (opts.ChiitoiRegularTiebreak && melds.Count == 0 && option.Shanten >= 2 && option.Shanten == bestShanten)
            {
                int regular = ShantenCalculator.Regular(hand13, 0);
                if (regular == option.Shanten + 1)
                    acceptance += RegularUkeire(hand13, regular, seen);
            }

            long value = ProgressValue(hand13, melds, option.Tile, option.Shanten, acceptance, akaRemaining, seen, ctx, opts);
            int avgPts = 0;

            if (runOneShantenEv)
            {
                (long evTotal, int estAvgPts) = OneShantenValue(hand13, melds, option, seen, a5m, a5p, a5s, ctx, ownRiver, opts);
                value += evTotal;
                avgPts = estAvgPts;
            }

            ranked.Add(new ScoredDiscard(option, value, avgPts, option.UkeireCount));
        }

        bool promoteOneShanten = false;
        if (weakTenpaiPivot)
        {
            foreach (ScoredDiscard sd in ranked)
            {
                if (sd.Option.Shanten == 1 && sd.Option.UkeireCount >= 18 && sd.AvgWinPoints > 0)
                {
                    promoteOneShanten = true;
                    break;
                }
            }
        }

        ranked.Sort((a, b) =>
        {
            int effA = EffectiveShantenRank(a, allowYakulessPivot, promoteOneShanten, chiitoiTrap);
            int effB = EffectiveShantenRank(b, allowYakulessPivot, promoteOneShanten, chiitoiTrap);
            return effA != effB ? effA - effB : b.Value.CompareTo(a.Value);
        });

        return ranked;
    }

    private static int EffectiveShantenRank(ScoredDiscard sd, bool allowYakulessPivot, bool promoteOneShanten, bool chiitoiTrap)
    {
        if (allowYakulessPivot && sd.Option.Shanten == 0 && sd.Value == 0)
            return 2;
        if (promoteOneShanten && sd.Option.Shanten == 0 && sd.LiveWinTiles <= 1)
            return 2;
        if (chiitoiTrap && sd.Option.Shanten == 2 && sd.Option.UkeireCount >= 26)
            return 1;
        return sd.Option.Shanten;
    }

    private static int ShantenShapeReference(int shanten, int baseRef) => shanten switch
    {
        <= 1 => Math.Max(1, baseRef),
        2 => Math.Max(1, baseRef * 3),       // 1-shanten follow-up ukeire averages ~18
        3 => Math.Max(1, baseRef * 5),       // 2-shanten follow-up ukeire averages ~30
        _ => Math.Max(1, baseRef * 7),       // 3+-shanten follow-up ukeire averages ~42
    };

    /// <summary>
    /// Full tenpai analysis for a 13-tile hand: exact ron/tsumo EV per live winning tile under
    /// riichi (including expected ura-dora/ippatsu when closed) and dama, using concave win-rate scaling.
    /// </summary>
    public static TenpaiSummary AnalyzeTenpai(
        ReadOnlySpan<int> hand13,
        IReadOnlyList<Meld> melds,
        IReadOnlyList<AcceptTile> accepts,
        int akaRemaining,
        EvalContext ctx,
        bool? assumeRiichi = null,
        bool isFuriten = false,
        IReadOnlyList<int>? ownRiver = null,
        EvalOptions? opts = null)
    {
        bool useRiichi = assumeRiichi ?? (ctx.Closed && ctx.CanRiichi);
        bool waitQuality = opts?.WaitQuality == true && !isFuriten;
        double effectiveLive = 0;
        double damaEffectiveLive = 0;
        Span<int> hand14 = stackalloc int[Tiles.TypeCount];
        var waits = new List<WaitDetail>(accepts.Count);

        long riichiRawSum = 0;
        long damaRawSum = 0;
        long damaTsumoSum = 0;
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

            int ronPts = ronResult is { HasYaku: true }
                ? (baseCtx.Riichi ? ExpectedRiichiPoints(ronResult, ctx.Dealer, tsumo: false) : DomanScoring.Points(ronResult, ctx.Dealer, tsumo: false))
                : 0;
            int tsumoPts = tsumoResult is { HasYaku: true }
                ? (baseCtx.Riichi ? ExpectedRiichiPoints(tsumoResult, ctx.Dealer, tsumo: true) : DomanScoring.Points(tsumoResult, ctx.Dealer, tsumo: true))
                : 0;

            int displayRonPts = ronResult is { HasYaku: true } ? DomanScoring.Points(ronResult, ctx.Dealer, tsumo: false) : 0;
            int displayTsumoPts = tsumoResult is { HasYaku: true } ? DomanScoring.Points(tsumoResult, ctx.Dealer, tsumo: true) : 0;

            int blendedPts;
            if (isFuriten)
                blendedPts = tsumoPts > 0 ? tsumoPts * 38 / 100 : 0;
            else if (ronPts > 0 && tsumoPts > 0)
                blendedPts = (ronPts * 58 + tsumoPts * 42) / 100;
            else if (ronPts > 0)
                blendedPts = ronPts;
            else if (tsumoPts > 0)
                blendedPts = tsumoPts * 38 / 100;
            else
                blendedPts = 0;

            int damaRonPts = displayRonPts;
            int damaTsumoPts = displayTsumoPts;
            bool hasDamaYaku = displayRonPts > 0;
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
                displayRonPts,
                displayTsumoPts,
                damaRonPts,
                hasDamaYaku,
                isYakuman,
                display?.TotalHan ?? 0,
                display?.Fu ?? DomanScoring.DefaultFu));

            if (blendedPts > 0)
            {
                riichiRawSum += accept.Remaining * (long)blendedPts;
                liveWinTiles += accept.Remaining;
                if (waitQuality)
                    effectiveLive += accept.Remaining * (ronPts > 0 ? WaitWeight(accept.Tile, ownRiver, ctx) : 1.0);
            }

            if (hasDamaYaku && damaRonPts > 0)
            {
                damaRawSum += accept.Remaining * (long)damaRonPts;
                damaLiveWinTiles += accept.Remaining;
                if (waitQuality)
                    damaEffectiveLive += accept.Remaining * WaitWeight(accept.Tile, ownRiver, ctx);
            }

            if (damaTsumoPts > 0)
            {
                damaTsumoSum += accept.Remaining * (long)damaTsumoPts;
                damaTsumoLiveTiles += accept.Remaining;
            }
        }

        int avgPoints = liveWinTiles > 0 ? (int)(riichiRawSum / liveWinTiles) : 0;
        int damaAvgPoints = damaLiveWinTiles > 0 ? (int)(damaRawSum / damaLiveWinTiles) : 0;
        int damaTsumoAvgPoints = damaTsumoLiveTiles > 0 ? (int)(damaTsumoSum / damaTsumoLiveTiles) : 0;

        // Concave win-probability-weighted tenpai EV (so an 8-tile ryanmen is ~1.45x a 4-tile kanchan, not 2.0x).
        double riichiWinProb = liveWinTiles > 0
            ? (waitQuality
                ? ConcaveWinProb(effectiveLive, ctx.RemainingDraws, tsumoOnly: false, isRiichi: useRiichi && ctx.Closed)
                : ConcaveWinProb(liveWinTiles, ctx.RemainingDraws, tsumoOnly: isFuriten, isRiichi: useRiichi && ctx.Closed))
            : 0.0;
        double damaWinProb = damaLiveWinTiles > 0
            ? (waitQuality
                ? ConcaveWinProb(damaEffectiveLive, ctx.RemainingDraws, tsumoOnly: false, isRiichi: false)
                : ConcaveWinProb(damaLiveWinTiles, ctx.RemainingDraws, tsumoOnly: isFuriten, isRiichi: false))
            : 0.0;

        long riichiValue = liveWinTiles > 0 ? Math.Max(1, (long)Math.Round(riichiWinProb * 100.0 * avgPoints)) : 0;
        long damaValue = damaLiveWinTiles > 0 ? Math.Max(1, (long)Math.Round(damaWinProb * 100.0 * damaAvgPoints)) : 0;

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

    /// <summary>
    /// Expected payout of a closed riichi win incorporating empirical Ippatsu (~16%) and Ura-dora
    /// (~31% +1 han, ~7% +2 han) distributions.
    /// </summary>
    public static int ExpectedRiichiPoints(WinResult r, bool dealer, bool tsumo)
    {
        if (!r.HasYaku)
            return 0;
        if (r.IsYakuman || r.TotalHan >= 11)
            return DomanScoring.Points(r, dealer, tsumo);

        int h0 = tsumo
            ? DomanScoring.TsumoPayments(r.TotalHan, r.Fu, dealer).Total
            : DomanScoring.Points(r.TotalHan, r.Fu, dealer);
        int h1 = tsumo
            ? DomanScoring.TsumoPayments(r.TotalHan + 1, r.Fu, dealer).Total
            : DomanScoring.Points(r.TotalHan + 1, r.Fu, dealer);
        int h2 = tsumo
            ? DomanScoring.TsumoPayments(r.TotalHan + 2, r.Fu, dealer).Total
            : DomanScoring.Points(r.TotalHan + 2, r.Fu, dealer);

        return (h0 * 55 + h1 * 35 + h2 * 10) / 100;
    }

    /// <summary>Relative likelihood that opponents discard this winning tile (1.0 = average).</summary>
    /// <remarks>
    /// Guest-wind honors 1.30, table yakuhai (dragons, round wind) 1.15; terminals 1.20 (1.35 with the inward suji in
    /// our river); 2/8 1.08 (1.18 with the 5); 3/7 1.00 (1.10 with the 6/4); 4/5/6 0.90 (1.00 with both suji partners).
    /// Dora ×0.80. Our own seat wind counts as a guest wind unless it is also the round wind.
    /// </remarks>
    internal static double WaitRonFactor(int tile, IReadOnlyList<int>? ownRiver, IReadOnlyList<int>? doraIndicators, EvalContext ctx)
    {
        double factor;
        if (Tiles.IsHonor(tile))
        {
            bool yakuhai = tile >= 31 || tile == 27 + ctx.RoundWind;
            factor = yakuhai ? 1.15 : 1.30;
        }
        else
        {
            int rank = Tiles.Rank(tile);
            int suitBase = tile - (rank - 1);
            factor = rank switch
            {
                1 => InRiver(ownRiver, suitBase + 3) ? 1.35 : 1.20,
                9 => InRiver(ownRiver, suitBase + 5) ? 1.35 : 1.20,
                2 or 8 => InRiver(ownRiver, suitBase + 4) ? 1.18 : 1.08,
                3 => InRiver(ownRiver, suitBase + 5) ? 1.10 : 1.00,
                7 => InRiver(ownRiver, suitBase + 3) ? 1.10 : 1.00,
                _ => (rank - 3 < 1 || InRiver(ownRiver, tile - 3)) && (rank + 3 > 9 || InRiver(ownRiver, tile + 3)) ? 1.00 : 0.90,
            };
        }

        if (doraIndicators is not null)
        {
            foreach (int indicator in doraIndicators)
            {
                if (YakuCalculator.DoraFromIndicator(indicator) == tile)
                {
                    factor *= 0.80;
                    break;
                }
            }
        }

        return factor;
    }

    /// <summary>Win weight of a tile under <see cref="EvalOptions.WaitQuality"/>: 42% self-draw + 58% ron × <see cref="WaitRonFactor"/>.</summary>
    private static double WaitWeight(int tile, IReadOnlyList<int>? ownRiver, EvalContext ctx)
        => 0.42 + 0.58 * WaitRonFactor(tile, ownRiver, ctx.DoraIndicators, ctx);

    private static bool InRiver(IReadOnlyList<int>? river, int tile)
    {
        if (river is null)
            return false;
        for (int i = 0; i < river.Count; i++)
            if (river[i] == tile)
                return true;
        return false;
    }

    /// <summary>Concave probability of completing a tenpai wait before the hand ends.</summary>
    private static double ConcaveWinProb(int liveTiles, int remainingDraws, bool tsumoOnly, bool isRiichi)
        => ConcaveWinProb((double)liveTiles, remainingDraws, tsumoOnly, isRiichi);

    /// <summary>Concave win probability for a fractional (wait-quality weighted) live-tile count.</summary>
    private static double ConcaveWinProb(double liveTiles, int remainingDraws, bool tsumoOnly, bool isRiichi)
    {
        if (liveTiles <= 0)
            return 0.0;

        double effWindow = Math.Min(Math.Max(4, remainingDraws), 34);
        // Under riichi opponents defend, so effective discards seen drop (~0.48 vs ~0.68 for open/dama); tsumo-only is 0.25.
        double factor = tsumoOnly ? 0.25 : isRiichi ? 0.48 : 0.66;
        double unseenPool = Math.Max(18.0, remainingDraws + 53.0);
        double raw = 1.0 - Math.Pow(Math.Max(0.0, 1.0 - liveTiles / unseenPool), effWindow * factor);
        return Math.Clamp(raw, 0.02, 0.90);
    }

    /// <summary>Fast tenpai EV helper used inside the 1-shanten lookahead inner loop (no WaitDetail allocations).</summary>
    private static (long Value, int AvgPoints) FastTenpaiValue(
        ReadOnlySpan<int> hand13,
        IReadOnlyList<Meld> melds,
        IReadOnlyList<AcceptTile> accepts,
        int akaRemaining,
        EvalContext ctx,
        IReadOnlyList<int>? ownRiver,
        EvalOptions? opts = null)
    {
        if (accepts.Count == 0)
            return (0, 0);

        bool furiten = ownRiver is { Count: > 0 } && TurnPolicy.IsHand13Furiten(hand13, melds.Count, ownRiver);
        bool waitQuality = opts?.WaitQuality == true && !furiten;
        double effectiveLive = 0;
        Span<int> hand14 = stackalloc int[Tiles.TypeCount];
        long rawSum = 0;
        int liveTiles = 0;
        bool useRiichi = ctx.Closed && ctx.CanRiichi;

        foreach (AcceptTile accept in accepts)
        {
            hand13.CopyTo(hand14);
            hand14[accept.Tile]++;

            var winCtx = new WinContext
            {
                WinTile = accept.Tile,
                Tsumo = false,
                Riichi = useRiichi,
                SeatWind = ctx.SeatWind,
                RoundWind = ctx.RoundWind,
                Kuitan = ctx.Kuitan,
                AkaCount = akaRemaining,
                DoraIndicators = ctx.DoraIndicators,
            };

            WinResult? result = YakuCalculator.Evaluate(hand14, melds, winCtx);
            int pts;
            bool ronScores = true;
            if (result is { HasYaku: true })
            {
                if (useRiichi)
                {
                    int ronPts = ExpectedRiichiPoints(result, ctx.Dealer, tsumo: false);
                    // Approximate closed MenzenTsumo (+1 han) on ~40% of wins without a second full decomposition.
                    int tsumoApprox = result.IsYakuman
                        ? ronPts
                        : DomanScoring.TsumoPayments(result.TotalHan + 1, result.Fu == 30 ? 20 : result.Fu, ctx.Dealer).Total;
                    pts = furiten ? tsumoApprox * 38 / 100 : (ronPts * 58 + tsumoApprox * 42) / 100;
                }
                else
                {
                    int ronPts = DomanScoring.Points(result, ctx.Dealer, tsumo: false);
                    pts = furiten ? ronPts * 35 / 100 : ronPts;
                }
            }
            else if (ctx.Closed && !useRiichi)
            {
                WinResult? tsumo = YakuCalculator.Evaluate(hand14, melds, winCtx with { Tsumo = true });
                if (tsumo is not { HasYaku: true })
                    continue;
                pts = DomanScoring.Points(tsumo, ctx.Dealer, tsumo: true) * 35 / 100;
                ronScores = false;
            }
            else
            {
                continue;
            }

            rawSum += accept.Remaining * (long)pts;
            liveTiles += accept.Remaining;
            if (waitQuality)
                effectiveLive += accept.Remaining * (ronScores ? WaitWeight(accept.Tile, ownRiver, ctx) : 1.0);
        }

        if (liveTiles == 0)
            return (0, 0);

        int avgPts = (int)(rawSum / liveTiles);
        double winProb = waitQuality
            ? ConcaveWinProb(effectiveLive, ctx.RemainingDraws, tsumoOnly: false, isRiichi: useRiichi)
            : ConcaveWinProb(liveTiles, ctx.RemainingDraws, tsumoOnly: furiten, isRiichi: useRiichi);
        long ev = Math.Max(1, (long)Math.Round(winProb * 100.0 * avgPts));
        return (ev, avgPts);
    }

    /// <summary>
    /// Two-step acceptance normalized to the <see cref="UkeireWeight"/> scale: Σ over accepted draws of live copies ×
    /// follow-up acceptance, divided by the shanten-appropriate <paramref name="reference"/> so higher shantens
    /// do not drown out dora, red fives, and yakuhai pairs.
    /// </summary>
    private static long ShapeAcceptance(
        ReadOnlySpan<int> hand13, int meldCount, in DiscardOption option, int[]? seen, int reference, EvalContext ctx, EvalOptions opts)
    {
        Span<int> hand14 = stackalloc int[Tiles.TypeCount];
        long total = 0;
        bool weighted = opts.OpenCallability && !ctx.Closed;
        double weightedTotal = 0;

        foreach (AcceptTile accept in option.Accepts)
        {
            hand13.CopyTo(hand14);
            hand14[accept.Tile]++;
            int next = UkeireCalculator.BestFollowUpCount(hand14, meldCount, option.Shanten - 1, seen, accept.Tile);
            if (weighted)
                weightedTotal += accept.Remaining * CallabilityWeight(hand13, accept.Tile, ctx, opts) * next;
            else
                total += accept.Remaining * (long)next;
        }

        return weighted
            ? (long)Math.Round(weightedTotal * UkeireWeight / Math.Max(1, reference))
            : total * UkeireWeight / Math.Max(1, reference);
    }

    /// <summary>Weight for an accepted tile we can pon (we hold a pair) under <see cref="EvalOptions.OpenCallability"/>.</summary>
    internal const double PonCallWeight = 2.0;

    /// <summary>Weight for an accepted number tile we can chi (we hold two tiles forming a run with it).</summary>
    internal const double ChiCallWeight = 1.3;

    /// <summary>How much faster an accepted tile arrives when it can also be claimed from opponents' discards.</summary>
    internal static double CallabilityWeight(ReadOnlySpan<int> hand13, int tile, EvalContext ctx, EvalOptions opts)
    {
        if (!opts.OpenCallability || ctx.Closed)
            return 1.0;
        if (hand13[tile] >= 2)
            return PonCallWeight;
        if (!Tiles.IsNumber(tile))
            return 1.0;

        int rank = Tiles.Rank(tile);
        bool lo2 = rank >= 3 && hand13[tile - 2] > 0;
        bool lo1 = rank >= 2 && hand13[tile - 1] > 0;
        bool hi1 = rank <= 8 && hand13[tile + 1] > 0;
        bool hi2 = rank <= 7 && hand13[tile + 2] > 0;
        return (lo2 && lo1) || (lo1 && hi1) || (hi1 && hi2) ? ChiCallWeight : 1.0;
    }

    /// <summary>Σ over accepted tiles of live copies × <see cref="CallabilityWeight"/> (unrounded).</summary>
    private static double CallableUkeire(ReadOnlySpan<int> hand13, in DiscardOption option, EvalContext ctx, EvalOptions opts)
    {
        double total = 0;
        foreach (AcceptTile accept in option.Accepts)
            total += accept.Remaining * CallabilityWeight(hand13, accept.Tile, ctx, opts);
        return total;
    }

    /// <summary>Σ over accepted draws: live copies × best tenpai EV one follow-up discard reaches (tracking red fives & furiten).</summary>
    private static (long TotalEv, int WeightedAvgPoints) OneShantenValue(
        ReadOnlySpan<int> hand13,
        IReadOnlyList<Meld> melds,
        in DiscardOption option,
        int[]? seen,
        int aka5m,
        int aka5p,
        int aka5s,
        EvalContext ctx,
        IReadOnlyList<int>? ownRiver,
        EvalOptions opts)
    {
        Span<int> hand = stackalloc int[Tiles.TypeCount];
        bool weighted = opts.OpenCallability && !ctx.Closed;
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
                    (long ev, int avg) = FastTenpaiValue(hand, melds, waits.Tiles, f5m + f5p + f5s + ctx.MeldAka, ctx, ownRiver, opts);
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

            total += weighted
                ? (long)Math.Round(accept.Remaining * CallabilityWeight(hand13, accept.Tile, ctx, opts) * best)
                : accept.Remaining * best;
            if (bestAvg > 0)
            {
                weightedPts += accept.Remaining * (long)bestAvg;
                totalAcceptCopies += accept.Remaining;
            }
        }

        int avgTenpaiPts = totalAcceptCopies > 0 ? (int)(weightedPts / totalAcceptCopies) : 0;
        return (total, avgTenpaiPts);
    }

    /// <summary>
    /// Acceptance plus hand value and defensive foresight: dora, aka, yakuhai pairs, tanyao/flush potential,
    /// and late-game safe-tile retention (sakigiri) when far from tenpai.
    /// </summary>
    private static long ProgressValue(
        ReadOnlySpan<int> hand13,
        IReadOnlyList<Meld> melds,
        int discardedTile,
        int shanten,
        long acceptance,
        int akaRemaining,
        int[]? seen,
        EvalContext ctx,
        EvalOptions opts)
    {
        long heldDora = akaRemaining;

        if (ctx.DoraIndicators is { } indicators)
            foreach (int indicator in indicators)
                heldDora += hand13[YakuCalculator.DoraFromIndicator(indicator)];

        long pairs = 0;
        for (int t = 31; t <= 33; t++)
            if (hand13[t] >= 2)
                pairs++;
        if (ctx.SeatWind is >= 0 and <= 3 && hand13[27 + ctx.SeatWind] >= 2)
            pairs++;
        if (ctx.RoundWind is >= 0 and <= 3 && hand13[27 + ctx.RoundWind] >= 2)
            pairs++;

        long yakuPotential = 0;
        if (shanten >= 2)
        {
            int mCnt = 0, pCnt = 0, sCnt = 0, zCnt = 0, termHonor = 0;
            for (int t = 0; t < Tiles.TypeCount; t++)
            {
                int c = hand13[t];
                if (c == 0)
                    continue;
                if (t < 9) mCnt += c;
                else if (t < 18) pCnt += c;
                else if (t < 27) sCnt += c;
                else zCnt += c;

                if (Tiles.IsTerminalOrHonor(t))
                    termHonor += c;
            }

            foreach (Meld m in melds)
            {
                foreach (int t in m.Tiles)
                {
                    if (t < 9) mCnt++;
                    else if (t < 18) pCnt++;
                    else if (t < 27) sCnt++;
                    else zCnt++;
                    if (Tiles.IsTerminalOrHonor(t))
                        termHonor++;
                }
            }

            // Tanyao alignment bonus when nearly all simples (kuitan ON or closed).
            if (ctx.Closed || ctx.Kuitan)
            {
                if (termHonor == 0)
                    yakuPotential += 24;
                else if (termHonor == 1)
                    yakuPotential += 10;
            }

            // Honitsu / Chinitsu potential: reward keeping flush alignment once 10+ tiles match one suit + honors.
            int bestSuit = Math.Max(mCnt, Math.Max(pCnt, sCnt));
            int flushTotal = bestSuit + zCnt;
            if (flushTotal >= 10)
            {
                yakuPotential += (flushTotal - 9) * 18L;
                if (bestSuit >= 10 && zCnt == 0)
                    yakuPotential += 18; // Chinitsu upside
            }
        }

        // Pre-emptive defense (sakigiri): mid-to-late game when still 2+ shanten, reward shedding dangerous
        // isolated middle tiles early and holding safe honors/terminals as defensive anchors.
        long sakigiri = 0;
        if (opts.Sakigiri && shanten >= 2 && ctx.RemainingDraws <= 38)
        {
            int lateScale = ctx.RemainingDraws <= 22 ? 3 : ctx.RemainingDraws <= 30 ? 2 : 1;
            if (shanten >= 3)
                lateScale += 1;

            // Bonus for cutting a dangerous middle tile (4/5/6 or 3/7) now while table risk is still lower.
            if (Tiles.IsNumber(discardedTile))
            {
                int r = Tiles.Rank(discardedTile);
                if (r is 4 or 5 or 6)
                    sakigiri += 5L * lateScale;
                else if (r is 3 or 7)
                    sakigiri += 3L * lateScale;
            }
            else if (seen is not null && seen[discardedTile] >= 2)
            {
                // Penalize throwing away a very safe honor anchor (2+ seen) late when far from tenpai.
                sakigiri -= 5L * lateScale;
            }
        }

        return acceptance + heldDora * DoraWeight + pairs * YakuhaiPairWeight + yakuPotential + sakigiri;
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
