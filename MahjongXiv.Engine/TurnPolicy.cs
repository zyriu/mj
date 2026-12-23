namespace MahjongXiv.Engine;

/// <summary>Everything the turn policy needs to pick a discard, evaluate defense, and decide on riichi vs dama.</summary>
public sealed record TurnInput
{
    public required int[] Counts14 { get; init; }
    public IReadOnlyList<Meld> Melds { get; init; } = Array.Empty<Meld>();
    public int[]? Seen { get; init; }
    public required EvalContext Context { get; init; }

    /// <summary>Structured threats (declared riichi and open-hand furo threats). Preferred over <see cref="ThreatRivers"/>.</summary>
    public IReadOnlyList<ThreatInfo>? Threats { get; init; }

    /// <summary>Legacy raw riichi threat rivers; used when <see cref="Threats"/> is null.</summary>
    public IReadOnlyList<IReadOnlyList<int>> ThreatRivers { get; init; } = Array.Empty<IReadOnlyList<int>>();

    public IReadOnlyList<int> OwnRiver { get; init; } = Array.Empty<int>();

    /// <summary>The three opponents' discard rivers (any order). Used for multi-opponent safety; may be empty.</summary>
    public IReadOnlyList<IReadOnlyList<int>> AllOpponentRivers { get; init; } = Array.Empty<IReadOnlyList<int>>();

    /// <summary>Whether riichi can legally be declared this turn (button offered / wall and points allow).</summary>
    public bool RiichiAvailable { get; init; } = true;

    public EvalOptions Options { get; init; } = EvalOptions.Default;
}

/// <summary>A single candidate discard annotated with value, defense assessment, and furiten state.</summary>
public readonly record struct EvaluatedOption(
    ScoredDiscard Scored,
    DangerAssessment Danger,
    bool IsFuriten);

public readonly record struct TurnDecision(
    int Discard,
    bool DeclareRiichi,
    string Reason,
    bool IsFold = false,
    bool IsDama = false,
    int DiscardDanger = 0,
    string DangerTag = "",
    IReadOnlyList<EvaluatedOption>? Alternatives = null);

/// <summary>
/// Full discard-turn policy shared by the live advisor and offline simulator:
/// value-ranked discards (with shanten-scaled lookahead, fu/han tenpai EV, ura/ippatsu expectation,
/// and sakigiri), calibrated EV push/fold against both riichi and open-hand (furo) threats,
/// chasing-riichi vs dama comparison, score/placement awareness, and exact river furiten avoidance.
/// </summary>
public static class TurnPolicy
{
    public static TurnDecision Decide(TurnInput input)
    {
        bool canRiichi = input.RiichiAvailable && input.Context.Closed && input.Context.RemainingDraws >= 4;
        EvalContext evalCtx = input.Context.CanRiichi == canRiichi
            ? input.Context
            : input.Context with { CanRiichi = canRiichi };

        List<ScoredDiscard> ranked = DiscardEvaluator.Rank(
            input.Counts14, input.Melds, input.Seen, evalCtx, input.Options, input.OwnRiver);
        if (ranked.Count == 0)
            return new TurnDecision(-1, false, "no legal discard");

        IReadOnlyList<ThreatInfo> threats = ResolveThreats(input);
        int[] seen = input.Seen ?? input.Counts14;

        var evaluated = new EvaluatedOption[ranked.Count];
        for (int i = 0; i < ranked.Count; i++)
        {
            ScoredDiscard scored = ranked[i];
            DangerAssessment danger = threats.Count > 0
                ? DangerCalculator.Assess(
                    scored.Option.Tile,
                    threats,
                    seen,
                    input.Context.RoundWind,
                    input.Context.DoraIndicators,
                    input.Context.RemainingDraws,
                    input.Options.DangerRefine,
                    input.Options.OpenThreatYaku)
                : default;
            bool furiten = scored.Option.Shanten == 0
                && IsFuriten(input.Counts14, scored.Option.Tile, input.Melds.Count, input.OwnRiver);
            evaluated[i] = new EvaluatedOption(scored, danger, furiten);
        }

        // Start from the best offensive cut; dodge furiten when a clean tenpai has competitive EV.
        int chosenIdx = 0;
        string baseReason = "best value";

        if (evaluated[0].Scored.Option.Shanten == 0 && evaluated[0].IsFuriten)
        {
            long furitenVal = evaluated[0].Scored.Value;
            for (int i = 1; i < evaluated.Length; i++)
            {
                if (evaluated[i].Scored.Option.Shanten != 0)
                    break;
                // Only switch off a furiten wait if the clean wait has positive EV and isn't vastly weaker (e.g. 1-tile 1000 vs 12-tile mangan).
                if (!evaluated[i].IsFuriten && evaluated[i].Scored.Value > 0 && evaluated[i].Scored.Value >= furitenVal * 45 / 100)
                {
                    chosenIdx = i;
                    baseReason = $"furiten dodge (cut {Tiles.Name(evaluated[i].Scored.Option.Tile)})";
                    break;
                }
            }
        }

        if (threats.Count > 0)
            return DecideUnderThreat(evaluated, chosenIdx, baseReason, threats, input);

        int lateIdx = LateDefensiveCutIndex(evaluated, input, seen);
        if (lateIdx >= 0)
            return Finish(evaluated[lateIdx], input, "late defensive cut", isFold: false, evaluated);

        return Finish(evaluated[chosenIdx], input, baseReason, isFold: false, evaluated);
    }

    /// <summary>Draws left at or below which <see cref="EvalOptions.DamaAwareness"/> applies.</summary>
    private const int DamaAwarenessMaxDraws = 12; // spec: 20; narrowed by gate retune 1

    /// <summary>
    /// <see cref="EvalOptions.DamaAwareness"/>: late, undeclared, with a hopeless hand (best shanten ≥ 2),
    /// the index of the discard with the lowest generic danger against all opponents among cuts that lose at
    /// most one shanten (ties keep value order); -1 when the rule does not apply.
    /// </summary>
    private static int LateDefensiveCutIndex(EvaluatedOption[] evaluated, TurnInput input, int[] seen)
    {
        if (!input.Options.DamaAwareness
            || input.Context.RemainingDraws > DamaAwarenessMaxDraws
            || input.AllOpponentRivers.Count == 0)
            return -1;

        int bestShanten = int.MaxValue;
        foreach (EvaluatedOption e in evaluated)
            bestShanten = Math.Min(bestShanten, e.Scored.Option.Shanten);
        if (bestShanten < 2)
            return -1;

        int bestIdx = -1;
        double bestDanger = double.MaxValue;
        for (int i = 0; i < evaluated.Length; i++)
        {
            if (evaluated[i].Scored.Option.Shanten > bestShanten + 1)
                continue;
            double danger = GenericDanger(evaluated[i].Scored.Option.Tile, input, seen);
            if (danger < bestDanger)
            {
                bestDanger = danger;
                bestIdx = i;
            }
        }

        return bestIdx;
    }

