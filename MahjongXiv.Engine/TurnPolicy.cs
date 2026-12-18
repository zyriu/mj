namespace MahjongXiv.Engine;

/// <summary>Everything the turn policy needs to pick a discard, evaluate defense, and decide on riichi vs dama.</summary>
public sealed record TurnInput
{
    public required int[] Counts14 { get; init; }
    public IReadOnlyList<Meld> Melds { get; init; } = Array.Empty<Meld>();
    public int[]? Seen { get; init; }
    public required EvalContext Context { get; init; }

    /// <summary>Structured riichi threats (with pass-through genbutsu and dealer flags). Preferred over <see cref="ThreatRivers"/>.</summary>
    public IReadOnlyList<ThreatInfo>? Threats { get; init; }

    /// <summary>Legacy raw threat rivers; used when <see cref="Threats"/> is null.</summary>
    public IReadOnlyList<IReadOnlyList<int>> ThreatRivers { get; init; } = Array.Empty<IReadOnlyList<int>>();

    public IReadOnlyList<int> OwnRiver { get; init; } = Array.Empty<int>();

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
/// value-ranked discards (with fu/han tenpai EV and 1-shanten/2-step lookahead),
/// EV-based push/fold against riichi threats (genbutsu, pass-through, suji, kabe),
/// exact river furiten avoidance (including dead waits), and smart riichi vs dama selection.
/// </summary>
public static class TurnPolicy
{
    public static TurnDecision Decide(TurnInput input)
    {
        bool canRiichi = input.RiichiAvailable && input.Context.Closed && input.Context.RemainingDraws >= 4;
        EvalContext evalCtx = input.Context.CanRiichi == canRiichi
            ? input.Context
            : input.Context with { CanRiichi = canRiichi };

        List<ScoredDiscard> ranked = DiscardEvaluator.Rank(input.Counts14, input.Melds, input.Seen, evalCtx, input.Options);
        if (ranked.Count == 0)
            return new TurnDecision(-1, false, "no legal discard");

        IReadOnlyList<ThreatInfo> threats = ResolveThreats(input);
        int[] seen = input.Seen ?? input.Counts14;

        var evaluated = new EvaluatedOption[ranked.Count];
        for (int i = 0; i < ranked.Count; i++)
        {
            ScoredDiscard scored = ranked[i];
            DangerAssessment danger = threats.Count > 0
                ? DangerCalculator.Assess(scored.Option.Tile, threats, seen, input.Context.RoundWind)
                : default;
            bool furiten = scored.Option.Shanten == 0
                && IsFuriten(input.Counts14, scored.Option.Tile, input.Melds.Count, input.OwnRiver);
            evaluated[i] = new EvaluatedOption(scored, danger, furiten);
        }

        // Start from the best offensive cut; dodge furiten if another live tenpai avoids it.
        int chosenIdx = 0;
        string baseReason = "best value";

        if (evaluated[0].Scored.Option.Shanten == 0 && evaluated[0].IsFuriten)
        {
            for (int i = 1; i < evaluated.Length; i++)
            {
                if (evaluated[i].Scored.Option.Shanten != 0)
                    break;
                if (!evaluated[i].IsFuriten && evaluated[i].Scored.Value > 0)
                {
                    chosenIdx = i;
                    baseReason = $"furiten dodge (cut {Tiles.Name(evaluated[i].Scored.Option.Tile)})";
                    break;
                }
            }
        }

        if (threats.Count > 0)
            return DecideUnderThreat(evaluated, chosenIdx, baseReason, threats, input);

        return Finish(evaluated[chosenIdx], input, baseReason, isFold: false, evaluated);
    }

