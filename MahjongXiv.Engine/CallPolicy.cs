namespace MahjongXiv.Engine;

/// <summary>Recommendation for a pon call on an opponent's discard.</summary>
public readonly record struct PonSuggestion(bool Take, int BestDiscard, int ResultingShanten, string Reason, long Value = 0);

/// <summary>Recommendation for a chi call on kamicha's discard, naming the two hand tiles to combine.</summary>
public readonly record struct ChiSuggestion(
    bool Take,
    int ConsumeA,
    int ConsumeB,
    int BestDiscard,
    int ResultingShanten,
    string Reason,
    long Value = 0);

/// <summary>Recommendation for a self-kan (concealed ankan or added kakan).</summary>
public readonly record struct KanSuggestion(bool Take, int Tile, bool IsAnkan, string Reason);

/// <summary>Recommendation for the nine-terminals-and-honors (kyuushu kyuuhai) abort prompt.</summary>
public readonly record struct NineTerminalsSuggestion(bool Redeal, int KokushiShanten, string Reason);

/// <summary>Optional inputs to <see cref="CallPolicy.EvaluatePon"/> and <see cref="CallPolicy.EvaluateChi"/> beyond the hand and context.</summary>
public sealed record CallExtras
{
    /// <summary>The offered tile is a red five (the meld then holds a guaranteed dora).</summary>
    public bool OfferedIsAka { get; init; }

    /// <summary>Current riichi and open-hand threats, as the turn input carries them; null when unknown.</summary>
    public IReadOnlyList<ThreatInfo>? Threats { get; init; }

    /// <summary>Engine switches; the call flags live here.</summary>
    public EvalOptions Options { get; init; } = EvalOptions.Default;

    /// <summary>No extras: a normal five, no threat list, default options.</summary>
    public static readonly CallExtras None = new();
}

/// <summary>
/// Evaluates call opportunities (pon, chi, self-kan, nine-terminals redeal) under Doman Mahjong rules.
/// Enforces kuikae legality, respects kuitan and opponent threats, avoids opening 3-4 shanten 1,000-pt
/// junk hands or wrecking strong closed hands, and restricts self-kan to tenpai / strong early 1-shanten.
/// </summary>
public static class CallPolicy
{
    /// <summary>Whether to pon <paramref name="tile"/>; shorthand for <see cref="EvaluatePon"/>.<c>Take</c>.</summary>
    public static bool ShouldPon(
        ReadOnlySpan<int> counts13, IReadOnlyList<Meld>? melds, int tile, EvalContext ctx, bool opponentRiichi, int[]? seen = null,
        CallExtras? extras = null)
        => EvaluatePon(counts13, melds, tile, ctx, opponentRiichi, seen, extras).Take;

    /// <summary>Evaluate whether to pon an opponent's discard <paramref name="tile"/> and which tile to cut afterwards.</summary>
    public static PonSuggestion EvaluatePon(
        ReadOnlySpan<int> counts13, IReadOnlyList<Meld>? melds, int tile, EvalContext ctx, bool opponentRiichi, int[]? seen = null,
        CallExtras? extras = null)
    {
        extras ??= CallExtras.None;
        EvalOptions opts = extras.Options;
        bool riichiRoutes = opts.CallKeiten || opts.CallThreatAware;
        if (tile < 0 || tile >= Tiles.TypeCount || counts13[tile] < 2 || (opponentRiichi && !riichiRoutes))
            return new PonSuggestion(false, -1, 8, opponentRiichi ? "avoid opening into riichi" : "cannot pon");

        // With CallKeiten / CallThreatAware on, a riichi no longer returns at once, but the normal routes stay closed to it.
        bool normalRoutesAllowed = !opponentRiichi;

        melds ??= Array.Empty<Meld>();
        int current = ShantenCalculator.Calculate(counts13, melds.Count);

        Span<int> after = stackalloc int[Tiles.TypeCount];
        counts13.CopyTo(after);
        after[tile] -= 2;

        var newMelds = AppendMeld(melds, new Meld(MeldKind.Pon, [tile, tile, tile]));
        // A called red five sits in the meld: a guaranteed dora.
        EvalContext openCtx = ctx with { Closed = false, MeldAka = ctx.MeldAka + (extras.OfferedIsAka ? 1 : 0) };
        int[] effectiveSeen = seen ?? BuildFallbackSeen(counts13, melds, tile);

        List<ScoredDiscard> postDiscards = DiscardEvaluator.Rank(after, newMelds, effectiveSeen, openCtx);
        // Kuikae: cannot immediately discard the exact tile just ponned.
        postDiscards = FilterKuikae(postDiscards, forbidA: tile, forbidB: -1);
        if (postDiscards.Count == 0)
            return new PonSuggestion(false, -1, current, "no legal post-pon discard");

        int bestShanten = postDiscards[0].Option.Shanten;
        int bestCut = postDiscards[0].Option.Tile;
        if (bestShanten >= current)
        {
            // The ranking can put a yakuless tenpai below a 1-shanten; keiten looks at every cut.
            if (TryFindKeitenCut(current, postDiscards, effectiveSeen, ctx, extras, out ScoredDiscard lateKeiten))
                return new PonSuggestion(true, lateKeiten.Option.Tile, 0, "keiten pon", lateKeiten.Value);
            return new PonSuggestion(false, bestCut, bestShanten, opponentRiichi ? "avoid opening into riichi" : "does not advance shanten");
        }

        bool allLastLead = IsAllLastLead(ctx, opts);
        string? veto = null;

        if (normalRoutesAllowed || opts.CallThreatAware)
        {
            // Facing a riichi this is the probe of Part E: find what the routes would take, then apply the riichi checks.
            PonSuggestion? routed = TryPonRoutes(
                counts13, after, melds, newMelds, tile, postDiscards, bestShanten, effectiveSeen, ctx, openCtx, allLastLead, opts);
            if (routed is { } r)
            {
                veto = RouteVeto(r.BestDiscard, r.ResultingShanten, opponentRiichi, postDiscards, effectiveSeen, ctx, extras);
                if (veto is null)
                    return opponentRiichi ? r with { Reason = "vs riichi: " + r.Reason } : r;
            }
        }

        if (TryFindKeitenCut(current, postDiscards, effectiveSeen, ctx, extras, out ScoredDiscard keiten))
            return new PonSuggestion(true, keiten.Option.Tile, 0, "keiten pon", keiten.Value);

        if (opponentRiichi)
            return new PonSuggestion(false, bestCut, bestShanten, "avoid opening into riichi");
        return new PonSuggestion(false, bestCut, bestShanten, veto ?? "no viable open yaku");
    }