    /// <summary>Rank-based danger of a tile against undeclared opponents, scaled by dora and by how many opponents it is not safe against.</summary>
    private static double GenericDanger(int tile, TurnInput input, int[] seen)
    {
        double baseDanger;
        if (Tiles.IsHonor(tile))
            baseDanger = seen[tile] >= 3 ? 0.2 : seen[tile] == 2 ? 1.0 : 2.0;
        else
        {
            baseDanger = Tiles.Rank(tile) switch
            {
                1 or 9 => 1.0,
                2 or 8 => 1.5,
                3 or 7 => 2.0,
                _ => 3.0,
            };
        }

        bool isDora = false;
        if (input.Context.DoraIndicators is { } indicators)
        {
            foreach (int ind in indicators)
            {
                if (ind >= 0 && YakuCalculator.DoraFromIndicator(ind) == tile)
                {
                    isDora = true;
                    break;
                }
            }
        }

        return baseDanger * (isDora ? 2.0 : 1.0) * UnsafeOpponentCount(tile, input.AllOpponentRivers, seen);
    }

    private static TurnDecision DecideUnderThreat(
        EvaluatedOption[] evaluated,
        int offensiveIdx,
        string baseReason,
        IReadOnlyList<ThreatInfo> threats,
        TurnInput input)
    {
        bool anyRiichi = false;
        bool anyHardThreat = false;
        int hardThreatCount = 0;
        for (int i = 0; i < threats.Count; i++)
        {
            if (threats[i].IsRiichi)
                anyRiichi = true;
            if (threats[i].IsHardThreat)
            {
                anyHardThreat = true;
                hardThreatCount++;
            }
        }

        int safestIdx = SelectBestFoldIndex(evaluated, input, input.Seen ?? input.Counts14);
        EvaluatedOption offensive = evaluated[offensiveIdx];
        EvaluatedOption safest = evaluated[safestIdx];

        if (!input.Options.SmartPushFold)
        {
            if (anyRiichi)
            {
                if (offensive.Scored.Option.Shanten >= 1)
                    return Fold(safest, evaluated);
                return Finish(offensive, input, baseReason, isFold: false, evaluated);
            }
            return Finish(offensive, input, baseReason, isFold: false, evaluated);
        }

        bool useU = input.Options.PlacementEv;
        double riskAversion = useU ? 1.0 : ComputeRiskAversion(input.Context, input.Options);

        // Soft open-hand threats only (e.g., an early 1-meld opponent with no flush/dora signal):
        // weave around dangerous cuts (mawashidachi) without prematurely bailing out of playable hands.
        if (!anyHardThreat)
            return DecideUnderSoftOpenThreat(evaluated, offensiveIdx, safestIdx, baseReason, riskAversion, input);

        // 2+ shanten against a hard threat (Riichi, 3-meld, flush, or dangerous 2-meld): fold.
        if (offensive.Scored.Option.Shanten >= 2)
            return Fold(safest, evaluated, anyRiichi ? "fold vs riichi" : "fold vs open threat");

        // 1-shanten against a hard threat: check ALL 1-shanten cuts for a safe genbutsu/pass-through cut,
        // or a wide high-value 1-shanten pushing a low-risk tile.
        if (offensive.Scored.Option.Shanten == 1)
        {
            int bestSafeOne = -1;
            int bestPushOne = -1;
            double bestPushScore = double.NegativeInfinity;
            int minHighValue = input.Context.Dealer ? 10500 : 7600;

            for (int i = 0; i < evaluated.Length; i++)
            {
                EvaluatedOption cand = evaluated[i];
                if (cand.Scored.Option.Shanten != 1)
                    continue;

                if (cand.Danger.Score == 0 && cand.Scored.Option.UkeireCount >= 6 && cand.Scored.AvgWinPoints > 0)
                {
                    bestSafeOne = i;
                    break; // evaluated is sorted best offensive value first
                }

                if (hardThreatCount == 1
                    && input.Context.RemainingDraws >= 16
                    && cand.Scored.Option.UkeireCount >= 12
                    && cand.Scored.AvgWinPoints >= minHighValue
                    && cand.Danger.ExpectedLoss * riskAversion <= 420.0
                    && cand.Danger.Score <= 32)
                {
                    double s = cand.Scored.Option.UkeireCount * 40.0 - cand.Danger.ExpectedLoss * riskAversion;
                    if (s > bestPushScore)
                    {
                        bestPushScore = s;
                        bestPushOne = i;
                    }
                }
            }

            if (bestSafeOne >= 0)
            {
                EvaluatedOption safeOne = evaluated[bestSafeOne];
                return Finish(safeOne, input, $"safe 1-shanten ({safeOne.Danger.Tag})", isFold: false, evaluated);
            }

            if (input.Options.OneShantenPushEv)
            {
                int pushIdx = SelectOneShantenPushByUtility(evaluated, safest, hardThreatCount, threats, input);
                if (pushIdx >= 0)
                {
                    EvaluatedOption pushOne = evaluated[pushIdx];
                    return Finish(pushOne, input, $"push 1-shanten ({pushOne.Danger.Tag}, danger {pushOne.Danger.Score}) [U]", isFold: false, evaluated);
                }
            }
            else if (bestPushOne >= 0)
            {
                EvaluatedOption pushOne = evaluated[bestPushOne];
                return Finish(pushOne, input, $"push high-value 1-shanten ({pushOne.Danger.Tag}, danger {pushOne.Danger.Score})", isFold: false, evaluated);
            }

            return Fold(safest, evaluated, anyRiichi ? "fold 1-shanten vs riichi" : "fold 1-shanten vs open threat");
        }

        // Tenpai (shanten == 0) against a hard threat:
        // Yakuless or 0-live-wait tenpai: only hold safe keiten near exhaustive draw; otherwise fold.
        if (offensive.Scored.Value <= 0)
        {
            if (input.Context.RemainingDraws <= 10)
            {
                int safeKeiten = FindSafeTenpai(evaluated, maxDanger: 14);
                if (safeKeiten >= 0)
                    return Finish(evaluated[safeKeiten], input, $"safe keiten ({evaluated[safeKeiten].Danger.Tag})", isFold: false, evaluated, forceRiichi: false);
            }

            return Fold(safest, evaluated, anyRiichi ? "fold yakuless tenpai vs riichi" : "fold yakuless tenpai");
        }

        if (useU)
            return DecideTenpaiByUtility(evaluated, offensiveIdx, safest, anyRiichi, threats, input);

        // Evaluate EVERY live tenpai cut under BOTH dama and chasing-riichi (when legal) so we never
        // auto-lock into a suicidal chasing riichi on a safe cut when staying dama is higher EV.
        int bestTenpaiIdx = offensiveIdx;
        bool bestWillRiichi = false;
        double bestPushEv = double.NegativeInfinity;

        bool legalRiichi = input.RiichiAvailable
            && input.Context.Closed
            && input.Context.RemainingDraws >= 4;

        for (int i = 0; i < evaluated.Length; i++)
        {
            EvaluatedOption cand = evaluated[i];
            if (cand.Scored.Option.Shanten != 0 || cand.Scored.Value <= 0)
                continue;

            // Option 1: Stay dama (or open push). Always legal; allows folding on future turns if a dangerous tile is drawn.
            double damaEv = EstimateTenpaiPushEv(
                cand, threats, input.Context, willRiichi: false, riskAversion);
            if (damaEv > bestPushEv)
            {
                bestPushEv = damaEv;
                bestTenpaiIdx = i;
                bestWillRiichi = false;
            }

            // Option 2: Declare chasing riichi (if closed & legal & not yakuman/haneman dama).
            if (legalRiichi && cand.Scored.Tenpai is { AnyDamaYakuman: false } tp && tp.LiveWinTiles > 0)
            {
                int haneman = input.Context.Dealer ? 18000 : 12000;
                bool keepBigDama = tp.DamaLiveWinTiles == tp.LiveWinTiles && tp.DamaAvgPoints >= haneman;
                bool viableRiichi = !keepBigDama && tp.LiveWinTiles >= 2 && (!cand.IsFuriten || tp.LiveWinTiles >= 5);
                if (viableRiichi)
                {
                    double riichiEv = EstimateTenpaiPushEv(
                        cand, threats, input.Context, willRiichi: true, riskAversion);
                    if (riichiEv > bestPushEv)
                    {
                        bestPushEv = riichiEv;
                        bestTenpaiIdx = i;
                        bestWillRiichi = true;
                    }
                }
            }
        }

        EvaluatedOption chosen = evaluated[bestTenpaiIdx];

        // Expected point drain when folding (opponent tsumo share + exhaustive-draw noten penalty).
        double foldDrain = EstimateFoldDrain(threats, input.Context.RemainingDraws, riskAversion);
        double foldBaseline = -safest.Danger.ExpectedLoss * riskAversion - foldDrain;

        // Safe cut (genbutsu / pass-through / dead honor / no-chance) on a live tenpai: always stay tenpai,
        // using whichever of dama or chasing-riichi had higher EV!
        if (chosen.Danger.Score <= 12)
        {
            return Finish(
                chosen,
                input,
                $"push tenpai ({chosen.Danger.Tag})",
                isFold: false,
                evaluated,
                forceRiichi: bestWillRiichi);
        }

        if (bestPushEv >= foldBaseline)
        {
            string vsLabel = anyRiichi ? "riichi" : "open threat";
            return Finish(
                chosen,
                input,
                $"push tenpai vs {vsLabel} ({chosen.Danger.Tag}, danger {chosen.Danger.Score})",
                isFold: false,
                evaluated,
                forceRiichi: bestWillRiichi);
        }

        return Fold(safest, evaluated, anyRiichi ? "fold weak tenpai vs riichi" : "fold weak tenpai vs open threat");
    }