    private static TurnDecision DecideUnderThreat(
        EvaluatedOption[] evaluated,
        int offensiveIdx,
        string baseReason,
        IReadOnlyList<ThreatInfo> threats,
        TurnInput input)
    {
        // Find safest tile; ties preserve the offensive ranking because `evaluated` is already sorted best-first.
        int safestIdx = 0;
        for (int i = 1; i < evaluated.Length; i++)
        {
            if (evaluated[i].Danger.Score < evaluated[safestIdx].Danger.Score)
                safestIdx = i;
        }

        EvaluatedOption offensive = evaluated[offensiveIdx];
        EvaluatedOption safest = evaluated[safestIdx];

        if (!input.Options.SmartPushFold)
        {
            if (offensive.Scored.Option.Shanten >= 1)
                return Fold(safest, evaluated);
            return Finish(offensive, input, baseReason, isFold: false, evaluated);
        }

        // 2+ shanten: always fold.
        if (offensive.Scored.Option.Shanten >= 2)
            return Fold(safest, evaluated);

        // 1-shanten: fold unless the cut itself is genbutsu, or it is a wide mangan+ 1-shanten with a safe-ish cut.
        if (offensive.Scored.Option.Shanten == 1)
        {
            if (offensive.Danger.Score == 0)
                return Finish(offensive, input, "genbutsu 1-shanten", isFold: false, evaluated);

            bool strongPush = threats.Count == 1
                && input.Context.RemainingDraws >= 16
                && offensive.Scored.Option.UkeireCount >= 12
                && offensive.Scored.AvgWinPoints >= (input.Context.Dealer ? 11000 : 8000)
                && offensive.Danger.Score <= 30;

            return strongPush
                ? Finish(offensive, input, $"push high-value 1-shanten ({offensive.Danger.Tag}, danger {offensive.Danger.Score})", isFold: false, evaluated)
                : Fold(safest, evaluated);
        }

        // Tenpai (shanten == 0):
        // Yakuless or 0-live-wait tenpai: only maintain tenpai near exhaustive draw if a safe cut exists; otherwise fold.
        if (offensive.Scored.Value <= 0)
        {
            if (input.Context.RemainingDraws <= 8)
            {
                int safeKeiten = FindSafeTenpai(evaluated, maxDanger: 15);
                if (safeKeiten >= 0)
                    return Finish(evaluated[safeKeiten], input, $"safe keiten ({evaluated[safeKeiten].Danger.Tag})", isFold: false, evaluated);
            }

            return Fold(safest, evaluated, "fold yakuless tenpai vs riichi");
        }

        // Evaluate every live tenpai discard by net push EV (expected win value minus deal-in risk),
        // automatically preferring safer equivalent cuts (e.g., 8m over 5m, or genbutsu tenpai over musuji).
        int bestTenpaiIdx = offensiveIdx;
        double bestPushEv = double.NegativeInfinity;
        for (int i = 0; i < evaluated.Length; i++)
        {
            EvaluatedOption cand = evaluated[i];
            if (cand.Scored.Option.Shanten != 0 || cand.Scored.Value <= 0)
                continue;

            bool candRiichi = ShouldDeclareRiichi(cand, input, out _);
            double ev = EstimateTenpaiPushEv(cand, threats, input.Context.RemainingDraws, candRiichi, input.Context.Closed);
            if (ev > bestPushEv)
            {
                bestPushEv = ev;
                bestTenpaiIdx = i;
            }
        }

        EvaluatedOption chosen = evaluated[bestTenpaiIdx];

        // Genbutsu / dead-honor / no-chance cut on a live tenpai: always push.
        if (chosen.Danger.Score <= 15)
            return Finish(chosen, input, $"push tenpai ({chosen.Danger.Tag})", isFold: false, evaluated);

        double foldBaseline = -safest.Danger.ExpectedLoss - 850.0;
        if (bestPushEv >= foldBaseline)
        {
            return Finish(
                chosen,
                input,
                $"push tenpai vs riichi ({chosen.Danger.Tag}, danger {chosen.Danger.Score})",
                isFold: false,
                evaluated);
        }

        return Fold(safest, evaluated, "fold weak tenpai vs riichi");
    }