    /// <summary>The open-yaku routes of <see cref="EvaluatePon"/>, in order; null when none applies.</summary>
    private static PonSuggestion? TryPonRoutes(
        ReadOnlySpan<int> counts13,
        ReadOnlySpan<int> after,
        IReadOnlyList<Meld> melds,
        List<Meld> newMelds,
        int tile,
        List<ScoredDiscard> postDiscards,
        int bestShanten,
        int[] effectiveSeen,
        EvalContext ctx,
        EvalContext openCtx,
        bool allLastLead,
        EvalOptions opts)
    {
        bool loose = opts.CallLoose;

        // 1. Yakuhai pon (calling the yakuhai tile itself) or advancing with an already-secured yakuhai.
        bool callingYakuhai = IsYakuhai(tile, ctx);
        if (TryFindYakuhaiCut(after, newMelds, postDiscards, bestShanten, ctx, out ScoredDiscard yakuSd))
        {
            int dora = DoraValueAfterCut(counts13, after, newMelds, yakuSd.Option.Tile, openCtx, excludeTerminalsAndHonors: false);
            bool doubleYakuhai = IsDoubleYakuhai(tile, ctx) || CountYakuhaiTriplets(after, newMelds, yakuSd.Option.Tile, ctx) >= 2;

            if (ShouldAcceptYakuhaiCall(
                    callingYakuhai,
                    wasClosed: ctx.Closed,
                    existingMelds: melds.Count,
                    postShanten: bestShanten,
                    postSd: yakuSd,
                    dora: dora,
                    doubleYakuhai: doubleYakuhai,
                    allLastLead: allLastLead,
                    ctx: ctx,
                    loose: loose))
            {
                string label = callingYakuhai ? $"yakuhai pon ({Tiles.Name(tile)})" : "advances with secured yakuhai";
                return new PonSuggestion(true, yakuSd.Option.Tile, bestShanten, label, yakuSd.Value);
            }
        }

        // 2. Valid open tanyao route (kuitan ON, simple tile, no terminal/honor melds).
        if (ctx.Kuitan && Tiles.IsNumber(tile) && !Tiles.IsTerminal(tile))
        {
            if (TryFindCleanTanyaoCut(counts13, after, newMelds, postDiscards, bestShanten, ctx, openCtx, allLastLead, isPon: true, loose,
                    out int tanyaoCut, out long tanyaoVal, out int dora))
            {
                return new PonSuggestion(true, tanyaoCut, bestShanten, $"kuitan pon ({dora} dora)", tanyaoVal);
            }
        }

        // 3. Atozuke (back-calling) with a live yakuhai pair: calling to tenpai (waiting on the live yakuhai pair)
        // or a wide 1-shanten with dora / dealer / mid-game when at least 1 copy of the yakuhai remains live!
        if (bestShanten <= 1
            && TryFindAtozukeCut(counts13, after, newMelds, postDiscards, bestShanten, effectiveSeen, ctx, openCtx, allLastLead,
                out int atoCut, out long atoVal, out int atoYakuhai))
        {
            return new PonSuggestion(true, atoCut, bestShanten, $"atozuke pon ({Tiles.Name(atoYakuhai)} pair)", atoVal);
        }

        // 4. Flush route (honitsu / chinitsu): advancing to <= 1 shanten (or 2-shanten with strong flush + dora/dealer).
        if (bestShanten <= 2 && TryFindFlushCut(after, newMelds, postDiscards, bestShanten, out int flushCut, out bool chinitsu, out long flushVal))
        {
            int flushDora = DoraValueAfterCut(counts13, after, newMelds, flushCut, openCtx, excludeTerminalsAndHonors: false);
            if (bestShanten == 0
                || (bestShanten == 1 && (flushDora >= 1 || chinitsu || ctx.Dealer || ctx.RemainingDraws <= 36))
                || (bestShanten == 2 && (chinitsu || flushDora >= 1)))
                return new PonSuggestion(true, flushCut, bestShanten, chinitsu ? "chinitsu pon" : "honitsu pon", flushVal);
        }

        // 5. Toitoi route (CallToitoi).
        if (opts.CallToitoi
            && TryFindToitoiCut(counts13, after, melds, newMelds, postDiscards, bestShanten, ctx, openCtx, out ScoredDiscard toitoiSd))
        {
            return new PonSuggestion(true, toitoiSd.Option.Tile, bestShanten, "toitoi pon", toitoiSd.Value);
        }

        return null;
    }