    private static TurnDecision DecideUnderSoftOpenThreat(
        EvaluatedOption[] evaluated,
        int offensiveIdx,
        int safestIdx,
        string baseReason,
        double riskAversion,
        TurnInput input)
    {
        EvaluatedOption offensive = evaluated[offensiveIdx];

        // Late hopeless hand (3+ shanten) facing rising open-hand danger: fold safely instead of dealing in.
        if (offensive.Scored.Option.Shanten >= 3
            && input.Context.RemainingDraws <= 24
            && offensive.Danger.ExpectedLoss * riskAversion >= 260.0)
        {
            return Fold(evaluated[safestIdx], evaluated, "fold slow hand vs open opponent");
        }

        // Otherwise weave (mawashidachi): if the top cut is noticeably dangerous while a same-shanten cut is much safer
        // with comparable efficiency, take the safer cut.
        // A hand two or more steps from ready rarely wins against an opponent who is already calling, so it
        // gives up efficiency for safety at half the expected loss a nearly ready hand accepts.
        // Retune after the first gate (zq -0.83, zf -0.76 for every soft threat): only against an open hand
        // that is visibly expensive (6,000+ with its secured yaku and dora), where the trade is clearest.
        bool expensiveOpen = false;
        if (input.Options.SoftThreatWeave && offensive.Scored.Option.Shanten >= 2 && input.Threats is { } softThreats)
        {
            foreach (ThreatInfo t in softThreats)
                if (!t.IsRiichi && t.OpenLossWithSecuredYaku(input.Context.RoundWind) >= 6000)
                    expensiveOpen = true;
        }
        double weaveFrom = expensiveOpen ? 110.0 : 240.0;
        if (offensive.Danger.ExpectedLoss * riskAversion >= weaveFrom)
        {
            int targetShanten = offensive.Scored.Option.Shanten;
            int bestIdx = offensiveIdx;
            double bestNet = double.NegativeInfinity;
            long maxVal = Math.Max(1, offensive.Scored.Value);

            for (int i = 0; i < evaluated.Length; i++)
            {
                EvaluatedOption cand = evaluated[i];
                if (cand.Scored.Option.Shanten != targetShanten)
                    continue;
                if (targetShanten == 0 && cand.Scored.Value <= 0)
                    continue;

                double valueRatio = (double)cand.Scored.Value / maxVal;
                double net = valueRatio * 1200.0 - cand.Danger.ExpectedLoss * riskAversion;
                if (net > bestNet)
                {
                    bestNet = net;
                    bestIdx = i;
                }
            }

            if (bestIdx != offensiveIdx)
            {
                EvaluatedOption safer = evaluated[bestIdx];
                return Finish(safer, input, $"weave safer cut ({safer.Danger.Tag})", isFold: false, evaluated);
            }
        }

        return Finish(offensive, input, baseReason, isFold: false, evaluated);
    }

