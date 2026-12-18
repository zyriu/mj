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

/// <summary>
/// Evaluates call opportunities (pon, chi, self-kan, nine-terminals redeal) under Doman Mahjong rules.
/// Respects table kuitan setting, validated seat/round winds, opponent riichi threats, and guarantees
/// that open calls preserve an actual yaku path (yakuhai, valid kuitan tanyao, or flush).
/// </summary>
public static class CallPolicy
{
    public static bool ShouldPon(
        ReadOnlySpan<int> counts13, IReadOnlyList<Meld>? melds, int tile, EvalContext ctx, bool opponentRiichi, int[]? seen = null)
        => EvaluatePon(counts13, melds, tile, ctx, opponentRiichi, seen).Take;

    public static PonSuggestion EvaluatePon(
        ReadOnlySpan<int> counts13, IReadOnlyList<Meld>? melds, int tile, EvalContext ctx, bool opponentRiichi, int[]? seen = null)
    {
        if (tile < 0 || tile >= Tiles.TypeCount || counts13[tile] < 2 || opponentRiichi)
            return new PonSuggestion(false, -1, 8, opponentRiichi ? "avoid opening into riichi" : "cannot pon");

        melds ??= Array.Empty<Meld>();
        int current = ShantenCalculator.Calculate(counts13, melds.Count);

        Span<int> after = stackalloc int[Tiles.TypeCount];
        counts13.CopyTo(after);
        after[tile] -= 2;

        var newMelds = AppendMeld(melds, new Meld(MeldKind.Pon, [tile, tile, tile]));
        EvalContext openCtx = ctx with { Closed = false };
        int[] effectiveSeen = seen ?? BuildFallbackSeen(counts13, melds, tile);

        List<ScoredDiscard> postDiscards = DiscardEvaluator.Rank(after, newMelds, effectiveSeen, openCtx);
        if (postDiscards.Count == 0)
            return new PonSuggestion(false, -1, current, "no post-pon discard");

        int bestShanten = postDiscards[0].Option.Shanten;
        int bestCut = postDiscards[0].Option.Tile;
        if (bestShanten >= current)
            return new PonSuggestion(false, bestCut, bestShanten, "does not advance shanten");

        if (IsYakuhai(tile, ctx) && TryFindYakuhaiCut(after, newMelds, postDiscards, bestShanten, ctx, out int yakuCut, out long yakuVal))
            return new PonSuggestion(true, yakuCut, bestShanten, $"yakuhai pon ({Tiles.Name(tile)})", yakuVal);

        if (TryFindYakuhaiCut(after, newMelds, postDiscards, bestShanten, ctx, out int securedCut, out long securedVal))
            return new PonSuggestion(true, securedCut, bestShanten, "advances with secured yakuhai", securedVal);

        // Valid open tanyao route: kuitan must be ON, tile must be a simple, existing melds must contain
        // no terminals/honors, and a shanten-advancing cut must keep off-plan tiles within `bestShanten`
        // while retaining enough non-terminal/honor dora after the cut.
        if (ctx.Kuitan && Tiles.IsNumber(tile) && !Tiles.IsTerminal(tile))
        {
            int minDora = bestShanten == 0 && ctx.RemainingDraws <= 20 ? 1 : 2;
            if (TryFindCleanTanyaoCut(counts13, after, newMelds, postDiscards, bestShanten, ctx, minDora,
                    out int tanyaoCut, out long tanyaoVal, out int dora))
            {
                return new PonSuggestion(true, tanyaoCut, bestShanten, $"kuitan pon ({dora} dora)", tanyaoVal);
            }
        }

        // Flush route (honitsu / chinitsu): advancing to <= 1 shanten with zero off-suit tiles after discard.
        if (bestShanten <= 1 && TryFindFlushCut(after, newMelds, postDiscards, bestShanten, out int flushCut, out bool chinitsu, out long flushVal))
        {
            int flushDora = DoraValueAfterCut(counts13, after, newMelds, flushCut, ctx, excludeTerminalsAndHonors: false);
            if (bestShanten == 0 || flushDora >= 1 || chinitsu)
                return new PonSuggestion(true, flushCut, bestShanten, chinitsu ? "chinitsu pon" : "honitsu pon", flushVal);
        }

        return new PonSuggestion(false, bestCut, bestShanten, "no viable open yaku");
    }