    /// <summary>
    /// Evaluate whether to chi kamicha's discard <paramref name="tile"/>, choosing the highest-EV legal
    /// sequence combination while enforcing kuikae rules (neither the called tile nor a ryanmen swap tile
    /// may be immediately discarded).
    /// </summary>
    public static ChiSuggestion EvaluateChi(
        ReadOnlySpan<int> counts13, IReadOnlyList<Meld>? melds, int tile, EvalContext ctx, bool opponentRiichi, int[]? seen = null,
        CallExtras? extras = null)
    {
        extras ??= CallExtras.None;
        EvalOptions opts = extras.Options;
        bool riichiRoutes = opts.CallKeiten || opts.CallThreatAware;
        if ((opponentRiichi && !riichiRoutes) || !Tiles.IsNumber(tile))
            return new ChiSuggestion(false, -1, -1, -1, 8, opponentRiichi ? "avoid opening into riichi" : "cannot chi");

        // With CallKeiten / CallThreatAware on, a riichi no longer returns at once, but the normal routes stay closed to it.
        bool normalRoutesAllowed = !opponentRiichi;

        melds ??= Array.Empty<Meld>();
        int current = ShantenCalculator.Calculate(counts13, melds.Count);
        int rank = Tiles.Rank(tile);

        Span<(int A, int B)> combos = stackalloc (int, int)[3];
        int comboCount = 0;
        if (rank >= 3 && counts13[tile - 2] > 0 && counts13[tile - 1] > 0)
            combos[comboCount++] = (tile - 2, tile - 1);
        if (rank is >= 2 and <= 8 && counts13[tile - 1] > 0 && counts13[tile + 1] > 0)
            combos[comboCount++] = (tile - 1, tile + 1);
        if (rank <= 7 && counts13[tile + 1] > 0 && counts13[tile + 2] > 0)
            combos[comboCount++] = (tile + 1, tile + 2);

        if (comboCount == 0)
            return new ChiSuggestion(false, -1, -1, -1, current, "no legal chi shape");

        // A called red five sits in the meld: a guaranteed dora.
        EvalContext openCtx = ctx with { Closed = false, MeldAka = ctx.MeldAka + (extras.OfferedIsAka ? 1 : 0) };
        int[] effectiveSeen = seen ?? BuildFallbackSeen(counts13, melds, tile);
        bool allLastLead = IsAllLastLead(ctx, opts);

        ChiSuggestion best = new(false, -1, -1, -1, current, "no viable open yaku");
        long bestScore = long.MinValue;
        string? veto = null;
        Span<int> after = stackalloc int[Tiles.TypeCount];

        for (int i = 0; i < comboCount; i++)
        {
            (int a, int b) = combos[i];
            counts13.CopyTo(after);
            after[a]--;
            after[b]--;

            int[] meldTiles = [tile, a, b];
            Array.Sort(meldTiles);
            var newMelds = AppendMeld(melds, new Meld(MeldKind.Chii, meldTiles));

            // Kuikae: forbid discarding the called tile or the opposite end of a ryanmen chi.
            int kuikaeOther = a == tile - 2 && b == tile - 1 && rank >= 4
                ? tile - 3
                : a == tile + 1 && b == tile + 2 && rank <= 6
                    ? tile + 3
                    : -1;

            List<ScoredDiscard> postDiscards = FilterKuikae(
                DiscardEvaluator.Rank(after, newMelds, effectiveSeen, openCtx),
                forbidA: tile,
                forbidB: kuikaeOther);
            if (postDiscards.Count == 0)
                continue;

            int postShanten = postDiscards[0].Option.Shanten;
            if (postShanten >= current)
            {
                // The ranking can put a yakuless tenpai below a 1-shanten; keiten looks at every cut.
                if (TryFindKeitenCut(current, postDiscards, effectiveSeen, ctx, extras, out ScoredDiscard lateKeiten)
                    && (!best.Take || best.ResultingShanten > 0 || lateKeiten.Value > bestScore))
                {
                    best = new ChiSuggestion(true, a, b, lateKeiten.Option.Tile, 0, "keiten chi", lateKeiten.Value);
                    bestScore = lateKeiten.Value;
                }

                continue;
            }

            int chosenCut = -1;
            string? reason = null;
            long score = postDiscards[0].Value;

            if ((normalRoutesAllowed || opts.CallThreatAware)
                && TryChiRoutes(counts13, after, melds, newMelds, meldTiles, postDiscards, postShanten, effectiveSeen, ctx, openCtx, allLastLead, opts,
                    out int routeCut, out long routeScore, out string? routeReason))
            {
                string? comboVeto = RouteVeto(routeCut, postShanten, opponentRiichi, postDiscards, effectiveSeen, ctx, extras);
                if (comboVeto is null)
                {
                    chosenCut = routeCut;
                    score = routeScore;
                    reason = opponentRiichi ? "vs riichi: " + routeReason : routeReason;
                }
                else
                {
                    veto = comboVeto;
                }
            }

            if (chosenCut < 0 && TryFindKeitenCut(current, postDiscards, effectiveSeen, ctx, extras, out ScoredDiscard keiten))
            {
                chosenCut = keiten.Option.Tile;
                score = keiten.Value;
                reason = "keiten chi";
                postShanten = 0;
            }

            if (chosenCut < 0 || reason is null)
                continue;

            if (!best.Take || postShanten < best.ResultingShanten || (postShanten == best.ResultingShanten && score > bestScore))
            {
                best = new ChiSuggestion(true, a, b, chosenCut, postShanten, reason, score);
                bestScore = score;
            }
        }

        if (!best.Take && opponentRiichi)
            return best with { Reason = "avoid opening into riichi" };
        if (!best.Take && veto is not null)
            return best with { Reason = veto };
        return best;
    }