    /// <summary>
    /// Pick the best folding discard: minimize ExpectedLoss first, then break ties on equal safety
    /// by preferring duplicate safe tiles (preserving multi-turn fold survival) and lower shanten (mawashi).
    /// </summary>
    private static int SelectBestFoldIndex(EvaluatedOption[] evaluated, TurnInput input, int[] seen)
    {
        int[] counts14 = input.Counts14;
        IReadOnlyList<IReadOnlyList<int>> rivers = input.AllOpponentRivers;
        bool commonSafe = input.Options.CommonSafe && rivers.Count > 0;
        int bestIdx = 0;
        for (int i = 1; i < evaluated.Length; i++)
        {
            EvaluatedOption a = evaluated[i];
            EvaluatedOption b = evaluated[bestIdx];

            // Primary: strictly safer expected loss (with a small 15-pt tolerance for tie-breaking).
            double lossDiff = a.Danger.ExpectedLoss - b.Danger.ExpectedLoss;
            if (Math.Abs(lossDiff) > 15.0)
            {
                if (lossDiff < 0)
                    bestIdx = i;
                continue;
            }

            // Secondary: strictly lower discrete danger score.
            if (a.Danger.Score != b.Danger.Score)
            {
                if (a.Danger.Score < b.Danger.Score)
                    bestIdx = i;
                continue;
            }

            // CommonSafe: among equally safe tiles, prefer one that is also safe against the undeclared opponents.
            if (commonSafe)
            {
                int aUnsafe = UnsafeOpponentCount(a.Scored.Option.Tile, rivers, seen);
                int bUnsafe = UnsafeOpponentCount(b.Scored.Option.Tile, rivers, seen);
                if (aUnsafe != bUnsafe)
                {
                    if (aUnsafe < bUnsafe)
                        bestIdx = i;
                    continue;
                }
            }

            // Tertiary (both genbutsu or virtually equal danger):
            // 1) If folding with genbutsu, prefer keeping 1-shanten / tenpai (mawashidachi) if one keeps it and the other breaks it.
            // 2) Otherwise prefer cutting from a duplicate safe tile (pair/triplet) so we retain safe copies for future turns.
            if (a.Danger.Score == 0)
            {
                bool aNear = a.Scored.Option.Shanten <= 1;
                bool bNear = b.Scored.Option.Shanten <= 1;
                if (aNear != bNear)
                {
                    if (aNear) bestIdx = i;
                    continue;
                }

                int aCopies = counts14[a.Scored.Option.Tile];
                int bCopies = counts14[b.Scored.Option.Tile];
                if (aCopies >= 2 != bCopies >= 2)
                {
                    if (aCopies >= 2) bestIdx = i;
                    continue;
                }
            }
            // Otherwise preserve `evaluated` order (higher offensive value first).
        }

        return bestIdx;
    }

    /// <summary>Number of opponents against whom <paramref name="tile"/> has no evidence of safety.</summary>
    private static int UnsafeOpponentCount(int tile, IReadOnlyList<IReadOnlyList<int>> rivers, int[] seen)
    {
        bool deadByCount = seen[tile] >= 4 || (Tiles.IsHonor(tile) && seen[tile] >= 3);
        if (deadByCount)
            return 0;

        int unsafeCount = 0;
        for (int i = 0; i < rivers.Count; i++)
        {
            if (!rivers[i].Contains(tile))
                unsafeCount++;
        }

        return unsafeCount;
    }

    private static TurnDecision Fold(in EvaluatedOption safest, EvaluatedOption[] evaluated, string prefix = "fold vs riichi")
    {
        string tag = string.IsNullOrEmpty(safest.Danger.Tag)
            ? $"danger {safest.Danger.Score}"
            : $"{safest.Danger.Tag}, danger {safest.Danger.Score}";
        return new TurnDecision(
            safest.Scored.Option.Tile,
            DeclareRiichi: false,
            Reason: $"{prefix} ({tag})",
            IsFold: true,
            IsDama: false,
            DiscardDanger: safest.Danger.Score,
            DangerTag: safest.Danger.Tag,
            Alternatives: evaluated);
    }

    private static TurnDecision Finish(
        in EvaluatedOption choice,
        TurnInput input,
        string reason,
        bool isFold,
        EvaluatedOption[] evaluated,
        bool? forceRiichi = null)
    {
        bool riichi;
        bool isDama;
        if (forceRiichi.HasValue)
        {
            riichi = forceRiichi.Value
                && input.RiichiAvailable
                && input.Context.Closed
                && choice.Scored.Option.Shanten == 0
                && choice.Scored.Option.UkeireCount > 0
                && input.Context.RemainingDraws >= 4;
            isDama = !riichi
                && input.Context.Closed
                && choice.Scored.Option.Shanten == 0
                && choice.Scored.Option.UkeireCount > 0;
        }
        else
        {
            riichi = ShouldDeclareRiichi(choice, input, out isDama);
        }

        string finalReason = riichi
            ? $"{reason} + riichi"
            : isDama
                ? $"{reason} (dama)"
                : reason;

        return new TurnDecision(
            choice.Scored.Option.Tile,
            riichi,
            finalReason,
            isFold,
            isDama,
            choice.Danger.Score,
            choice.Danger.Tag,
            evaluated);
    }