    private static TurnDecision Fold(in EvaluatedOption safest, EvaluatedOption[] evaluated, string prefix = "fold vs riichi")
    {
        string tag = string.IsNullOrEmpty(safest.Danger.Tag) ? $"danger {safest.Danger.Score}" : $"{safest.Danger.Tag}, danger {safest.Danger.Score}";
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
        EvaluatedOption[] evaluated)
    {
        bool riichi = ShouldDeclareRiichi(choice, input, out bool isDama);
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
    /// Decides whether a closed live tenpai should declare riichi or stay dama.
    /// Dama is preferred on yakuman, haneman+, narrow/late mangan+, or narrow furiten waits
    /// where silent ron rate or flexibility beats the 1,000-point riichi stick and hand lock.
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

        // No yaku without riichi: must riichi unless trapped in a very late, narrow furiten wait.
        if (tenpai.DamaLiveWinTiles == 0)
        {
            if (choice.IsFuriten && liveWaits <= 3 && input.Context.RemainingDraws <= 10)
            {
                isDama = true;
                return false;
            }
            return true;
        }

        // Yakuman never benefits from riichi (0 extra points, alerts the table to fold).
        if (tenpai.AnyDamaYakuman)
        {
            isDama = true;
            return false;
        }

        // Narrow furiten wait with an existing yaku: stay flexible to pivot out of furiten.
        if (choice.IsFuriten && liveWaits <= 4)
        {
            isDama = true;
            return false;
        }

        bool allWaitsHaveDamaYaku = tenpai.DamaLiveWinTiles == liveWaits;
        if (allWaitsHaveDamaYaku)
        {
            int mangan = input.Context.Dealer ? 12000 : 8000;
            int haneman = input.Context.Dealer ? 18000 : 12000;

            if (tenpai.DamaAvgPoints >= haneman)
            {
                isDama = true;
                return false;
            }

            if (tenpai.DamaAvgPoints >= mangan && (liveWaits <= 4 || input.Context.RemainingDraws <= 12))
            {
                isDama = true;
                return false;
            }
        }

        return true;
    }

    private static double EstimateTenpaiPushEv(
        in EvaluatedOption offensive,
        IReadOnlyList<ThreatInfo> threats,
        int remainingDraws,
        bool willRiichi,
        bool closed)
    {
        int live = Math.Max(1, offensive.Scored.LiveWinTiles);
        bool tsumoOnly = offensive.IsFuriten
            || (!willRiichi && offensive.Scored.Tenpai is { DamaLiveWinTiles: 0 });
        double effectiveChances;
        if (tsumoOnly)
        {
            effectiveChances = remainingDraws / 4.0;
        }
        else if (!willRiichi && closed && offensive.Scored.Tenpai is { } split && split.DamaLiveWinTiles < live)
        {
            double ronFrac = (double)split.DamaLiveWinTiles / live;
            effectiveChances = remainingDraws * (0.25 + 0.47 * ronFrac);
        }
        else
        {
            effectiveChances = remainingDraws * 0.72;
        }
        double unseenPool = Math.Max(14.0, remainingDraws + 39.0);
        double rawWinProb = 1.0 - Math.Pow(Math.Max(0.0, 1.0 - live / unseenPool), effectiveChances);
        double winProb = rawWinProb * (threats.Count == 1 ? 0.65 : 0.45);

        int avgPoints;
        if (!willRiichi && offensive.Scored.Tenpai is { } tenpai)
        {
            avgPoints = tenpai.DamaLiveWinTiles == 0
                ? tenpai.DamaTsumoAvgPoints
                : closed
                    ? tenpai.DamaAvgPoints
                    : offensive.Scored.AvgWinPoints;
        }
        else
        {
            avgPoints = offensive.Scored.AvgWinPoints;
        }

        double pushGain = winProb * avgPoints;
        double ongoingRisk = (willRiichi ? 550.0 : 200.0) * threats.Count;
        double pushCost = offensive.Danger.ExpectedLoss * 1.45 + ongoingRisk;
        return pushGain - pushCost;
    }

    private static int FindSafeTenpai(EvaluatedOption[] evaluated, int maxDanger)
    {
        // Furiten still qualifies for exhaustive-draw tenpai payments (keiten), so prefer a non-furiten
        // safe cut when one exists and otherwise fall back to a furiten safe cut.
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
            return structured;

        if (input.ThreatRivers.Count == 0)
            return Array.Empty<ThreatInfo>();

        var wrapped = new ThreatInfo[input.ThreatRivers.Count];
        for (int i = 0; i < input.ThreatRivers.Count; i++)
            wrapped[i] = new ThreatInfo { River = input.ThreatRivers[i] };
        return wrapped;
    }
}