    /// <summary>The open-yaku routes of <see cref="EvaluateChi"/> for one combination, in order.</summary>
    private static bool TryChiRoutes(
        ReadOnlySpan<int> counts13,
        ReadOnlySpan<int> after,
        IReadOnlyList<Meld> melds,
        List<Meld> newMelds,
        int[] meldTiles,
        List<ScoredDiscard> postDiscards,
        int postShanten,
        int[] effectiveSeen,
        EvalContext ctx,
        EvalContext openCtx,
        bool allLastLead,
        EvalOptions opts,
        out int chosenCut,
        out long score,
        out string? reason)
    {
        chosenCut = -1;
        score = 0;
        reason = null;
        bool loose = opts.CallLoose;

        if (TryFindYakuhaiCut(after, newMelds, postDiscards, postShanten, ctx, out ScoredDiscard yakuSd))
        {
            int dora = DoraValueAfterCut(counts13, after, newMelds, yakuSd.Option.Tile, openCtx, excludeTerminalsAndHonors: false);
            bool doubleYakuhai = CountYakuhaiTriplets(after, newMelds, yakuSd.Option.Tile, ctx) >= 2;
            if (ShouldAcceptYakuhaiCall(
                    callingYakuhai: false,
                    wasClosed: ctx.Closed,
                    existingMelds: melds.Count,
                    postShanten: postShanten,
                    postSd: yakuSd,
                    dora: dora,
                    doubleYakuhai: doubleYakuhai,
                    allLastLead: allLastLead,
                    ctx: ctx,
                    loose: loose))
            {
                chosenCut = yakuSd.Option.Tile;
                score = yakuSd.Value;
                reason = "advances with secured yakuhai";
                return true;
            }
        }

        if (ctx.Kuitan && !Tiles.IsTerminal(meldTiles[0]) && !Tiles.IsTerminal(meldTiles[2]))
        {
            if (TryFindCleanTanyaoCut(counts13, after, newMelds, postDiscards, postShanten, ctx, openCtx, allLastLead, isPon: false, loose,
                    out int tanyaoCut, out long tanyaoVal, out int dora))
            {
                chosenCut = tanyaoCut;
                score = tanyaoVal;
                reason = $"kuitan chi ({dora} dora)";
                return true;
            }
        }

        if (postShanten <= 1
            && TryFindAtozukeCut(counts13, after, newMelds, postDiscards, postShanten, effectiveSeen, ctx, openCtx, allLastLead,
                out int atoCut, out long atoVal, out int atoYakuhai))
        {
            chosenCut = atoCut;
            score = atoVal;
            reason = $"atozuke chi ({Tiles.Name(atoYakuhai)} pair)";
            return true;
        }

        if (postShanten <= 2 && TryFindFlushCut(after, newMelds, postDiscards, postShanten, out int flushCut, out bool chinitsu, out long flushVal))
        {
            int flushDora = DoraValueAfterCut(counts13, after, newMelds, flushCut, openCtx, excludeTerminalsAndHonors: false);
            if (postShanten == 0
                || (postShanten == 1 && (flushDora >= 1 || chinitsu || ctx.Dealer || ctx.RemainingDraws <= 36))
                || (postShanten == 2 && (chinitsu || flushDora >= 1)))
            {
                chosenCut = flushCut;
                score = flushVal;
                reason = chinitsu ? "chinitsu chi" : "honitsu chi";
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// All-last 1st place relaxes many call thresholds. With <see cref="EvalOptions.CallPlacement"/> a late-match
    /// 1st place with a 4,000+ lead counts too.
    /// </summary>
    private static bool IsAllLastLead(EvalContext ctx, EvalOptions opts)
        => (ctx.IsAllLast && ctx.Placement() == 1)
           || (opts.CallPlacement && ctx.IsLateMatch && ctx.Placement() == 1 && ctx.MarginToLeader() >= 4000);

    /// <summary>
    /// Checks a route's chosen call after the routes found it. Returns null to allow it, or the decline reason.
    /// Facing a riichi (only reached with <see cref="EvalOptions.CallThreatAware"/> on) the call must be a high-value
    /// tenpai with a genbutsu cut. Otherwise a dangerous follow-up against a hard open threat, or (CallPlacement) an
    /// all-last win that would not improve placement, declines it.
    /// </summary>
    private static string? RouteVeto(
        int cut,
        int postShanten,
        bool opponentRiichi,
        List<ScoredDiscard> postDiscards,
        int[] seen,
        EvalContext ctx,
        CallExtras extras)
    {
        EvalOptions opts = extras.Options;
        IReadOnlyList<ThreatInfo>? threats = extras.Threats;
        ScoredDiscard sd = FindCut(postDiscards, cut);

        if (opponentRiichi)
        {
            if (!opts.CallThreatAware || postShanten != 0 || threats is not { Count: > 0 })
                return "avoid opening into riichi";
            if (sd.AvgWinPoints < (ctx.Dealer ? VsRiichiMinPointsDealer : VsRiichiMinPoints))
                return "avoid opening into riichi";
            if (DangerCalculator.Assess(cut, threats, seen, ctx.RoundWind, ctx.DoraIndicators, ctx.RemainingDraws, extras.Options.DangerRefine).Score != 0)
                return "avoid opening into riichi";
        }
        else if (opts.CallThreatAware && threats is { Count: > 0 } && AnyHardThreat(threats)
                 && DangerCalculator.Assess(cut, threats, seen, ctx.RoundWind, ctx.DoraIndicators, ctx.RemainingDraws, extras.Options.DangerRefine).Score >= FollowUpDangerVeto)
        {
            return "follow-up cut too dangerous";
        }

        if (opts.CallPlacement && postShanten == 0 && ctx.IsAllLast && !ctx.Dealer && ctx.Closed)
        {
            PlacementEval pe = PlacementEval.Create(ctx);
            if (pe.IsStateKnown)
            {
                int points = sd.AvgWinPoints + ctx.Honba * 300 + ctx.RiichiSticks * 1000;
                double gain = 0.6 * pe.WinGain(points, tsumo: false) + 0.4 * pe.WinGain(points, tsumo: true) + pe.BaselineShift;
                if (gain < PlacementMinGain)
                    return "win would not improve placement";
            }
        }

        return null;
    }

    /// <summary>Minimum average win (non-dealer) for a tenpai call into a riichi (CallThreatAware).</summary>
    private const int VsRiichiMinPoints = 7700;

    /// <summary>Minimum average win (dealer) for a tenpai call into a riichi (CallThreatAware).</summary>
    private const int VsRiichiMinPointsDealer = 11000;

    /// <summary>Follow-up cut danger score that declines a call against a hard open threat (CallThreatAware).</summary>
    private const int FollowUpDangerVeto = 80;

    /// <summary>Highest danger score a keiten cut may have against current threats (CallKeiten).</summary>
    private const int KeitenMaxDanger = 12;

    /// <summary>Latest wall depth (draws left) at which a keiten call is considered (CallKeiten).</summary>
    private const int KeitenMaxDraws = 10;

    /// <summary>Minimum placement-utility gain from the win for an all-last opening call (CallPlacement).</summary>
    private const double PlacementMinGain = 0.5;

    private static bool AnyHardThreat(IReadOnlyList<ThreatInfo> threats)
    {
        foreach (ThreatInfo t in threats)
            if (t.IsHardThreat)
                return true;
        return false;
    }

    private static ScoredDiscard FindCut(List<ScoredDiscard> postDiscards, int cut)
    {
        foreach (ScoredDiscard sd in postDiscards)
            if (sd.Option.Tile == cut)
                return sd;
        return default;
    }

    /// <summary>
    /// Keiten (CallKeiten): with 10 or fewer draws left, call from 1-shanten to tenpai without needing a yaku,
    /// cutting the least dangerous tenpai tile; against threats that cut must score at most 12.
    /// The post-call best shanten is the lowest over all legal cuts.
    /// </summary>
    private static bool TryFindKeitenCut(
        int current,
        List<ScoredDiscard> postDiscards,
        int[] seen,
        EvalContext ctx,
        CallExtras extras,
        out ScoredDiscard chosen)
    {
        chosen = default;
        if (!extras.Options.CallKeiten || ctx.RemainingDraws > KeitenMaxDraws || current != 1)
            return false;

        IReadOnlyList<ThreatInfo>? threats = extras.Threats;
        int bestDanger = int.MaxValue;
        bool found = false;
        foreach (ScoredDiscard sd in postDiscards)
        {
            if (sd.Option.Shanten != 0)
                continue;
            if (threats is not { Count: > 0 })
            {
                chosen = sd;
                return true;
            }

            int danger = DangerCalculator.Assess(sd.Option.Tile, threats, seen, ctx.RoundWind, ctx.DoraIndicators, ctx.RemainingDraws, extras.Options.DangerRefine).Score;
            if (danger <= KeitenMaxDanger && danger < bestDanger)
            {
                bestDanger = danger;
                chosen = sd;
                found = true;
            }
        }

        return found;
    }

    /// <summary>
    /// Toitoi route (CallToitoi): no chi melds, 12+ draws left, cut an isolated tile at the best shanten,
    /// toitoi distance at most 1 after it, and some value (toitoi tenpai, dora, dealer, or a yakuhai pair).
    /// </summary>
    private static bool TryFindToitoiCut(
        ReadOnlySpan<int> counts13,
        ReadOnlySpan<int> after,
        IReadOnlyList<Meld> melds,
        List<Meld> newMelds,
        List<ScoredDiscard> postDiscards,
        int bestShanten,
        EvalContext ctx,
        EvalContext openCtx,
        out ScoredDiscard chosen)
    {
        chosen = default;
        foreach (Meld m in melds)
            if (m.Kind == MeldKind.Chii)
                return false;
        if (ctx.RemainingDraws < 12)
            return false;

        bool found = false;
        foreach (ScoredDiscard sd in postDiscards)
        {
            if (sd.Option.Shanten == bestShanten && after[sd.Option.Tile] == 1)
            {
                chosen = sd;
                found = true;
                break;
            }
        }

        if (!found)
            return false;

        Span<int> hand = stackalloc int[Tiles.TypeCount];
        after.CopyTo(hand);
        hand[chosen.Option.Tile]--;

        int toitoi = ToitoiShanten(hand, 4 - newMelds.Count);
        if (toitoi > 1)
            return false;

        if (toitoi == 0 || ctx.Dealer)
            return true;
        if (DoraValueAfterCut(counts13, after, newMelds, chosen.Option.Tile, openCtx, excludeTerminalsAndHonors: false) >= 1)
            return true;
        for (int t = 27; t < Tiles.TypeCount; t++)
            if (hand[t] == 2 && IsYakuhai(t, ctx))
                return true;
        return false;
    }

    /// <summary>
    /// Toitoi distance of a concealed hand that still needs <paramref name="setsNeeded"/> triplets plus a pair:
    /// <c>2·setsNeeded − 2·t − min(p, setsNeeded + 1 − t)</c> with t = triplets (capped at setsNeeded) and p = pairs.
    /// 0 is toitoi tenpai, −1 a complete shape.
    /// </summary>
    public static int ToitoiShanten(ReadOnlySpan<int> hand, int setsNeeded)
    {
        int triplets = 0;
        int pairs = 0;
        for (int t = 0; t < Tiles.TypeCount && t < hand.Length; t++)
        {
            if (hand[t] >= 3)
                triplets++;
            else if (hand[t] == 2)
                pairs++;
        }

        int tr = Math.Min(setsNeeded, triplets);
        return 2 * setsNeeded - 2 * tr - Math.Min(pairs, setsNeeded + 1 - tr);
    }

    /// <summary>
    /// Evaluate self-kan opportunities (concealed ankan from 4 in hand, or added kakan onto an open pon).
    /// Restricts kans to tenpai (or strong early closed 1-shanten for ankan) and declines into riichi,
    /// dangerous open threats, late in the wall, or when protecting a late lead.
    /// </summary>
    public static KanSuggestion EvaluateSelfKan(
        ReadOnlySpan<int> counts14,
        IReadOnlyList<Meld>? melds,
        EvalContext ctx,
        bool opponentRiichi,
        bool ownRiichi,
        int[]? seen = null,
        int drawnTile = -1,
        bool anyHardOpenThreat = false)
    {
        if (opponentRiichi)
            return new KanSuggestion(false, -1, false, "avoid kan into opponent riichi");
        if (anyHardOpenThreat && !ownRiichi)
            return new KanSuggestion(false, -1, false, "avoid feeding kandora to open threat");
        if (ctx.RemainingDraws < 12)
            return new KanSuggestion(false, -1, false, "too late in wall for kan");

        // Don't flip free kandora for the table while defending a late 1st-place lead.
        if (ctx.IsLateMatch && ctx.Placement() == 1 && ctx.MarginToLeader() >= 5000)
            return new KanSuggestion(false, -1, false, "protect lead (skip kan)");

        melds ??= Array.Empty<Meld>();
        bool isClosed = ctx.Closed && melds.All(static m => !m.IsOpen);
        EvalContext evalCtx = isClosed == ctx.Closed ? ctx : ctx with { Closed = isClosed };
        int[] effectiveSeen = seen ?? BuildFallbackSeen(counts14, melds);
        long? cachedBestBeforeTenpai = null;
        Span<int> after = stackalloc int[Tiles.TypeCount];

        // 1. Concealed kan (ankan): 4 copies in concealed hand.
        for (int t = 0; t < Tiles.TypeCount; t++)
        {
            if (counts14[t] < 4)
                continue;

            if (ownRiichi)
            {
                if (drawnTile >= 0 && t != drawnTile)
                    continue;

                counts14.CopyTo(after);
                after[t] -= 4;
                if (ShantenCalculator.Calculate(after, melds.Count + 1) != 0)
                    continue;
                if (!IsLegalRiichiAnkan(counts14, melds.Count, t, after))
                    continue;

                return new KanSuggestion(true, t, IsAnkan: true, $"riichi ankan ({Tiles.Name(t)}) for fu + kandora");
            }

            int shantenBefore = BestDiscardShanten(counts14, melds.Count);
            // Never flip free kandora for all 3 opponents when 2+ shanten!
            if (shantenBefore >= 2)
                continue;

            counts14.CopyTo(after);
            after[t] -= 4;
            int shantenAfter = ShantenCalculator.Calculate(after, melds.Count + 1);
            if (shantenAfter > shantenBefore)
                continue;

            if (shantenBefore == 1)
            {
                // At 1-shanten, only ankan early with a strong closed hand (>= 14 live ukeire).
                if (!isClosed || ctx.RemainingDraws < 28)
                    continue;
                Acceptance acc = UkeireCalculator.Accept(after, melds.Count + 1, effectiveSeen);
                if (acc.Count < 14)
                    continue;
            }
            else if (shantenBefore == 0)
            {
                var withKan = AppendMeld(melds, new Meld(MeldKind.Kan, [t, t, t, t], IsOpen: false));
                if (!PreservesTenpaiEv(counts14, melds, after, withKan, effectiveSeen, evalCtx, ref cachedBestBeforeTenpai))
                    continue;
            }

            return new KanSuggestion(true, t, IsAnkan: true, $"ankan ({Tiles.Name(t)}) keeps shanten + adds fu/kandora");
        }

        // 2. Added kan (kakan): ONLY at tenpai (avoid chankan & free kandora when not ready to win!).
        if (!ownRiichi && ctx.RemainingDraws >= 16)
        {
            int shantenBefore = BestDiscardShanten(counts14, melds.Count);
            if (shantenBefore == 0)
            {
                for (int i = 0; i < melds.Count; i++)
                {
                    Meld meld = melds[i];
                    if (meld.Kind != MeldKind.Pon || !meld.IsOpen)
                        continue;

                    int t = meld.Tiles[0];
                    if (counts14[t] <= 0)
                        continue;

                    counts14.CopyTo(after);
                    after[t]--;
                    int shantenAfter = ShantenCalculator.Calculate(after, melds.Count);
                    if (shantenAfter > shantenBefore)
                        continue;

                    var withKan = ReplaceMeld(melds, i, new Meld(MeldKind.Kan, [t, t, t, t], IsOpen: true));
                    if (!PreservesTenpaiEv(counts14, melds, after, withKan, effectiveSeen, evalCtx, ref cachedBestBeforeTenpai))
                        continue;

                    return new KanSuggestion(true, t, IsAnkan: false, $"kakan ({Tiles.Name(t)}) for fu + kandora");
                }
            }
        }

        return new KanSuggestion(false, -1, false, "no profitable kan");
    }

    /// <summary>Answer the nine-terminals-and-honors (kyuushu kyuuhai) prompt: keep only on a strong kokushi start (shanten ≤ 2).</summary>
    public static NineTerminalsSuggestion EvaluateNineTerminals(ReadOnlySpan<int> counts14)
    {
        int kokushiShanten = ShantenCalculator.ThirteenOrphans(counts14);
        return kokushiShanten <= 2
            ? new NineTerminalsSuggestion(false, kokushiShanten, $"keep for kokushi ({kokushiShanten}-shanten)")
            : new NineTerminalsSuggestion(true, kokushiShanten, $"redeal (kokushi {kokushiShanten}-shanten)");
    }

    /// <summary>
    /// Gate yakuhai calls so we don't wreck strong closed hands or lock 3-4 shanten 1,000-pt junk hands
    /// down to 4 tiles with zero defense, while still taking fast high-EV open advances.
    /// </summary>
    private static bool ShouldAcceptYakuhaiCall(
        bool callingYakuhai,
        bool wasClosed,
        int existingMelds,
        int postShanten,
        in ScoredDiscard postSd,
        int dora,
        bool doubleYakuhai,
        bool allLastLead,
        EvalContext ctx,
        bool loose)
    {
        // Calling to tenpai (0-shanten):
        if (postShanten == 0)
        {
            if (postSd.Value <= 0 || postSd.LiveWinTiles <= 0)
                return false;
            if (callingYakuhai || !wasClosed || allLastLead || ctx.Dealer || dora >= 1 || doubleYakuhai)
                return true;
            // Opening a closed hand purely off a concealed yakuhai triplet with 0 dora: require >= 3 live waits or mid/late.
            return postSd.LiveWinTiles >= 3 || ctx.RemainingDraws <= 32;
        }

        // Calling to 1-shanten:
        if (postShanten == 1)
        {
            // Never open a closed hand into a dead 1-shanten (<= 6 ukeire) with 0 dora early.
            if (wasClosed && !callingYakuhai)
            {
                if (allLastLead || dora >= 1 || doubleYakuhai || ctx.Dealer)
                    return postSd.Option.UkeireCount >= 8;
                return postSd.Option.UkeireCount >= 12 || ctx.RemainingDraws <= 28;
            }

            // CallLoose: a 1-shanten yakuhai pon is always fast enough.
            if (callingYakuhai)
                return loose || postSd.Option.UkeireCount >= 8 || dora >= 1 || doubleYakuhai || ctx.Dealer || allLastLead || ctx.RemainingDraws <= 34;

            // Already open, moving 2->1 shanten: avoid stripping to 4 tiles (3rd meld) for tiny ukeire unless valuable.
            if (existingMelds >= 2 && postSd.Option.UkeireCount < 8 && dora == 0 && !doubleYakuhai)
                return false;
            return true;
        }

        // Calling to 2-shanten (from 3-shanten):
        if (postShanten == 2)
        {
            // Avoid opening a 3-shanten 0-dora hand unless it has strong speed/value (double yakuhai, dora, dealer, wide shape, or All-Last lead).
            if (existingMelds >= 2)
                return false; // 3 melds and still 2-shanten = 4 disconnected tiles, defensive suicide
            if (allLastLead || doubleYakuhai || dora >= 2)
                return true;
            if (callingYakuhai)
                return dora >= 1 || ctx.Dealer || (postSd.Option.UkeireCount >= 18 && ctx.RemainingDraws >= 28)
                       || (loose && ctx.RemainingDraws >= 30);
            // Already open (1 meld) advancing 3->2 via chi/pon: only if meaningful value or wide shape.
            return !wasClosed && (dora >= 1 || postSd.Option.UkeireCount >= 16);
        }

        // 3+ shanten after call (4->3): only on double yakuhai + dora or 2+ dora yakuhai pon.
        return callingYakuhai && (doubleYakuhai && dora >= 1 || dora >= 2);
    }

    private static List<ScoredDiscard> FilterKuikae(List<ScoredDiscard> ranked, int forbidA, int forbidB)
    {
        var filtered = new List<ScoredDiscard>(ranked.Count);
        for (int i = 0; i < ranked.Count; i++)
        {
            int t = ranked[i].Option.Tile;
            if (t == forbidA || t == forbidB)
                continue;
            filtered.Add(ranked[i]);
        }
        return filtered;
    }

    private static bool IsLegalRiichiAnkan(ReadOnlySpan<int> counts14, int meldCount, int kanTile, ReadOnlySpan<int> afterKan)
    {
        Span<int> before = stackalloc int[Tiles.TypeCount];
        counts14.CopyTo(before);
        before[kanTile]--;

        Span<int> after = stackalloc int[Tiles.TypeCount];
        afterKan.CopyTo(after);

        for (int w = 0; w < Tiles.TypeCount; w++)
        {
            bool winsBefore = false;
            if (before[w] < 4)
            {
                before[w]++;
                winsBefore = ShantenCalculator.Calculate(before, meldCount) == ShantenCalculator.Complete;
                if (winsBefore && KanTileParticipatesInNonTriplet(before, kanTile))
                {
                    before[w]--;
                    return false;
                }
                before[w]--;
            }

            bool winsAfter = false;
            if (after[w] < 4 && w != kanTile)
            {
                after[w]++;
                winsAfter = ShantenCalculator.Calculate(after, meldCount + 1) == ShantenCalculator.Complete;
                after[w]--;
            }

            if (winsBefore != winsAfter)
                return false;
        }

        return true;
    }

    private static bool KanTileParticipatesInNonTriplet(ReadOnlySpan<int> completeConcealed, int kanTile)
    {
        foreach (Decomposition d in HandDecomposer.Decompose(completeConcealed))
        {
            if (d.HeadTile == kanTile)
                return true;

            foreach (SetBlock s in d.Sets)
            {
                if (s.Kind == BlockKind.Run && kanTile >= s.Tile && kanTile <= s.Tile + 2)
                    return true;
            }
        }

        return false;
    }

    private static bool TryFindYakuhaiCut(
        ReadOnlySpan<int> after,
        IReadOnlyList<Meld> newMelds,
        List<ScoredDiscard> postDiscards,
        int targetShanten,
        EvalContext ctx,
        out ScoredDiscard chosen)
    {
        chosen = default;

        Span<int> hand = stackalloc int[Tiles.TypeCount];
        foreach (ScoredDiscard sd in postDiscards)
        {
            if (sd.Option.Shanten != targetShanten)
                continue;
            if (targetShanten == 0 && sd.Value <= 0)
                continue;

            after.CopyTo(hand);
            hand[sd.Option.Tile]--;
            if (HasYakuhaiSet(hand, newMelds, ctx))
            {
                chosen = sd;
                return true;
            }
        }

        return false;
    }

    private static int[] BuildFallbackSeen(ReadOnlySpan<int> counts, IReadOnlyList<Meld> melds, int extraTile = -1)
    {
        var fallback = new int[Tiles.TypeCount];
        counts.CopyTo(fallback);
        foreach (Meld m in melds)
            foreach (int t in m.Tiles)
                fallback[t]++;
        if (extraTile is >= 0 and < Tiles.TypeCount)
            fallback[extraTile]++;
        for (int t = 0; t < Tiles.TypeCount; t++)
            fallback[t] = Math.Min(fallback[t], 4);
        return fallback;
    }

    private static bool PreservesTenpaiEv(
        ReadOnlySpan<int> counts14,
        IReadOnlyList<Meld> beforeMelds,
        ReadOnlySpan<int> afterKan,
        IReadOnlyList<Meld> withKan,
        int[] effectiveSeen,
        EvalContext ctx,
        ref long? cachedBestBeforeTenpai)
    {
        if (cachedBestBeforeTenpai is null)
        {
            List<ScoredDiscard> beforeRank = DiscardEvaluator.Rank(counts14, beforeMelds, effectiveSeen, ctx);
            long best = 0;
            foreach (ScoredDiscard sd in beforeRank)
            {
                if (sd.Option.Shanten == 0 && sd.Value > best)
                    best = sd.Value;
            }
            cachedBestBeforeTenpai = best;
        }

        Acceptance afterWaits = UkeireCalculator.Accept(afterKan, withKan.Count, effectiveSeen);
        int akaTotal = (ctx.AkaByType is { } aka ? aka.Sum() : 0) + ctx.MeldAka;
        TenpaiSummary afterSummary = DiscardEvaluator.AnalyzeTenpai(afterKan, withKan, afterWaits.Tiles, akaTotal, ctx);
        if (afterSummary.RiichiValue <= 0)
            return false;

        long bestBefore = cachedBestBeforeTenpai.Value;
        return bestBefore <= 0 || afterSummary.RiichiValue >= bestBefore * 85 / 100;
    }

    private static bool TryFindCleanTanyaoCut(
        ReadOnlySpan<int> originalCounts13,
        ReadOnlySpan<int> after,
        IReadOnlyList<Meld> melds,
        List<ScoredDiscard> postDiscards,
        int targetShanten,
        EvalContext ctx,
        EvalContext doraCtx,
        bool allLastLead,
        bool isPon,
        bool loose,
        out int chosenCut,
        out long cutValue,
        out int survivingDora)
    {
        chosenCut = -1;
        cutValue = 0;
        survivingDora = 0;

        // Don't open into a distant 3+ shanten kuitan hand.
        if (targetShanten >= 3)
            return false;

        foreach (Meld m in melds)
            foreach (int t in m.Tiles)
                if (Tiles.IsTerminalOrHonor(t))
                    return false;

        Span<int> hand = stackalloc int[Tiles.TypeCount];

        foreach (ScoredDiscard sd in postDiscards)
        {
            if (sd.Option.Shanten != targetShanten)
                continue;

            after.CopyTo(hand);
            hand[sd.Option.Tile]--;

            int offPlan = 0;
            for (int t = 0; t < Tiles.TypeCount; t++)
                if (Tiles.IsTerminalOrHonor(t))
                    offPlan += hand[t];

            if (offPlan > targetShanten || (targetShanten == 0 && sd.Value <= 0))
                continue;

            int dora = DoraValueAfterCut(originalCounts13, after, melds, sd.Option.Tile, doraCtx, excludeTerminalsAndHonors: true);

            int minDora;
            if (targetShanten == 0)
            {
                // Clean tanyao tenpai: take 0-dora on wide waits (>= 6 live) or dealer/already-open/late/All-Last lead;
                // narrow 4-tile pon-to-tenpai (shanpon) mid-game still requires 2 dora unless dealer/late.
                if (allLastLead
                    || (!isPon && sd.LiveWinTiles >= 6)
                    || (!ctx.Closed && sd.LiveWinTiles >= 4)
                    || (ctx.Dealer && sd.LiveWinTiles >= 6)
                    || (ctx.RemainingDraws <= 24 && sd.LiveWinTiles >= 4))
                    minDora = 0;
                else if (!isPon || sd.LiveWinTiles >= 6 || ctx.Dealer || ctx.RemainingDraws <= 20)
                    minDora = 1;
                else
                    minDora = 2;

                // CallLoose: 0 dora on any 4+ live tenpai.
                if (loose && sd.LiveWinTiles >= 4)
                    minDora = 0;
            }
            else if (targetShanten == 1)
            {
                // Open tanyao 1-shanten: 1 dora on any decent shape (>= 10 ukeire), 0 dora if already open / dealer wide / late wide.
                if ((!ctx.Closed && sd.Option.UkeireCount >= 10)
                    || (allLastLead && sd.Option.UkeireCount >= 10)
                    || (ctx.Dealer && sd.Option.UkeireCount >= 16)
                    || (ctx.RemainingDraws <= 28 && sd.Option.UkeireCount >= 14))
                    minDora = 0;
                else if (sd.Option.UkeireCount >= 10)
                    minDora = 1;
                else
                    minDora = 2;

                // CallLoose: 0 dora on a wide (12+) 1-shanten from mid-game, else 1 dora on 8+ (never stricter than above).
                if (loose)
                {
                    if (sd.Option.UkeireCount >= 12 && ctx.RemainingDraws <= 46)
                        minDora = 0;
                    else if (sd.Option.UkeireCount >= 8)
                        minDora = Math.Min(minDora, 1);
                }
            }
            else
            {
                // 2-shanten kuitan: require 1 dora + wide shape (>= 18) when dealer/open/quick-match, else 2 dora.
                if (sd.Option.UkeireCount < 14 && !allLastLead)
                    continue;
                minDora = (allLastLead || (!ctx.Closed && sd.Option.UkeireCount >= 16) || (ctx.Dealer && sd.Option.UkeireCount >= 18)) ? 1 : 2;
            }

            if (dora >= minDora)
            {
                chosenCut = sd.Option.Tile;
                cutValue = sd.Value;
                survivingDora = dora;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Atozuke (back-calling): call chi/pon while holding a live yakuhai pair (at least 1 copy still unseen)
    /// to reach tenpai (waiting on the yakuhai) or a fast 1-shanten with dora / dealer / mid-game.
    /// </summary>
    private static bool TryFindAtozukeCut(
        ReadOnlySpan<int> originalCounts13,
        ReadOnlySpan<int> after,
        IReadOnlyList<Meld> newMelds,
        List<ScoredDiscard> postDiscards,
        int targetShanten,
        int[] effectiveSeen,
        EvalContext ctx,
        EvalContext doraCtx,
        bool allLastLead,
        out int chosenCut,
        out long cutValue,
        out int yakuhaiTile)
    {
        chosenCut = -1;
        cutValue = 0;
        yakuhaiTile = -1;

        Span<int> hand = stackalloc int[Tiles.TypeCount];
        foreach (ScoredDiscard sd in postDiscards)
        {
            if (sd.Option.Shanten != targetShanten)
                continue;

            after.CopyTo(hand);
            hand[sd.Option.Tile]--;

            int bestPair = -1;
            int liveCopies = 0;
            for (int t = 27; t < Tiles.TypeCount; t++)
            {
                if (hand[t] != 2 || !IsYakuhai(t, ctx))
                    continue;
                int rem = Math.Max(0, 4 - effectiveSeen[t]);
                if (rem > liveCopies)
                {
                    liveCopies = rem;
                    bestPair = t;
                }
            }

            if (bestPair < 0 || liveCopies <= 0)
                continue;

            int dora = DoraValueAfterCut(originalCounts13, after, newMelds, sd.Option.Tile, doraCtx, excludeTerminalsAndHonors: false);

            if (targetShanten == 0)
            {
                // At tenpai (bakku): ensure the live yakuhai pair tile is actually one of our winning waits with positive EV!
                if (sd.Value <= 0 || sd.Tenpai is not { Waits: { } waits })
                    continue;
                bool waitsOnYakuhai = false;
                foreach (WaitDetail w in waits)
                    if (w.Tile == bestPair && w.Remaining > 0 && w.RonPoints > 0)
                        waitsOnYakuhai = true;
                if (!waitsOnYakuhai)
                    continue;

                // Take bakku tenpai if we have real value/speed justification (dora, dealer, already open, late, or All-Last lead);
                // avoid opening a closed 0-dora non-dealer hand early for a pure 2-tile katagari wait.
                if (dora >= 1 || ctx.Dealer || !ctx.Closed || allLastLead || ctx.RemainingDraws <= 24)
                {
                    chosenCut = sd.Option.Tile;
                    cutValue = sd.Value;
                    yakuhaiTile = bestPair;
                    return true;
                }
            }
            else if (targetShanten == 1)
            {
                // 1-shanten atozuke: require 2 live copies of the yakuhai (so pon/draw is realistic) + strong value/speed.
                if (liveCopies >= 2 && sd.Option.UkeireCount >= 10 && (dora >= 1 || ctx.Dealer || !ctx.Closed || allLastLead || ctx.RemainingDraws <= 32))
                {
                    chosenCut = sd.Option.Tile;
                    cutValue = sd.Value;
                    yakuhaiTile = bestPair;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryFindFlushCut(
        ReadOnlySpan<int> after,
        IReadOnlyList<Meld> melds,
        List<ScoredDiscard> postDiscards,
        int targetShanten,
        out int chosenCut,
        out bool chinitsu,
        out long cutValue)
    {
        chosenCut = -1;
        chinitsu = false;
        cutValue = 0;

        int meldSuit = -1;
        bool meldHasHonors = false;
        foreach (Meld m in melds)
        {
            foreach (int t in m.Tiles)
            {
                if (Tiles.IsHonor(t))
                {
                    meldHasHonors = true;
                }
                else
                {
                    int s = (int)Tiles.SuitOf(t);
                    if (meldSuit >= 0 && meldSuit != s)
                        return false;
                    meldSuit = s;
                }
            }
        }

        Span<int> hand = stackalloc int[Tiles.TypeCount];
        foreach (ScoredDiscard sd in postDiscards)
        {
            if (sd.Option.Shanten != targetShanten)
                continue;
            if (targetShanten == 0 && sd.Value <= 0)
                continue;

            after.CopyTo(hand);
            hand[sd.Option.Tile]--;

            int suit = meldSuit;
            bool hasHonors = meldHasHonors;
            bool multiSuit = false;

            for (int t = 0; t < Tiles.TypeCount; t++)
            {
                if (hand[t] == 0)
                    continue;
                if (Tiles.IsHonor(t))
                {
                    hasHonors = true;
                }
                else
                {
                    int s = (int)Tiles.SuitOf(t);
                    if (suit >= 0 && suit != s)
                    {
                        multiSuit = true;
                        break;
                    }
                    suit = s;
                }
            }

            if (!multiSuit && suit >= 0)
            {
                chosenCut = sd.Option.Tile;
                chinitsu = !hasHonors;
                cutValue = sd.Value;
                return true;
            }
        }

        return false;
    }

    private static int BestDiscardShanten(ReadOnlySpan<int> counts14, int meldCount)
    {
        Span<int> work = stackalloc int[Tiles.TypeCount];
        counts14.CopyTo(work);
        int best = int.MaxValue;
        for (int d = 0; d < Tiles.TypeCount; d++)
        {
            if (work[d] == 0)
                continue;
            work[d]--;
            best = Math.Min(best, ShantenCalculator.Calculate(work, meldCount));
            work[d]++;
        }
        return best;
    }

    private static List<Meld> AppendMeld(IReadOnlyList<Meld> existing, Meld added)
    {
        var list = new List<Meld>(existing.Count + 1);
        list.AddRange(existing);
        list.Add(added);
        return list;
    }

    private static List<Meld> ReplaceMeld(IReadOnlyList<Meld> existing, int index, Meld replacement)
    {
        var list = new List<Meld>(existing.Count);
        for (int i = 0; i < existing.Count; i++)
            list.Add(i == index ? replacement : existing[i]);
        return list;
    }

    private static bool IsYakuhai(int tile, EvalContext ctx)
        => tile >= 31
           || (ctx.SeatWind is >= 0 and <= 3 && tile == 27 + ctx.SeatWind)
           || (ctx.RoundWind is >= 0 and <= 3 && tile == 27 + ctx.RoundWind);

    private static bool IsDoubleYakuhai(int tile, EvalContext ctx)
        => ctx.SeatWind is >= 0 and <= 3
           && ctx.RoundWind is >= 0 and <= 3
           && ctx.SeatWind == ctx.RoundWind
           && tile == 27 + ctx.SeatWind;

    private static int CountYakuhaiTriplets(ReadOnlySpan<int> after, IReadOnlyList<Meld> melds, int cutTile, EvalContext ctx)
    {
        int count = 0;
        foreach (Meld meld in melds)
            if (meld.Kind != MeldKind.Chii && IsYakuhai(meld.Tiles[0], ctx))
                count += IsDoubleYakuhai(meld.Tiles[0], ctx) ? 2 : 1;

        for (int t = 27; t < Tiles.TypeCount; t++)
        {
            int rem = after[t] - (cutTile == t ? 1 : 0);
            if (rem >= 3 && IsYakuhai(t, ctx))
                count += IsDoubleYakuhai(t, ctx) ? 2 : 1;
        }
        return count;
    }

    private static bool HasYakuhaiSet(ReadOnlySpan<int> counts13, IReadOnlyList<Meld> melds, EvalContext ctx)
    {
        foreach (Meld meld in melds)
            if (meld.Kind != MeldKind.Chii && IsYakuhai(meld.Tiles[0], ctx))
                return true;

        for (int t = 27; t < Tiles.TypeCount; t++)
            if (counts13[t] >= 3 && IsYakuhai(t, ctx))
                return true;

        return false;
    }

    private static int DoraValueAfterCut(
        ReadOnlySpan<int> originalCounts13,
        ReadOnlySpan<int> afterMeld,
        IReadOnlyList<Meld> newMelds,
        int cutTile,
        EvalContext ctx,
        bool excludeTerminalsAndHonors)
    {
        int value = ctx.MeldAka;

        if (ctx.AkaByType is { } aka)
        {
            for (int t = 0; t < Tiles.TypeCount && t < aka.Count; t++)
            {
                if (aka[t] <= 0)
                    continue;
                int remainingOwned = originalCounts13[t] - (cutTile == t ? 1 : 0);
                value += Math.Min(aka[t], Math.Max(0, remainingOwned));
            }
        }

        if (ctx.DoraIndicators is { } indicators)
        {
            foreach (int indicator in indicators)
            {
                int dora = YakuCalculator.DoraFromIndicator(indicator);
                if (excludeTerminalsAndHonors && Tiles.IsTerminalOrHonor(dora))
                    continue;

                value += Math.Max(0, afterMeld[dora] - (cutTile == dora ? 1 : 0));
                foreach (Meld meld in newMelds)
                    foreach (int t in meld.Tiles)
                        if (t == dora)
                            value++;
            }
        }

        return value;
    }
}