    /// <summary>
    /// Decides whether an uncontested closed live tenpai should declare riichi or stay dama.
    /// Avoids negative-EV over-riichi on dead/narrow furiten waits, late 1-tile waits, high-value
    /// dama hands (haneman+, bad-wait/late mangan, late 5200+ bad waits), and All-Last lead protection.
    /// </summary>
    private static bool ShouldDeclareRiichi(in EvaluatedOption choice, TurnInput input, out bool isDama)
    {
        isDama = false;
        ScoredDiscard scored = choice.Scored;

        bool canRiichi = input.RiichiAvailable
            && input.Context.Closed
            && scored.Option.Shanten == 0
            && scored.Option.UkeireCount > 0
            && input.Context.RemainingDraws >= 4;

        if (!canRiichi)
            return false;

        if (!input.Options.SmartDama || scored.Tenpai is not { } tenpai)
            return true;

        int liveWaits = tenpai.LiveWinTiles;
        if (liveWaits <= 0)
            return false;

        int rem = input.Context.RemainingDraws;

        // Yakuman never benefits from riichi (0 extra points, alerts the table to fold).
        if (tenpai.AnyDamaYakuman)
        {
            isDama = true;
            return false;
        }

        // Furiten waits: never burn 1,000 pts and hand flexibility on a narrow or late furiten wait.
        if (choice.IsFuriten)
        {
            if (liveWaits <= 4 || rem <= 16)
            {
                isDama = true;
                return false;
            }
        }

        if (input.Options.PlacementRiichi)
        {
            PlacementEval pe = PlacementEval.Create(input.Context);
            if (pe.IsStateKnown && input.Context.IsLateMatch)
                return DecideRiichiByUtility(choice, input, tenpai, pe, out isDama);
        }

        // No yaku without riichi: stay dama rather than burning 1,000 pts on a dead 1-tile wait or late 2-tile cheap wait.
        if (tenpai.DamaLiveWinTiles == 0)
        {
            if (liveWaits <= 1 && rem <= 28)
            {
                isDama = true;
                return false;
            }
            if (liveWaits <= 2 && rem <= 12 && tenpai.AvgPoints < (input.Context.Dealer ? 5800 : 3900))
            {
                isDama = true;
                return false;
            }
            return true;
        }

        bool allWaitsHaveDamaYaku = tenpai.DamaLiveWinTiles == liveWaits;
        if (allWaitsHaveDamaYaku)
        {
            int mangan = input.Context.Dealer ? 12000 : 8000;
            int haneman = input.Context.Dealer ? 18000 : 12000;
            int threeHanHigh = input.Context.Dealer ? 7700 : 5200;

            if (tenpai.DamaAvgPoints >= haneman)
            {
                isDama = true;
                return false;
            }

            // Score-aware lead protection: in All-Last 1st place, win silently and end the match without locking in.
            if (input.Options.ScoreAwareness && input.Context.IsAllLast && input.Context.Placement() == 1)
            {
                isDama = true;
                return false;
            }

            if (input.Options.ScoreAwareness
                && input.Context.IsLateMatch
                && input.Context.Placement() == 1
                && input.Context.MarginToLeader() >= 6000
                && tenpai.DamaAvgPoints >= (input.Context.Dealer ? 5800 : 3900))
            {
                isDama = true;
                return false;
            }

            // Mangan dama: stay dama on bad waits (<= 4 live) or mid/late (<= 20 draws left).
            if (tenpai.DamaAvgPoints >= mangan && (liveWaits <= 4 || rem <= 20))
            {
                // Exception: All-Last trailing and needing more than mangan to climb placement -> riichi for haneman!
                bool mustUpgrade = input.Options.ScoreAwareness
                    && input.Context.IsAllLast
                    && input.Context.Placement() >= 3
                    && input.Context.GapToNextRankAbove() > tenpai.DamaAvgPoints;
                if (!mustUpgrade)
                {
                    isDama = true;
                    return false;
                }
            }

            // 5200 / 7700 bad wait late: keep silent ron rate and defensive flexibility.
            if (tenpai.DamaAvgPoints >= threeHanHigh && liveWaits <= 4 && rem <= 22)
            {
                isDama = true;
                return false;
            }

            // Dead/1-tile wait with existing yaku: never telegraph a 1-tile wait.
            if (liveWaits <= 1)
            {
                isDama = true;
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Win probability and average win value of pushing a tenpai cut against threats (first half of
    /// <see cref="EstimateTenpaiPushEv"/>), plus the threat summary the ongoing-risk terms need.
    /// </summary>
    private static (double WinProb, int AvgPoints, bool TsumoOnly, int RiichiThreats, double AvgThreatLoss)
        TenpaiWinEstimate(in EvaluatedOption cand, IReadOnlyList<ThreatInfo> threats, EvalContext ctx, bool willRiichi)
    {
        int live = Math.Max(1, cand.Scored.LiveWinTiles);
        bool tsumoOnly = cand.IsFuriten
            || (!willRiichi && cand.Scored.Tenpai is { DamaLiveWinTiles: 0 });

        // Count active riichi threats (which end hands quickly and force tsumogiri risk on chasing riichi).
        int riichiThreats = 0;
        double avgThreatLoss = 0.0;
        for (int i = 0; i < threats.Count; i++)
        {
            if (threats[i].IsRiichi)
                riichiThreats++;
            avgThreatLoss += threats[i].EstimatedLoss;
        }
        avgThreatLoss /= Math.Max(1, threats.Count);

        // Effective turns remaining before a threat resolves the hand (~6-8 cycles max against a riichi).
        int remainingDraws = Math.Max(1, ctx.RemainingDraws);
        double effWindow = riichiThreats > 0
            ? Math.Min(remainingDraws, 26.0)
            : Math.Min(remainingDraws, 32.0);

        double drawFactor;
        if (tsumoOnly)
        {
            drawFactor = 0.25;
        }
        else if (!willRiichi && ctx.Closed && cand.Scored.Tenpai is { } split && split.DamaLiveWinTiles < live)
        {
            double ronFrac = (double)split.DamaLiveWinTiles / live;
            drawFactor = 0.25 + 0.37 * ronFrac;
        }
        else
        {
            // Chasing riichi makes other seats fold more; dama/open gets more ron chances.
            drawFactor = willRiichi ? 0.48 : 0.62;
        }

        double unseenPool = Math.Max(18.0, remainingDraws + 53.0);
        double rawWinProb = 1.0 - Math.Pow(Math.Max(0.0, 1.0 - live / unseenPool), effWindow * drawFactor);
        double threatDiscount = threats.Count == 1 ? 0.74 : 0.52;
        double winProb = Math.Clamp(rawWinProb * threatDiscount, 0.01, 0.78);

        // Staying yakuless dama against an active riichi means folding as soon as a dangerous draw arrives,
        // severely cutting conversion rate vs declaring chasing riichi on a real wait.
        if (IsYakulessDama(cand, ctx, willRiichi) && riichiThreats > 0)
            winProb *= 0.55;

        int avgPoints;
        if (!willRiichi && cand.Scored.Tenpai is { } tenpai)
        {
            avgPoints = tenpai.DamaLiveWinTiles == 0
                ? tenpai.DamaTsumoAvgPoints
                : ctx.Closed
                    ? tenpai.DamaAvgPoints
                    : cand.Scored.AvgWinPoints;
        }
        else
        {
            avgPoints = cand.Scored.AvgWinPoints;
        }

        return (winProb, avgPoints, tsumoOnly, riichiThreats, avgThreatLoss);
    }

    /// <summary>Closed yakuless tenpai kept dama: it can only win by self-draw.</summary>
    private static bool IsYakulessDama(in EvaluatedOption cand, EvalContext ctx, bool willRiichi)
        => !willRiichi && ctx.Closed && cand.Scored.Tenpai is { DamaLiveWinTiles: 0 };

    /// <summary>
    /// Calibrated expected value of pushing a tenpai cut (either dama/open or chasing riichi) against
    /// active threats. Incorporates realistic win rate (bounded by opponent completion window and dead wall),
    /// riichi stick cost, ongoing hand-lock deal-in risk under chasing riichi, and placement risk aversion.
    /// </summary>
    private static double EstimateTenpaiPushEv(
        in EvaluatedOption cand,
        IReadOnlyList<ThreatInfo> threats,
        EvalContext ctx,
        bool willRiichi,
        double riskAversion)
    {
        (double winProb, int avgPoints, _, int riichiThreats, double avgThreatLoss) =
            TenpaiWinEstimate(cand, threats, ctx, willRiichi);
        int remainingDraws = Math.Max(1, ctx.RemainingDraws);
        bool yakulessDamaVsThreat = IsYakulessDama(cand, ctx, willRiichi);

        int tableBonus = ctx.Honba * 300 + ctx.RiichiSticks * 1000;
        double pushGain = winProb * (avgPoints + tableBonus);

        // Immediate deal-in cost of this cut.
        double immediateCost = cand.Danger.ExpectedLoss * riskAversion;

        // Ongoing risk over subsequent turns (discounting future draws by ~0.75 because one player typically resolves the hand before draw 0):
        // - Under chasing riichi, you commit to tsumogiri-ing future draws (~5.6% per draw against 1 riichi) + the 1,000-pt stick.
        // - Under dama / open push, you retain the option to fold next turn.
        double expectedFutureDraws = Math.Min(remainingDraws / 4.0, riichiThreats > 0 ? 4.2 : 5.0) * 0.75;
        double ongoingRisk;
        if (willRiichi)
        {
            double perDrawDealIn = riichiThreats > 0 ? 0.056 * Math.Min(2, threats.Count) : 0.038;
            double cumFutureDealIn = (1.0 - winProb * 0.60) * (1.0 - Math.Pow(1.0 - perDrawDealIn, expectedFutureDraws));
            double riichiStickCost = 1000.0 * (1.0 - winProb);
            ongoingRisk = cumFutureDealIn * avgThreatLoss * riskAversion + riichiStickCost;
        }
        else
        {
            // Yakuless dama that folds on the next dangerous draw still suffers expected fold drain (~520) on future turns.
            double baseOngoing = yakulessDamaVsThreat && riichiThreats > 0 ? 520.0 : (riichiThreats > 0 ? 220.0 : 120.0);
            ongoingRisk = baseOngoing * threats.Count * riskAversion;
        }

        return pushGain - immediateCost - ongoingRisk;
    }

    /// <summary>
    /// Tenpai push/fold (and dama vs chasing riichi) against a hard threat, priced in rating utility
    /// with <see cref="PlacementEval"/> instead of raw points. Mirrors the points path of
    /// <see cref="DecideUnderThreat"/>; used when <see cref="EvalOptions.PlacementEv"/> is on.
    /// </summary>
    private static TurnDecision DecideTenpaiByUtility(
        EvaluatedOption[] evaluated,
        int offensiveIdx,
        in EvaluatedOption safest,
        bool anyRiichi,
        IReadOnlyList<ThreatInfo> threats,
        TurnInput input)
    {
        EvalContext ctx = input.Context;
        PlacementEval pe = PlacementEval.Create(ctx);
        int[] seen = input.Seen ?? input.Counts14;

        int primaryWind = -1;
        int primaryLoss = int.MinValue;
        for (int i = 0; i < threats.Count; i++)
        {
            if (threats[i].EstimatedLoss > primaryLoss)
            {
                primaryLoss = threats[i].EstimatedLoss;
                primaryWind = threats[i].SeatWind is >= 0 and < 4 ? threats[i].SeatWind : -1;
            }
        }

        int bestIdx = offensiveIdx;
        bool bestWillRiichi = false;
        double bestPushU = double.NegativeInfinity;

        bool legalRiichi = input.RiichiAvailable && ctx.Closed && ctx.RemainingDraws >= 4;

        for (int i = 0; i < evaluated.Length; i++)
        {
            EvaluatedOption cand = evaluated[i];
            if (cand.Scored.Option.Shanten != 0 || cand.Scored.Value <= 0)
                continue;

            double immediateU = ThreatCostU(cand.Scored.Option.Tile, threats, input, seen, pe);

            double damaU = TenpaiPushU(cand, threats, ctx, willRiichi: false, pe, immediateU, primaryWind);
            if (damaU > bestPushU)
            {
                bestPushU = damaU;
                bestIdx = i;
                bestWillRiichi = false;
            }

            if (legalRiichi && cand.Scored.Tenpai is { AnyDamaYakuman: false } tp && tp.LiveWinTiles > 0)
            {
                int haneman = ctx.Dealer ? 18000 : 12000;
                bool keepBigDama = tp.DamaLiveWinTiles == tp.LiveWinTiles && tp.DamaAvgPoints >= haneman;
                bool viableRiichi = !keepBigDama && tp.LiveWinTiles >= 2 && (!cand.IsFuriten || tp.LiveWinTiles >= 5);
                if (viableRiichi)
                {
                    double riichiU = TenpaiPushU(cand, threats, ctx, willRiichi: true, pe, immediateU, primaryWind);
                    if (riichiU > bestPushU)
                    {
                        bestPushU = riichiU;
                        bestIdx = i;
                        bestWillRiichi = true;
                    }
                }
            }
        }

        EvaluatedOption chosen = evaluated[bestIdx];

        double foldU = -ThreatCostU(safest.Scored.Option.Tile, threats, input, seen, pe)
            - pe.PointLoss((int)EstimateFoldDrain(threats, ctx.RemainingDraws, riskAversion: 1.0));

        if (chosen.Danger.Score <= 12)
        {
            return MarkUtility(Finish(
                chosen,
                input,
                $"push tenpai ({chosen.Danger.Tag})",
                isFold: false,
                evaluated,
                forceRiichi: bestWillRiichi));
        }

        if (bestPushU >= foldU)
        {
            string vsLabel = anyRiichi ? "riichi" : "open threat";
            return MarkUtility(Finish(
                chosen,
                input,
                $"push tenpai vs {vsLabel} ({chosen.Danger.Tag}, danger {chosen.Danger.Score})",
                isFold: false,
                evaluated,
                forceRiichi: bestWillRiichi));
        }

        return MarkUtility(Fold(safest, evaluated, anyRiichi ? "fold weak tenpai vs riichi" : "fold weak tenpai vs open threat"));
    }

    /// <summary>
    /// 1-shanten push/fold against a hard threat by expected placement utility (<see cref="EvalOptions.OneShantenPushEv"/>).
    /// Returns the index of the 1-shanten cut to push, or -1 to fold.
    /// </summary>
    private static int SelectOneShantenPushByUtility(
        EvaluatedOption[] evaluated,
        in EvaluatedOption safest,
        int hardThreatCount,
        IReadOnlyList<ThreatInfo> threats,
        TurnInput input)
    {
        EvalContext ctx = input.Context;
        int rem = ctx.RemainingDraws;
        if (rem < OneShantenMinDraws || threats.Count == 0)
            return -1;

        PlacementEval pe = PlacementEval.Create(ctx);
        int[] seen = input.Seen ?? input.Counts14;

        int primaryWind = -1;
        int primaryLoss = int.MinValue;
        double lossSum = 0.0;
        for (int i = 0; i < threats.Count; i++)
        {
            int loss = threats[i].EstimatedLoss;
            lossSum += loss;
            if (loss > primaryLoss)
            {
                primaryLoss = loss;
                primaryWind = threats[i].SeatWind is >= 0 and < 4 ? threats[i].SeatWind : -1;
            }
        }

        double avgThreatLoss = lossSum / threats.Count;
        double futureU = OneShantenFutureFactor * (hardThreatCount >= 2 ? 1.6 : 1.0)
            * DealInU(pe, (int)avgThreatLoss, primaryWind);

        double unseenPool = Math.Max(18.0, rem + 53.0);
        double ownDraws = Math.Min(rem, 24) / 4.0;
        double finish = Math.Clamp(OneShantenFinishBase + OneShantenFinishPerDraw * rem, 0.05, 0.30);
        if (hardThreatCount >= 2)
            finish *= 0.6;
        int bonus = ctx.Honba * 300 + ctx.RiichiSticks * 1000;

        int bestIdx = -1;
        double bestPushU = double.NegativeInfinity;
        for (int i = 0; i < evaluated.Length; i++)
        {
            EvaluatedOption cand = evaluated[i];
            if (cand.Scored.Option.Shanten != 1
                || cand.Scored.AvgWinPoints <= 0
                || cand.Scored.Option.UkeireCount < 4
                || cand.Danger.DealInProbability > OneShantenMaxDealIn)
            {
                continue;
            }

            double pTenpai = 1.0 - Math.Pow(1.0 - Math.Min(1.0, cand.Scored.Option.UkeireCount / unseenPool), ownDraws);
            double pWin = pTenpai * finish;
            double gainU = pWin * WinU(pe, cand.Scored.AvgWinPoints + bonus, tsumoOnly: false);
            double immediateU = ThreatCostU(cand.Scored.Option.Tile, threats, input, seen, pe);
            double pushU = gainU - immediateU - futureU;
            if (pushU > bestPushU)
            {
                bestPushU = pushU;
                bestIdx = i;
            }
        }

        if (bestIdx < 0)
            return -1;

        double foldU = -ThreatCostU(safest.Scored.Option.Tile, threats, input, seen, pe)
            - pe.PointLoss((int)EstimateFoldDrain(threats, rem, riskAversion: 1.0));

        return bestPushU >= foldU + OneShantenPushMargin ? bestIdx : -1;
    }

    private const int OneShantenMinDraws = 8;
    private const double OneShantenMaxDealIn = 0.12;
    private const double OneShantenFinishBase = 0.012;
    private const double OneShantenFinishPerDraw = 0.0056;
    private const double OneShantenFutureFactor = 0.09;
    private const double OneShantenPushMargin = 0.10;

    /// <summary>Marks a decision made by the placement-utility path so logs can tell the paths apart.</summary>
    private static TurnDecision MarkUtility(TurnDecision decision)
        => decision with { Reason = decision.Reason + " [U]" };

    /// <summary>Utility of pushing one tenpai cut (dama or chasing riichi), net of immediate and ongoing deal-in cost.</summary>
    private static double TenpaiPushU(
        in EvaluatedOption cand,
        IReadOnlyList<ThreatInfo> threats,
        EvalContext ctx,
        bool willRiichi,
        PlacementEval pe,
        double immediateU,
        int primaryWind)
    {
        (double winProb, int avgPoints, bool tsumoOnly, int riichiThreats, double avgThreatLoss) =
            TenpaiWinEstimate(cand, threats, ctx, willRiichi);

        int tableBonus = ctx.Honba * 300 + ctx.RiichiSticks * 1000;
        double gainU = winProb * WinU(pe, avgPoints + tableBonus, tsumoOnly);

        int remainingDraws = Math.Max(1, ctx.RemainingDraws);
        double expectedFutureDraws = Math.Min(remainingDraws / 4.0, riichiThreats > 0 ? 4.2 : 5.0) * 0.75;
        double ongoingU;
        if (willRiichi)
        {
            double perDrawDealIn = riichiThreats > 0 ? 0.056 * Math.Min(2, threats.Count) : 0.038;
            double cumFutureDealIn = (1.0 - winProb * 0.60) * (1.0 - Math.Pow(1.0 - perDrawDealIn, expectedFutureDraws));
            ongoingU = cumFutureDealIn * DealInU(pe, (int)avgThreatLoss, primaryWind)
                + (1.0 - winProb) * pe.PointLoss(1000);
        }
        else
        {
            double basePoints = IsYakulessDama(cand, ctx, willRiichi) && riichiThreats > 0
                ? 520.0
                : (riichiThreats > 0 ? 220.0 : 120.0);
            ongoingU = pe.PointLoss((int)(basePoints * threats.Count));
        }

        return gainU - immediateU - ongoingU;
    }

    [ThreadStatic]
    private static ThreatInfo[]? singleThreat;

    /// <summary>Expected rating loss of discarding <paramref name="tile"/>: sum over threats of P(deal-in) × utility lost to that threat.</summary>
    private static double ThreatCostU(int tile, IReadOnlyList<ThreatInfo> threats, TurnInput input, int[] seen, PlacementEval pe)
    {
        ThreatInfo[] one = singleThreat ??= new ThreatInfo[1];
        double sum = 0.0;
        for (int i = 0; i < threats.Count; i++)
        {
            ThreatInfo t = threats[i];
            one[0] = t;
            DangerAssessment a = DangerCalculator.Assess(
                tile,
                one,
                seen,
                input.Context.RoundWind,
                input.Context.DoraIndicators,
                input.Context.RemainingDraws,
                input.Options.DangerRefine,
                input.Options.OpenThreatYaku);
            if (a.DealInProbability <= 0)
                continue;

            double loss = a.ExpectedLoss / a.DealInProbability;
            int wind = t.SeatWind is >= 0 and < 4 ? t.SeatWind : -1;
            sum += a.DealInProbability * DealInU(pe, (int)loss, wind);
        }

        one[0] = null!;
        return sum;
    }

    /// <summary>
    /// Utility of a win (tsumo only, or a 60/40 ron/tsumo mix), measured against the hand going on without us
    /// (<see cref="PlacementEval.Otherwise"/>) rather than against "nothing happens".
    /// </summary>
    private static double WinU(PlacementEval pe, int points, bool tsumoOnly)
        => (tsumoOnly
            ? pe.WinGain(points, tsumo: true)
            : 0.6 * pe.WinGain(points, tsumo: false) + 0.4 * pe.WinGain(points, tsumo: true))
            + pe.BaselineShift;

    /// <summary>Utility lost by dealing in, measured against the hand going on without us. Never negative.</summary>
    private static double DealInU(PlacementEval pe, int points, int winnerWind)
        => Math.Max(0.0, pe.DealInLoss(points, winnerWind) - pe.BaselineShift);


    /// <summary>
    /// Uncontested riichi vs dama in the late match, by expected rating utility (<see cref="EvalOptions.PlacementRiichi"/>).
    /// </summary>
    private static bool DecideRiichiByUtility(
        in EvaluatedOption choice,
        TurnInput input,
        TenpaiSummary tenpai,
        PlacementEval pe,
        out bool isDama)
    {
        EvalContext ctx = input.Context;
        int bonus = ctx.Honba * 300 + ctx.RiichiSticks * 1000;
        int rem = ctx.RemainingDraws;

        double pR = tenpai.AvgPoints > 0
            ? Math.Clamp(tenpai.RiichiValue / (100.0 * tenpai.AvgPoints), 0.0, 0.90)
            : 0.0;
        // Extra deal-in exposure from being locked into tsumogiri.
        double lockRisk = 0.07 * Math.Min(1.0, rem / 40.0) * DealInU(pe, 5600, -1);
        double riichiU = pR * WinU(pe, tenpai.AvgPoints + bonus, tsumoOnly: choice.IsFuriten)
            - (1.0 - pR) * pe.PointLoss(1000)
            - lockRisk;

        double damaU;
        if (tenpai.DamaLiveWinTiles > 0)
        {
            double pD = tenpai.DamaAvgPoints > 0
                ? Math.Clamp(tenpai.DamaValue / (100.0 * tenpai.DamaAvgPoints), 0.0, 0.90)
                : 0.0;
            damaU = pD * WinU(pe, tenpai.DamaAvgPoints + bonus, tsumoOnly: choice.IsFuriten);
        }
        else
        {
            // No yaku without riichi: dama can only win by self-draw.
            damaU = pR * 0.35 * WinU(pe, tenpai.DamaTsumoAvgPoints + bonus, tsumoOnly: true);
        }

        bool riichi = riichiU > damaU;
        isDama = !riichi;
        return riichi;
    }

    private static double EstimateFoldDrain(IReadOnlyList<ThreatInfo> threats, int remainingDraws, double riskAversion)
    {
        bool anyDealer = false;
        bool anyRiichi = false;
        for (int i = 0; i < threats.Count; i++)
        {
            if (threats[i].IsDealer) anyDealer = true;
            if (threats[i].IsRiichi) anyRiichi = true;
        }

        double baseDrain = anyRiichi
            ? (anyDealer ? 980.0 : 750.0)
            : (anyDealer ? 620.0 : 460.0);

        // Later in the wall, fewer draws remain for the opponent to tsumo, though noten penalty rises.
        double timeScale = remainingDraws <= 12 ? 0.90 : 1.0;
        // When protecting 1st place (high riskAversion), folding is relatively more attractive.
        return baseDrain * timeScale / Math.Sqrt(riskAversion);
    }

    private static double ComputeRiskAversion(EvalContext ctx, EvalOptions opts)
    {
        if (!opts.ScoreAwareness || ctx.AllScores is not { Count: 4 } || ctx.RoundNumber < 0)
            return 1.0;

        int place = ctx.Placement();
        int lead = ctx.MarginToLeader();

        if (ctx.IsAllLast)
        {
            if (place == 1)
                return lead >= 6000 ? 1.85 : 1.50;
            if (place == 2 && lead > -4000)
                return 1.15;
            if (place == 4)
                return 0.72;
            if (place == 3 && ctx.GapToNextRankAbove() <= 8000)
                return 0.85;
        }
        else if (ctx.IsLateMatch)
        {
            if (place == 1 && lead >= 8000)
                return 1.35;
            if (place == 4 && lead <= -10000)
                return 0.82;
        }

        return 1.0;
    }

    private static int FindSafeTenpai(EvaluatedOption[] evaluated, int maxDanger)
    {
        int furitenFallback = -1;
        for (int i = 0; i < evaluated.Length; i++)
        {
            if (evaluated[i].Scored.Option.Shanten != 0)
                continue;
            if (evaluated[i].Danger.Score > maxDanger)
                continue;
            if (!evaluated[i].IsFuriten)
                return i;
            if (furitenFallback < 0)
                furitenFallback = i;
        }

        return furitenFallback;
    }

    /// <summary>
    /// Exact river furiten check: true if ANY mathematical winning tile of the 13-tile hand left
    /// after discarding <paramref name="discardTile"/> appears in <paramref name="ownRiver"/> or is
    /// <paramref name="discardTile"/> itself, including dead waits with 0 copies remaining.
    /// </summary>
    public static bool IsFuriten(ReadOnlySpan<int> counts14, int discardTile, int meldCount, IReadOnlyList<int> ownRiver)
    {
        Span<int> hand13 = stackalloc int[Tiles.TypeCount];
        counts14.CopyTo(hand13);
        if (discardTile >= 0 && hand13[discardTile] > 0)
            hand13[discardTile]--;

        return IsHand13Furiten(hand13, meldCount, ownRiver, extraRiverTile: discardTile);
    }

    /// <summary>Exact river furiten check for a 13-tile hand.</summary>
    public static bool IsHand13Furiten(
        ReadOnlySpan<int> counts13, int meldCount, IReadOnlyList<int> ownRiver, int extraRiverTile = -1)
    {
        if (ownRiver.Count == 0 && extraRiverTile < 0)
            return false;

        Span<int> work = stackalloc int[Tiles.TypeCount];
        counts13.CopyTo(work);

        for (int t = 0; t < Tiles.TypeCount; t++)
        {
            if (work[t] >= 4 || (t != extraRiverTile && !ownRiver.Contains(t)))
                continue;

            work[t]++;
            bool completes = ShantenCalculator.Calculate(work, meldCount) == ShantenCalculator.Complete;
            work[t]--;

            if (completes)
                return true;
        }

        return false;
    }

    private static IReadOnlyList<ThreatInfo> ResolveThreats(TurnInput input)
    {
        if (input.Threats is { Count: > 0 } structured)
        {
            if (input.Options.OpenHandDefense)
                return structured;

            var riichiOnly = new List<ThreatInfo>(structured.Count);
            for (int i = 0; i < structured.Count; i++)
                if (structured[i].IsRiichi)
                    riichiOnly.Add(structured[i]);
            return riichiOnly;
        }

        if (input.ThreatRivers.Count == 0)
            return Array.Empty<ThreatInfo>();

        var wrapped = new ThreatInfo[input.ThreatRivers.Count];
        for (int i = 0; i < input.ThreatRivers.Count; i++)
            wrapped[i] = new ThreatInfo { River = input.ThreatRivers[i] };
        return wrapped;
    }
}