    /// <summary>
    /// Evaluate whether to chi kamicha's discard <paramref name="tile"/>, choosing the highest-EV legal
    /// sequence combination when multiple shapes exist (e.g. 23 vs 35 vs 56 on a 4).
    /// </summary>
    public static ChiSuggestion EvaluateChi(
        ReadOnlySpan<int> counts13, IReadOnlyList<Meld>? melds, int tile, EvalContext ctx, bool opponentRiichi, int[]? seen = null)
    {
        if (opponentRiichi || !Tiles.IsNumber(tile))
            return new ChiSuggestion(false, -1, -1, -1, 8, opponentRiichi ? "avoid opening into riichi" : "cannot chi");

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

        EvalContext openCtx = ctx with { Closed = false };
        int[] effectiveSeen = seen ?? BuildFallbackSeen(counts13, melds, tile);

        ChiSuggestion best = new(false, -1, -1, -1, current, "no viable open yaku");
        long bestScore = long.MinValue;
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

            List<ScoredDiscard> postDiscards = DiscardEvaluator.Rank(after, newMelds, effectiveSeen, openCtx);
            if (postDiscards.Count == 0)
                continue;

            int postShanten = postDiscards[0].Option.Shanten;
            if (postShanten >= current)
                continue;

            int chosenCut = -1;
            string? reason = null;
            long score = postDiscards[0].Value;

            if (TryFindYakuhaiCut(after, newMelds, postDiscards, postShanten, ctx, out int yakuhaiCut, out long yakuhaiVal))
            {
                chosenCut = yakuhaiCut;
                score = yakuhaiVal;
                reason = "advances with secured yakuhai";
            }

            if (chosenCut < 0 && ctx.Kuitan && !Tiles.IsTerminal(meldTiles[0]) && !Tiles.IsTerminal(meldTiles[2]))
            {
                int minDora = postShanten == 0 ? 1 : 2;
                if (TryFindCleanTanyaoCut(counts13, after, newMelds, postDiscards, postShanten, ctx, minDora,
                        out int tanyaoCut, out long tanyaoVal, out int dora))
                {
                    chosenCut = tanyaoCut;
                    score = tanyaoVal;
                    reason = $"kuitan chi ({dora} dora)";
                }
            }

            if (chosenCut < 0 && postShanten <= 1 && TryFindFlushCut(after, newMelds, postDiscards, postShanten, out int flushCut, out bool chinitsu, out long flushVal))
            {
                int flushDora = DoraValueAfterCut(counts13, after, newMelds, flushCut, ctx, excludeTerminalsAndHonors: false);
                if (postShanten == 0 || flushDora >= 1 || chinitsu)
                {
                    chosenCut = flushCut;
                    score = flushVal;
                    reason = chinitsu ? "chinitsu chi" : "honitsu chi";
                }
            }

            if (chosenCut < 0 || reason is null)
                continue;

            // Prefer lower shanten first, then higher EV score.
            if (!best.Take || postShanten < best.ResultingShanten || (postShanten == best.ResultingShanten && score > bestScore))
            {
                best = new ChiSuggestion(true, a, b, chosenCut, postShanten, reason, score);
                bestScore = score;
            }
        }

        return best;
    }

    /// <summary>
    /// Evaluate self-kan opportunities (concealed ankan from 4 in hand, or added kakan onto an open pon).
    /// Declines into opponent riichi (avoids feeding kandora and chankan) and late in the wall.
    /// </summary>
    public static KanSuggestion EvaluateSelfKan(
        ReadOnlySpan<int> counts14,
        IReadOnlyList<Meld>? melds,
        EvalContext ctx,
        bool opponentRiichi,
        bool ownRiichi,
        int[]? seen = null,
        int drawnTile = -1)
    {
        if (opponentRiichi)
            return new KanSuggestion(false, -1, false, "avoid kan into opponent riichi");
        if (ctx.RemainingDraws < 8)
            return new KanSuggestion(false, -1, false, "too late in wall for kan");

        melds ??= Array.Empty<Meld>();
        bool isClosed = ctx.Closed && melds.All(m => !m.IsOpen);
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
                // Under riichi, only the drawn tile may be ankan'd, and only when waits and block structure remain unchanged.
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

            counts14.CopyTo(after);
            after[t] -= 4;
            int shantenAfter = ShantenCalculator.Calculate(after, melds.Count + 1);

            if (shantenAfter > shantenBefore)
                continue; // ankan breaks a sequence and worsens shanten

            // Avoid destroying tenpai value (e.g., breaking pinfu/ryanmen into a worse wait) or kanning a dead/yakuless tenpai.
            if (shantenBefore == 0)
            {
                var withKan = AppendMeld(melds, new Meld(MeldKind.Kan, [t, t, t, t], IsOpen: false));
                if (!PreservesTenpaiEv(counts14, melds, after, withKan, effectiveSeen, evalCtx, ref cachedBestBeforeTenpai))
                    continue;
            }

            return new KanSuggestion(true, t, IsAnkan: true, $"ankan ({Tiles.Name(t)}) keeps shanten + adds fu/kandora");
        }

        // 2. Added kan (kakan): 1 copy in concealed hand matching an open pon.
        if (!ownRiichi)
        {
            int shantenBefore = BestDiscardShanten(counts14, melds.Count);
            if (shantenBefore <= 1)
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

                    if (shantenBefore == 0)
                    {
                        var withKan = ReplaceMeld(melds, i, new Meld(MeldKind.Kan, [t, t, t, t], IsOpen: true));
                        if (!PreservesTenpaiEv(counts14, melds, after, withKan, effectiveSeen, evalCtx, ref cachedBestBeforeTenpai))
                            continue;
                    }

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
    /// Under riichi, an ankan is legal only when it preserves both the exact winning-tile set and
    /// every possible block decomposition (i.e. <paramref name="kanTile"/> cannot be part of a head
    /// or run in any valid standard decomposition of any winning tile).
    /// </summary>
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
        out int chosenCut,
        out long cutValue)
    {
        chosenCut = -1;
        cutValue = 0;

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
                chosenCut = sd.Option.Tile;
                cutValue = sd.Value;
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
        int minDora,
        out int chosenCut,
        out long cutValue,
        out int survivingDora)
    {
        chosenCut = -1;
        cutValue = 0;
        survivingDora = 0;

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

            // At tenpai (targetShanten == 0), require 0 terminals/honors left AND positive tenpai EV.
            if (offPlan > targetShanten || (targetShanten == 0 && sd.Value <= 0))
                continue;

            int dora = DoraValueAfterCut(originalCounts13, after, melds, sd.Option.Tile, ctx, excludeTerminalsAndHonors: true);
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

        // Determine if melds already lock into a single number suit (and whether honors are present).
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
